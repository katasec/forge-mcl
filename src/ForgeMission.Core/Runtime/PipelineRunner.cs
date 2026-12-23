using System.Text;
using System.Text.Json;
using ForgeMission.Core.Adapters;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Manifest;
using ForgeMission.Parser;
using ForgeMission.Scout;
using Microsoft.Extensions.AI;

namespace ForgeMission.Core.Runtime;

/// <summary>
/// The one MCL interpreter. A run with root tools can pause on an agent's tool call and resume by
/// replay: the checkpoint logs every completed step under its call-path key, and
/// <see cref="ResumeAsync"/> runs the mission from the top, returning each logged step's recorded
/// result instead of running it, until the paused agent continues its tool turn.
/// </summary>
public sealed class PipelineRunner
{
    // The runner profile a step uses when it names no `using` profile.
    private const string DefaultProfile = "default";
    internal const string ParallelStepCancelled = "a parallel step was cancelled";

    private readonly IReadOnlyDictionary<string, IExpertRunner> _runners;
    private readonly ExecutionConfig _execution;
    private readonly HashSet<string> _locallyResumedContinuations = new(StringComparer.Ordinal);
    private readonly Lock _localResumeGate = new();
    private readonly Dictionary<string, LocalContinuationState> _localContinuations = new(StringComparer.Ordinal);
    // Optional live-retrieval backend for kind:search experts (Scout). Null ⇒ kind:search fails clearly.
    // Injected here (not on ExecutionConfig, a TOML POCO) because it is a runtime service like _runners.
    private readonly IWebSearch? _webSearch;

    public PipelineRunner(
        IReadOnlyDictionary<string, IExpertRunner> runners,
        ExecutionConfig? execution = null,
        IWebSearch? webSearch = null)
    {
        _runners   = runners;
        _execution = execution ?? new ExecutionConfig();
        _webSearch = webSearch;
    }

    // Convenience: a single runner registered as the default profile.
    public PipelineRunner(IExpertRunner defaultRunner, IWebSearch? webSearch = null)
        : this(new Dictionary<string, IExpertRunner>(StringComparer.Ordinal) { [DefaultProfile] = defaultRunner },
               webSearch: webSearch) { }

    public async Task<MissionResult> RunAsync(
        Program ast,
        Dictionary<string, ExpertDefinition> experts,
        PipelineRunOptions options,
        CancellationToken ct = default)
    {
        var rootTools = options.RootTools ?? [];
        if (options.RecordModelCalls) options = WithRecording(options);
        if (rootTools.Count == 0 && !options.ClientInference)
            return await RunCoreAsync(ast, experts, options, new RunState { ReportingToken = ct }, string.Empty, ct);
        if (ConflictingTools(options))
            return Failure(options.MissionName, PipelineFailure.UnsupportedTool);

        // A run that can pause sees only the root inputs a resume will see again.
        var admittedNames = DurableMissionInputPolicy.AdmittedNames(ast, experts, options.MissionName);
        var rootInputs = RootInputs(admittedNames, options.Vars);
        IReadOnlyList<PipelineToolDeclaration> declarations = options.ClientInference
            ? [PipelineContinuationIdentity.ClientDeclaration]
            : rootTools.Select(PipelineContinuationIdentity.ToDeclaration).ToList();
        var scope = new PauseScope(rootTools, declarations, options.MissionName,
            PipelineDefinitionFingerprint.Compute(ast, experts, options.MissionName), rootInputs, admittedNames,
            Guid.NewGuid().ToString("N"), ordinal: 0);
        return await RunCoreAsync(ast, experts, options with { Vars = rootInputs }, new RunState(scope), string.Empty, ct);
    }

    private static PipelineRunOptions WithRecording(PipelineRunOptions options)
    {
        if (options.OnTrace is not { } write || options.ClientInference
            || options.RootTools is { Count: > 0 } || options.StreamLlmDeltas)
            throw new ArgumentException("Recording requires OnTrace and non-streaming, tool-free model calls.", nameof(options));

        // A cancelled write while the run is live is a fault. Task.WhenAll must surface it
        // even if another branch cancels its siblings in the same parallel block.
        async Task RecordAsync(PipelineTraceEvent fact, CancellationToken runToken)
        {
            try
            {
                await write(fact, runToken);
                runToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException error) when (!runToken.IsCancellationRequested)
            {
                throw new InvalidOperationException($"Recording step '{fact.StepKey}' was cancelled.", error);
            }
        }

        return options with { OnTrace = RecordAsync };
    }

    private static bool ConflictingTools(PipelineRunOptions options) =>
        options.RootTools is { Count: > 0 } tools
        && (options.ClientInference || tools.Any(tool => tool.Name == PipelineToolCall.ClientInference));

    /// <summary>Resumes a paused root-tool run after a fresh runner has been composed.</summary>
    public async Task<MissionResult> ResumeAsync(
        Program ast,
        Dictionary<string, ExpertDefinition> experts,
        PipelineResumeRequest request,
        PipelineRunOptions observers,
        CancellationToken ct = default)
    {
        if (!PipelineCheckpointCodec.TryRead(request.Continuation, out var checkpoint))
            return Failure(string.Empty, PipelineFailure.InvalidContinuation);

        var root = checkpoint.RootMissionName;
        var admittedNames = DurableMissionInputPolicy.AdmittedNames(ast, experts, root);
        if (observers.RecordModelCalls || ConflictingTools(observers) || !PipelineContinuationIdentity.IsResumable(
                checkpoint, admittedNames, request.Result.CallId, ast, experts, observers.ClientInference))
            return Failure(root, PipelineFailure.InvalidContinuation);

        ct.ThrowIfCancellationRequested();
        if (ConsumeLocalContinuation(checkpoint) is { } localFailure)
            return Failure(root, localFailure);

        if (observers.ClientInference && (request.Result.Status != PipelineToolResultStatus.Succeeded
            || string.IsNullOrWhiteSpace(request.Result.Content)))
            return new MissionResult(root, string.Empty, MissionStatus.Fail, ModelInvocationException.NoReply,
                Failure: PipelineFailure.ClientInferenceFailed);

        IList<AITool> tools = observers.ClientInference ? [] : checkpoint.ToolDeclarations.Select(tool => (AITool)new Katasec.AITools.DeclaredTool(
            tool.Name, tool.Description, tool.InputSchema)).ToList();
        var scope = new PauseScope(tools, checkpoint.ToolDeclarations, root, checkpoint.RootDefinitionFingerprint,
            checkpoint.RootInputs, admittedNames, checkpoint.RootExecutionId, checkpoint.ContinuationOrdinal);
        var run = new RunState(scope, checkpoint, request.Result);
        var options = observers with { MissionName = root, Vars = checkpoint.RootInputs, RootTools = tools, MissionPath = null };

        try
        {
            var result = await RunCoreAsync(ast, experts, options, run, string.Empty, ct);
            // Still replaying: the run finished without reaching the paused agent.
            return run.Replaying ? Failure(root, PipelineFailure.InvalidContinuation) : result;
        }
        catch (ReplayDivergedException)
        {
            return Failure(root, PipelineFailure.InvalidContinuation);
        }
    }

    private async Task<MissionResult> RunCoreAsync(
        Program ast,
        IReadOnlyDictionary<string, ExpertDefinition> experts,
        PipelineRunOptions options,
        RunState run,
        string keyPrefix,
        CancellationToken ct)
    {
        var mission = ast.FindMission(options.MissionName)
            ?? throw new InvalidOperationException(
                $"Mission '{options.MissionName}' not found in .mcl file");

        MissionResult? lastResult = null;
        string? loopFeedback = null;
        var transcript = IsNegotiationEligible(mission, experts) ? new SpeakerTranscript() : null;

        // Root mission first, ending with this one. A top-level call leaves MissionPath null;
        // CreateChildOptions sets it for a sub-mission.
        IReadOnlyList<string> missionPath = options.MissionPath ?? [options.MissionName];
        if (options.RecordModelCalls) missionPath = Array.AsReadOnly(missionPath.ToArray());

        for (var attempt = 1; attempt <= mission.MaxLoops; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            var context = SeedAttemptContext(ast, mission, options, attempt, loopFeedback, transcript);
            var outcome = await RunPipelineAsync(
                mission, keyPrefix, context, new MissionAttempt(ast, experts, options, run, missionPath, attempt), ct);
            if (outcome.Halt is { } halt) return halt;

            // Carry feedback written by rule/judge experts into the next loop iteration.
            if (context.TryGetValue(ContextKeys.Feedback, out var fb))
                loopFeedback = fb?.ToString();

            lastResult = AttemptResult(options.MissionName, context, outcome.FailReason, attempt);
            if (outcome.FailReason is null) return lastResult;
        }

        return lastResult!;
    }

    private static bool IsNegotiationEligible(
        MissionDeclaration mission,
        IReadOnlyDictionary<string, ExpertDefinition> experts)
    {
        if (mission.MaxLoops <= 1) return false;

        foreach (var element in mission.Pipeline.Elements)
        {
            if (element is not StepElement stepElement
                || !experts.TryGetValue(stepElement.Step.ExpertName, out var expert)
                || expert.Kind != ExpertKinds.Llm
                || expert.IsAgent)
                return false;
        }

        return true;
    }

    // The context one loop attempt starts from: the seeded vars plus the reserved runtime keys.
    private static Dictionary<string, object> SeedAttemptContext(
        Program ast,
        MissionDeclaration mission,
        PipelineRunOptions options,
        int attempt,
        string? loopFeedback,
        SpeakerTranscript? transcript)
    {
        var context = ContextBuilder.Seed(ast, options.Vars);
        if (options.ChatHistory is not null)
        {
            context[ChatHistory.ContextKey] = options.ChatHistory;
            context[ContextKeys.Output] = ChatInput(mission, options.Vars);
        }
        context[ContextKeys.Attempt]   = attempt.ToString();
        context[ContextKeys.MaxLoops] = mission.MaxLoops.ToString();
        if (loopFeedback is not null)
            context[ContextKeys.Feedback] = loopFeedback;
        if (transcript is not null)
            context[ContextKeys.History] = transcript;
        return context;
    }

    // In a chat run the first step's input is the new message — the root mission's first
    // declared parameter. Seeded only when the run carries ChatHistory; every other run starts
    // with an empty initial output.
    private static string ChatInput(MissionDeclaration mission, IReadOnlyDictionary<string, string>? vars)
        => mission.Params.FirstOrDefault() is { } parameter && vars?.TryGetValue(parameter, out var value) == true
            ? value
            : string.Empty;

    // Runs the mission's elements once, in order. Stops at the first halt or failing step; a
    // pipeline with when() guards must match one of them or have a when(else) branch.
    private async Task<StepOutcome> RunPipelineAsync(
        MissionDeclaration mission,
        string keyPrefix,
        Dictionary<string, object> context,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var anyGuardedStepMatched = false;
        var input = new StepInputScope(new Dictionary<string, object>(context, StringComparer.Ordinal));

        var elements = mission.Pipeline.Elements;
        for (var index = 0; index < elements.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var element = elements[index];
            var stepKey = StepKey(keyPrefix, attempt.Options.MissionName, attempt.Number, index);

            StepOutcome outcome;
            if (element is ParallelElement parallel)
                outcome = await ExecuteParallelAsync(parallel, stepKey, context, input, attempt, ct);
            else if (element is StepElement { Step: var step } && WhenGuards.Admits(step.When, context, anyGuardedStepMatched))
            {
                anyGuardedStepMatched |= WhenGuards.IsGuarded(step.When);
                outcome = await ExecuteStepAsync(step, stepKey, context, input, attempt, ct);
            }
            else
                continue;

            if (outcome.Halt is not null || outcome.FailReason is not null) return outcome;
            input = input with { PipeFields = outcome.OutputFields };
        }

        if (WhenGuards.HasUnmatchedGuards(mission, anyGuardedStepMatched))
            throw new InvalidOperationException(
                "No when() guard matched and no when(else) branch exists in the pipeline.");

        return new StepOutcome(null, null);
    }

    private static MissionResult AttemptResult(
        string missionName, Dictionary<string, object> context, string? failReason, int attempt)
    {
        var text = context.TryGetValue(ContextKeys.Output, out var last) ? last?.ToString() ?? string.Empty : string.Empty;
        return failReason is null
            ? new MissionResult(missionName, text, MissionStatus.Pass, null, attempt)
            : new MissionResult(missionName, text, MissionStatus.Fail, failReason, attempt);
    }

    // A pause or a root-tool failure ends the run at every depth; a loop never retries it.
    private static bool Halts(MissionResult result) => result.Pause is not null || result.Failure is not null;

    private static MissionResult Failure(string missionName, PipelineFailure failure)
        => new(missionName, string.Empty, MissionStatus.Fail, failure.ToString(), Failure: failure);

    // ------------------------------------------------------------------
    // Sequence and parallel steps
    // ------------------------------------------------------------------

    private async Task<StepOutcome> ExecuteStepAsync(
        Step step,
        string key,
        Dictionary<string, object> context,
        StepInputScope input,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        if (attempt.Ast.FindMission(step.ExpertName) is not null)
            return await ExecuteSubMissionStepAsync(step, key, context, attempt, ct);

        var expert = ResolveExpert(attempt.Experts, step);
        ApplyBindings(step, context);

        var invocation = await InvokeStepAsync(step, key, expert, context, input, attempt, inParallel: false, ct);
        if (invocation.RootCalls is { } calls)
            return new StepOutcome(null, await PauseAsync(key, step, expert, invocation, calls, attempt, ct));

        var envelope = invocation.Envelope;
        context[ContextKeys.Output] = envelope.Text;
        RecordHistory(step, envelope, context);

        // Reported for pass and fail, before the caller decides whether the step fails the
        // mission and before the next step starts. A replayed step reports nothing.
        if (!invocation.Replayed)
            await TraceStepCompletedAsync(step, key, expert, envelope, attempt, ct);

        return new StepOutcome(StepFailReason(step, envelope), invocation.Halt, expert.OutputKeys);
    }

    private async Task<StepOutcome> ExecuteSubMissionStepAsync(
        Step step,
        string key,
        Dictionary<string, object> context,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var sub = await RunSubMissionAsync(step, key, context, attempt, ct);
        if (sub.Halt is not null) return new StepOutcome(null, sub.Halt);

        context[ContextKeys.Output] = sub.Text;
        return new StepOutcome(sub.FailReason, null);
    }

    // A negotiation run's transcript gets each speaker's text, plus its reason when that differs.
    private static void RecordHistory(Step step, StepEnvelope envelope, Dictionary<string, object> context)
    {
        if (!context.TryGetValue(ContextKeys.History, out var historyValue)
            || historyValue is not SpeakerTranscript history)
            return;

        var text = envelope.Text;
        if (!string.IsNullOrWhiteSpace(envelope.Reason)
            && !string.Equals(envelope.Reason, text, StringComparison.Ordinal))
            text = $"{text}\n\nReason: {envelope.Reason}";

        history.Add(step.ExpertName, text);
    }

    // A parallel block shares one context snapshot. Pauses and recorded model calls
    // require source order, including calls reached through a sub-mission.
    private async Task<StepOutcome> ExecuteParallelAsync(
        ParallelElement parallel,
        string key,
        Dictionary<string, object> context,
        StepInputScope input,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var snapshot = new Dictionary<string, object>(context, StringComparer.Ordinal);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var branches = parallel.Steps.Select((step, branch) => (step, key: $"{key}.{branch}")).ToList();

        // A failing branch cancels its siblings; a halting branch does not.
        async Task<BranchOutcome> Branch((Step step, string key) branch)
        {
            var outcome = await ExecuteParallelStepAsync(branch.step, branch.key, snapshot, input, attempt, linkedCts.Token);
            if (outcome.FailReason is not null) linkedCts.Cancel();
            return outcome;
        }

        var inOrder = (attempt.Run.Scope is not null || attempt.Options.RecordModelCalls)
            && parallel.Steps.Any(step => RequiresSourceOrder(step, attempt));
        var results = inOrder
            ? await RunBranchesInOrderAsync(branches, Branch)
            : await RunBranchesConcurrentlyAsync(branches, Branch, ct);

        return MergeBranches(results, parallel.Steps.Count, context);
    }

    // A halting branch halts the block. Otherwise each finished branch writes its named output, and
    // the block fails with the first branch failure, or as cancelled when a branch never finished.
    private static StepOutcome MergeBranches(
        IReadOnlyList<BranchOutcome> results, int branchCount, Dictionary<string, object> context)
    {
        if (results.FirstOrDefault(result => result.Halt is not null)?.Halt is { } halt)
            return new StepOutcome(null, halt);

        foreach (var result in results)
            context[result.NamedKey] = result.Output;

        var failReason = results.Select(result => result.FailReason).FirstOrDefault(reason => reason is not null)
            ?? (results.Count < branchCount ? ParallelStepCancelled : null);
        return new StepOutcome(failReason, null);
    }

    private static bool RequiresSourceOrder(Step step, MissionAttempt attempt)
    {
        bool Ordered(Step candidate) => attempt.Experts.TryGetValue(candidate.ExpertName, out var expert)
            && (attempt.Options.RecordModelCalls ? expert.Kind == ExpertKinds.Llm : attempt.Run.Scope!.CanPause(expert));
        return attempt.Ast.FindMission(step.ExpertName) is not null
            ? DurableMissionInputPolicy.ReachableSteps(attempt.Ast, step.ExpertName).Any(Ordered)
            : Ordered(step);
    }

    private static async Task<IReadOnlyList<BranchOutcome>> RunBranchesInOrderAsync(
        IReadOnlyList<(Step step, string key)> branches,
        Func<(Step step, string key), Task<BranchOutcome>> run)
    {
        var results = new List<BranchOutcome>();
        foreach (var branch in branches)
        {
            var result = await run(branch);
            results.Add(result);
            if (result.FailReason is not null || result.Halt is not null) break;
        }
        return results;
    }

    // A failing branch cancels its siblings; the block keeps the branches that completed.
    private static async Task<IReadOnlyList<BranchOutcome>> RunBranchesConcurrentlyAsync(
        IReadOnlyList<(Step step, string key)> branches,
        Func<(Step step, string key), Task<BranchOutcome>> run,
        CancellationToken ct)
    {
        var tasks = branches.Select(run).ToArray();
        try
        {
            return await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return tasks.Where(task => task.IsCompletedSuccessfully).Select(task => task.Result).ToList();
        }
    }

    private async Task<BranchOutcome> ExecuteParallelStepAsync(
        Step step,
        string key,
        Dictionary<string, object> baseContext,
        StepInputScope input,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var namedKey = $"{step.ExpertName}.output";

        // Sub-mission in parallel block → recurse with isolated child context.
        if (attempt.Ast.FindMission(step.ExpertName) is not null)
        {
            var sub = await RunSubMissionAsync(step, key, baseContext, attempt, ct);
            return new BranchOutcome(sub.FailReason, namedKey, sub.Text, sub.Halt);
        }

        var expert = ResolveExpert(attempt.Experts, step);

        // Each parallel step gets its own context copy so with-bindings don't interfere.
        var localContext = new Dictionary<string, object>(baseContext, StringComparer.Ordinal);
        ApplyBindings(step, localContext);

        var invocation = await InvokeStepAsync(step, key, expert, localContext, input, attempt, inParallel: true, ct);
        if (invocation.RootCalls is { } calls)
            return new BranchOutcome(null, namedKey, string.Empty,
                await PauseAsync(key, step, expert, invocation, calls, attempt, ct));

        // Parallel steps may call the sink concurrently and retain their own facts/path/attempt;
        // there is no global sequence across them.
        var envelope = invocation.Envelope;
        if (!invocation.Replayed)
            await TraceStepCompletedAsync(step, key, expert, envelope, attempt, ct);

        return new BranchOutcome(StepFailReason(step, envelope), namedKey, envelope.Text, invocation.Halt);
    }

    // Sub-mission: the step name matches a declared mission, so recurse under the step's key with
    // its with-bindings as the child's vars. No synthetic lifecycle fact is emitted for the
    // sub-mission invocation itself — the actual experts inside it, at the deeper path
    // CreateChildOptions builds, are the visible trail. A halting sub-mission carries its result as
    // the halt and no fail reason; otherwise the fail reason is set only when it failed.
    private async Task<SubMissionOutcome> RunSubMissionAsync(
        Step step,
        string key,
        Dictionary<string, object> context,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var childVars = step.Context.ToDictionary(
            b => b.Key,
            b => ContextBuilder.ResolveBindingValue(b.Value, context),
            StringComparer.Ordinal);

        var result = await RunCoreAsync(attempt.Ast, attempt.Experts,
            CreateChildOptions(attempt.Options, step.ExpertName, childVars, attempt.MissionPath), attempt.Run, ChildPrefix(key), ct);

        return Halts(result)
            ? new SubMissionOutcome(result.Text, null, result)
            : new SubMissionOutcome(result.Text, SubMissionFailReason(step, result), null);
    }

    // Builds a child mission's options for RunSubMissionAsync.
    // Deliberately inherits only tracing, model mode and the execution workspace, so a
    // sub-mission runs isolated under its own path (e.g. [Janus, Negotiate] and [Janus, Implement]
    // stay distinct). Root tools are not options state: they reach a child through the run's
    // pause scope.
    private static PipelineRunOptions CreateChildOptions(
        PipelineRunOptions parent,
        string childMissionName,
        Dictionary<string, string> childVars,
        IReadOnlyList<string> parentPath)
        => new(
            childMissionName,
            childVars,
            OnTrace: parent.OnTrace,
            MissionPath: [.. parentPath, childMissionName])
        {
            StreamLlmDeltas = parent.StreamLlmDeltas,
            RecordModelCalls = parent.RecordModelCalls,
            ExecutionWorkspace = parent.ExecutionWorkspace,
        };

    private static void ApplyBindings(Step step, Dictionary<string, object> context)
    {
        foreach (var binding in step.Context)
            context[binding.Key] = ContextBuilder.ResolveBindingValue(binding.Value, context);
    }

    private static string? StepFailReason(Step step, StepEnvelope envelope)
        => FailReason(step, envelope.Status == StepEnvelope.Fail, envelope.Reason, "step failed");

    private static string? SubMissionFailReason(Step step, MissionResult subResult)
        => FailReason(step, subResult.Status == MissionStatus.Fail, subResult.FailReason, "sub-mission failed");

    // A failing step's reason, prefixed with its name so the mission result says which step failed.
    private static string? FailReason(Step step, bool failed, string? reason, string fallback)
        => failed ? $"[{step.ExpertName}] {reason ?? fallback}" : null;

    // Only an acknowledged start can identify the following model facts.
    private static async Task<PipelineStepStarted?> TraceStepStartedAsync(
        Step step, string key, ExpertDefinition expert, MissionAttempt attempt, CancellationToken ct)
    {
        if (attempt.Options.OnTrace is not { } onStarted) return null;
        var started = new PipelineStepStarted(attempt.Options.MissionName, attempt.MissionPath, step.ExpertName,
            expert.Kind, attempt.Number) { StepKey = key };
        await onStarted(started, attempt.ReportingToken(ct));
        return attempt.Options.RecordModelCalls && expert.Kind == ExpertKinds.Llm ? started : null;
    }

    private static async Task TraceStepCompletedAsync(
        Step step,
        string key,
        ExpertDefinition expert,
        StepEnvelope envelope,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        if (attempt.Options.OnTrace is { } onCompleted)
            await onCompleted(new PipelineStepCompleted(attempt.Options.MissionName, attempt.MissionPath, step.ExpertName,
                expert.Kind, attempt.Number, envelope) { StepKey = key }, attempt.ReportingToken(ct));
    }

    // ------------------------------------------------------------------
    // Step invocation, streaming and pausing
    // ------------------------------------------------------------------

    // The one invoke point for a step's expert, shared by sequence and parallel steps. On replay a
    // logged step returns its recorded envelope and writes, and runs or reports nothing. A live
    // step runs and is logged, unless it is an agent that paused on a root tool call.
    private async Task<StepInvocation> InvokeStepAsync(
        Step step,
        string key,
        ExpertDefinition expert,
        Dictionary<string, object> context,
        StepInputScope input,
        MissionAttempt attempt,
        bool inParallel,
        CancellationToken ct)
    {
        var run = attempt.Run;
        if (run.AdvanceReplay(key, step.ExpertName, expert) is { } logged)
            return ReplayLogged(logged, context);

        var inputs = ExpertFields.PrepareInputs(expert, name => ResolveInput(step, input, context, name));
        var client = run.Scope is { ClientInference: true } && expert.Kind == ExpertKinds.Llm;
        var runner = client ? null : RunnerFor(expert, step, attempt.Options, key, attempt.Number);
        var reply = run.InferenceReplyFor(key);
        var recorded = reply is null ? await TraceStepStartedAsync(step, key, expert, attempt, ct) : null;

        var before = new Dictionary<string, object>(context, StringComparer.Ordinal);
        StepEnvelope envelope;
        if (runner is null)
        {
            ct.ThrowIfCancellationRequested();
            if (reply is null) return RequestInference(expert, before, inputs);
            envelope = new StepEnvelope(reply);
        }
        else
        {
            var turn = run.ResumeTurnFor(key);
            object? responseMessages;
            (envelope, responseMessages) = await RunWithInputsAsync(
                runner, step, key, expert, context, inputs, before, turn, attempt, recorded, inParallel, ct);
            if (TakeRootCalls(run, expert, context) is { } calls)
                return new StepInvocation(envelope, Replayed: false, calls, NormalizeToolTurn(turn, responseMessages, calls));
        }

        // A failed model call stops the run. A rejected verdict is a step failure that can loop.
        if (recorded is not null && envelope.Status == StepEnvelope.Fail)
            return new StepInvocation(envelope, false, null, [], new MissionResult(attempt.MissionPath[0], "",
                MissionStatus.Fail, envelope.Reason, attempt.Number, PipelineFailure.ClientInferenceFailed));
        if ((client || recorded is not null) && expert.IsJudge)
            envelope = JudgeVerdict.Parse(envelope.Text);
        envelope = ExpertFields.Publish(expert, envelope, context);
        var outputs = envelope.Status == StepEnvelope.Fail ? null : expert.OutputKeys;
        run.Record(new PipelineStepLogEntry(key, envelope.Text, envelope.Status, envelope.Reason, StepWrites(before, context, outputs)));
        return new StepInvocation(envelope, Replayed: false, null, []);
    }

    private static StepInvocation RequestInference(ExpertDefinition expert, Dictionary<string, object> snapshot,
        IReadOnlyDictionary<string, object> inputs)
    {
        ApplyInputs(snapshot, inputs);
        var messages = DirectExpertRunner.CopyText(DirectExpertRunner.BuildTextMessages(expert, snapshot));
        var arguments = new Dictionary<string, object?>
        {
            ["messages"] = JsonSerializer.SerializeToElement(messages, PipelineContinuationJsonContext.Default.ClientMessageArray),
        };
        var id = Guid.NewGuid().ToString("N");
        var call = new FunctionCallContent(id, PipelineToolCall.ClientInference, arguments);
        // The checkpoint needs only the pending identity. Prompts and history travel in the request.
        var pending = new FunctionCallContent(id, PipelineToolCall.ClientInference);
        return new StepInvocation(new StepEnvelope(""), false, [call], [new ChatMessage(ChatRole.Assistant, [pending])]);
    }

    private static (object? Value, bool Named) ResolveInput(
        Step step, StepInputScope input, IReadOnlyDictionary<string, object> context, string name)
    {
        if (step.Context.Any(binding => binding.Key == name))
            return (context.GetValueOrDefault(name), true);
        if (input.PipeFields?.Any(field => field.Key == name) == true)
            return (context.GetValueOrDefault(name), false);
        return (input.Named.GetValueOrDefault(name), true);
    }

    private static void ApplyInputs(Dictionary<string, object> context, IReadOnlyDictionary<string, object> inputs)
    {
        foreach (var (name, value) in inputs)
            context[name] = value;
    }

    private static async Task<(StepEnvelope Envelope, object? ResponseMessages)> RunWithInputsAsync(
        IExpertRunner runner, Step step, string key, ExpertDefinition expert, Dictionary<string, object> context,
        IReadOnlyDictionary<string, object> inputs, IReadOnlyDictionary<string, object> before,
        IReadOnlyList<ChatMessage>? turn, MissionAttempt attempt, PipelineStepStarted? recorded, bool inParallel, CancellationToken ct)
    {
        ApplyInputs(context, inputs);
        AttachTools(expert, context, attempt.Run, turn);
        try
        {
            if (attempt.Options.RecordModelCalls) ct.ThrowIfCancellationRequested();
            if (recorded is not null)
            {
                var direct = runner as DirectExpertRunner
                    ?? throw new InvalidOperationException("Recorded model calls require DirectExpertRunner.");
                return (await direct.RunRecordedAsync(expert, context, recorded, attempt.Options.OnTrace!,
                    attempt.Run.ReportingToken, ct), null);
            }
            return await RunExpertAsync(runner, step, key, expert, context, attempt, inParallel, ct);
        }
        catch (OperationCanceledException) when (attempt.Options.RecordModelCalls && ct.IsCancellationRequested
            && !attempt.Run.ReportingToken.IsCancellationRequested)
        {
            var cancelled = new StepEnvelope("", StepEnvelope.Fail, ParallelStepCancelled);
            await TraceStepCompletedAsync(step, key, expert, cancelled, attempt, ct);
            throw;
        }
        finally
        {
            foreach (var (name, value) in inputs)
            {
                if (!context.TryGetValue(name, out var current) || !Equals(current, value)) continue;
                if (before.TryGetValue(name, out var original))
                    context[name] = original;
                else
                    context.Remove(name);
            }
        }
    }

    private static StepInvocation ReplayLogged(PipelineStepLogEntry logged, Dictionary<string, object> context)
    {
        foreach (var (name, value) in logged.Writes)
            context[name] = value.ToContextValue();
        return new StepInvocation(new StepEnvelope(logged.Text, logged.Status, logged.Reason), Replayed: true, null, []);
    }

    // Root tools (and a resumed tool turn) attach to agent experts' calls only, at every depth —
    // enrichment and verification experts never see them.
    private static void AttachTools(
        ExpertDefinition expert,
        Dictionary<string, object> context,
        RunState run,
        IReadOnlyList<ChatMessage>? turn)
    {
        if (!expert.IsAgent || run.Scope is not { ClientInference: false } scope) return;

        context[ContextKeys.Tools] = scope.Tools;
        // One call per pause is Core's rule (PipelineToolPause holds exactly one ToolCall).
        context[ContextKeys.AllowMultipleToolCalls] = false;
        if (turn is not null)
            context[ContextKeys.ToolTurnMessages] = turn;
    }

    // Runs the expert, then always strips the per-call tool hand-off from the context. A sequence
    // step's failure is wrapped with its name; a parallel step's propagates as thrown.
    private static async Task<(StepEnvelope Envelope, object? ResponseMessages)> RunExpertAsync(
        IExpertRunner runner,
        Step step,
        string key,
        ExpertDefinition expert,
        Dictionary<string, object> context,
        MissionAttempt attempt,
        bool inParallel,
        CancellationToken ct)
    {
        StepEnvelope envelope;
        object? responseMessages;
        try
        {
            envelope = inParallel
                ? await runner.RunAsync(expert, context, ct)
                : await InvokeExpertAsync(runner, expert, context, step.ExpertName, key, attempt, ct);
        }
        catch (Exception ex) when (!inParallel && ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Step '{step.ExpertName}' failed: {ex.Message}", ex);
        }
        finally
        {
            responseMessages = DetachTools(context);
        }

        return (envelope, responseMessages);
    }

    // The one place a sequence step's expert is invoked. It streams only when the
    // durable executor sets StreamLlmDeltas and the step is a tool-free, non-judge llm step.
    // OnTrace alone never forces streaming: runners that do not override StreamAsync use
    // IExpertRunner's text-only default, which cannot preserve a failing StepEnvelope.
    private static async Task<StepEnvelope> InvokeExpertAsync(
        IExpertRunner runner,
        ExpertDefinition expert,
        Dictionary<string, object> context,
        string expertName,
        string key,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var options = attempt.Options;
        if (!StreamsStep(expert, context, options))
            return await runner.RunAsync(expert, context, ct);

        var text = new StringBuilder();
        await foreach (var chunk in runner.StreamAsync(expert, context, ct))
        {
            text.Append(chunk);

            if (options.OnTrace is { } onDelta && !string.IsNullOrEmpty(chunk))
                await onDelta(new PipelineStepDelta(options.MissionName, attempt.MissionPath, expertName, expert.Kind, attempt.Number, chunk) { StepKey = key }, ct);
        }

        // A non-judge llm step streams plain text and always passes.
        return new StepEnvelope(text.ToString());
    }

    private static bool StreamsStep(ExpertDefinition expert, Dictionary<string, object> context, PipelineRunOptions options) =>
        options.StreamLlmDeltas && expert.Kind == ExpertKinds.Llm && !expert.IsJudge
        && !context.ContainsKey(ContextKeys.Tools);

    // Removes what AttachTools and the runner put on the context for this call only; returns the
    // provider's complete reply messages, when the runner left them.
    private static object? DetachTools(Dictionary<string, object> context)
    {
        context.Remove(ContextKeys.Tools);
        context.Remove(ContextKeys.AllowMultipleToolCalls);
        context.Remove(ContextKeys.ToolTurnMessages);
        context.Remove(ContextKeys.ToolResponseMessages, out var responseMessages);
        return responseMessages;
    }

    // An agent in a pausable run that asked for root tool calls pauses instead of being logged.
    private static IReadOnlyList<FunctionCallContent>? TakeRootCalls(
        RunState run, ExpertDefinition expert, Dictionary<string, object> context)
        => run.Scope is { ClientInference: false } && expert.IsAgent
           && context.Remove(ContextKeys.ToolCalls, out var raw) && raw is IReadOnlyList<FunctionCallContent> calls
            ? calls
            : null;

    // Existing call-only runners and complete provider replies converge before checkpointing.
    private static IReadOnlyList<ChatMessage> NormalizeToolTurn(IReadOnlyList<ChatMessage>? turn,
        object? responseMessages, IReadOnlyList<FunctionCallContent> calls) =>
        [.. turn ?? [], .. responseMessages is IReadOnlyList<ChatMessage> messages
            ? messages : [new ChatMessage(ChatRole.Assistant, [.. calls])]];

    // A root tool call ends the whole run. The checkpoint holds the log of completed steps, this
    // step's key, and its tool turn so far, so a resume can replay up to here and continue the turn.
    private async Task<MissionResult> PauseAsync(
        string key,
        Step step,
        ExpertDefinition expert,
        StepInvocation invocation,
        IReadOnlyList<FunctionCallContent> calls,
        MissionAttempt attempt,
        CancellationToken ct)
    {
        var scope = attempt.Run.Scope!;
        if (!scope.ClientInference)
            await TraceStepCompletedAsync(step, key, expert, invocation.Envelope, attempt, ct);

        if (calls.Count != 1) return Failure(scope.RootMissionName, PipelineFailure.MultipleOutstandingTools);
        var call = PipelineToolCallConversion.From(calls[0]);
        if (!PipelineContinuationIdentity.Declares(scope.Declarations, call.Name))
            return Failure(scope.RootMissionName, PipelineFailure.UnsupportedTool);

        if (attempt.Options.OnTrace is { } onCheckpointed)
            await onCheckpointed(new PipelineRootToolCheckpointed(attempt.Options.MissionName, attempt.MissionPath, step.ExpertName, expert.Kind, attempt.Number, call) { StepKey = key }, ct);

        var ordinal = scope.NextOrdinal();
        RegisterIssuedContinuation(scope.RootExecutionId, ordinal);
        var checkpoint = new PipelineContinuationCheckpoint(PipelineCheckpointCodec.CheckpointVersion,
            Guid.NewGuid().ToString("N"), scope.RootExecutionId, ordinal, scope.RootMissionName,
            scope.DefinitionFingerprint, scope.ToolScopeFingerprint, scope.Declarations, attempt.MissionPath, step.ExpertName,
            attempt.Number, invocation.Turn, scope.RootInputs, scope.AdmittedInputNames,
            attempt.Run.LogSnapshot(), key);
        var pause = new PipelineToolPause(scope.RootMissionName, attempt.MissionPath, step.ExpertName, attempt.Number, call,
            new PipelineContinuation(PipelineCheckpointCodec.EnvelopeVersion, PipelineCheckpointCodec.Write(checkpoint)));
        return new MissionResult(scope.RootMissionName, string.Empty, MissionStatus.Pass, Attempts: attempt.Number, Pause: pause);
    }

    // ------------------------------------------------------------------
    // Step keys and the replay log
    // ------------------------------------------------------------------

    // One segment per call level, root to step: Mission@attempt#elementIndex[.branchIndex].
    // Names alone collide (Child -> Child, a loop retry).
    private static string StepKey(string prefix, string missionName, int attempt, int elementIndex)
        => $"{prefix}{missionName}@{attempt}#{elementIndex}";

    private static string ChildPrefix(string stepKey) => $"{stepKey}/";

    // Record the expert's changed data values. Provider tool objects are re-derived, never logged.
    private static Dictionary<string, PipelineLoggedValue> StepWrites(
        Dictionary<string, object> before,
        Dictionary<string, object> after,
        IReadOnlyList<KeyValuePair<string, string>>? outputs)
    {
        var alwaysRecord = outputs?.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        var writes = new Dictionary<string, PipelineLoggedValue>(StringComparer.Ordinal);
        foreach (var (key, value) in after)
        {
            if (alwaysRecord?.Contains(key) != true && before.TryGetValue(key, out var previous) && Equals(previous, value)) continue;
            if (PipelineLoggedValue.From(value) is { } logged) writes[key] = logged;
        }
        return writes;
    }

    // ------------------------------------------------------------------
    // Resolution
    // ------------------------------------------------------------------

    private static ExpertDefinition ResolveExpert(IReadOnlyDictionary<string, ExpertDefinition> experts, Step step)
        => experts.TryGetValue(step.ExpertName, out var expert)
            ? expert
            : throw new InvalidOperationException(
                $"Expert '{step.ExpertName}' not found. " +
                "Run 'forge validate' to check your mission before running.");

    private IExpertRunner RunnerFor(ExpertDefinition expert, Step step, PipelineRunOptions options, string key, int attempt) => expert.Kind switch
    {
        ExpertKinds.Http        => new HttpExpertRunner(),
        ExpertKinds.Rule        => new RuleExpertRunner(),
        ExpertKinds.Onnx        => new OnnxExpertRunner(),
        ExpertKinds.Exec        => new ExecExpertRunner(_execution.DefaultTimeout, options.ExecutionWorkspace, key, attempt),
        ExpertKinds.Search      => new SearchExpertRunner(_webSearch
                                   ?? throw new InvalidOperationException(
                                       "kind: search requires a configured IWebSearch (Scout). " +
                                       "Pass one to the PipelineRunner constructor.")),
        ExpertKinds.Llm         => ResolveRunner(step.Using),
        _                       => throw new InvalidOperationException(
                                       $"Expert '{expert.Name}' has unknown kind '{expert.Kind}'.")
    };

    private IExpertRunner ResolveRunner(string? profileName)
    {
        var key = profileName ?? DefaultProfile;
        return _runners.TryGetValue(key, out var runner)
            ? runner
            : throw new InvalidOperationException(
                $"Provider profile '{key}' not found. " +
                $"Add [providers.{key}] to forge.toml. Available: {string.Join(", ", _runners.Keys)}");
    }

    // ------------------------------------------------------------------
    // Continuation identity: root inputs, local resume ordinals
    // ------------------------------------------------------------------

    private static IReadOnlyDictionary<string, string> RootInputs(
        IReadOnlyList<string> admittedNames, IReadOnlyDictionary<string, string>? vars)
        => (vars ?? new Dictionary<string, string>())
            .Where(pair => admittedNames.Contains(pair.Key, StringComparer.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private PipelineFailure? ConsumeLocalContinuation(PipelineContinuationCheckpoint checkpoint)
    {
        lock (_localResumeGate)
        {
            if (!_localContinuations.TryGetValue(checkpoint.RootExecutionId, out var state))
                return _locallyResumedContinuations.Add(checkpoint.SessionId) ? null : PipelineFailure.DuplicateContinuation;
            if (checkpoint.ContinuationOrdinal < state.CurrentOrdinal) return PipelineFailure.LateContinuation;
            if (checkpoint.ContinuationOrdinal > state.CurrentOrdinal) return PipelineFailure.InvalidContinuation;
            if (!state.Consumed.Add(checkpoint.ContinuationOrdinal)) return PipelineFailure.DuplicateContinuation;
            return null;
        }
    }

    private void RegisterIssuedContinuation(string rootExecutionId, int ordinal)
    {
        lock (_localResumeGate)
        {
            if (!_localContinuations.TryGetValue(rootExecutionId, out var state))
                _localContinuations[rootExecutionId] = state = new LocalContinuationState();
            state.CurrentOrdinal = ordinal;
        }
    }

    // ------------------------------------------------------------------
    // Run state
    // ------------------------------------------------------------------

    // What stays fixed across every step of one loop attempt of one mission.
    private sealed record MissionAttempt(
        Program Ast,
        IReadOnlyDictionary<string, ExpertDefinition> Experts,
        PipelineRunOptions Options,
        RunState Run,
        IReadOnlyList<string> MissionPath,
        int Number)
    {
        public CancellationToken ReportingToken(CancellationToken branchToken) =>
            Options.RecordModelCalls ? Run.ReportingToken : branchToken;
    }

    private sealed record StepInputScope(
        IReadOnlyDictionary<string, object> Named, IReadOnlyList<KeyValuePair<string, string>>? PipeFields = null);

    private sealed record StepOutcome(
        string? FailReason, MissionResult? Halt, IReadOnlyList<KeyValuePair<string, string>>? OutputFields = null);

    private sealed record BranchOutcome(string? FailReason, string NamedKey, string Output, MissionResult? Halt);

    private sealed record SubMissionOutcome(string Text, string? FailReason, MissionResult? Halt);

    private sealed record StepInvocation(
        StepEnvelope Envelope,
        bool Replayed,
        IReadOnlyList<FunctionCallContent>? RootCalls,
        IReadOnlyList<ChatMessage> Turn,
        MissionResult? Halt = null);

    /// <summary>
    /// One root run's shared state: the log of completed steps and, on a resume, the paused step
    /// to replay up to. Everything before the paused step in run order is in the log and nothing
    /// after it is, so one phase flag tells every invoke point whether it is replaying.
    /// </summary>
    private sealed class RunState
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, PipelineStepLogEntry> _log = new(StringComparer.Ordinal);
        private readonly string? _pausedKey;
        private readonly string? _pausedExpert;
        private readonly IReadOnlyList<ChatMessage>? _resumeTurn;
        private readonly string? _inferenceReply;

        public RunState(PauseScope? scope = null) => Scope = scope;

        public CancellationToken ReportingToken { get; init; }

        public RunState(PauseScope scope, PipelineContinuationCheckpoint checkpoint, PipelineToolResult result)
            : this(scope)
        {
            foreach (var entry in checkpoint.Log)
                _log[entry.Key] = entry;
            _pausedKey = checkpoint.PausedKey;
            _pausedExpert = checkpoint.ExpertName;
            if (scope.ClientInference) _inferenceReply = result.Content;
            else _resumeTurn = PipelineContinuationIdentity.ResumedTurn(checkpoint, result);
            Replaying = true;
        }

        /// <summary>Set when the run can pause on a root tool call.</summary>
        public PauseScope? Scope { get; }

        public bool Replaying { get; private set; }

        /// <summary>Moves the replay past this step: returns its logged entry, or null when the step
        /// runs now. Reaching the paused agent ends the replay; a step that is neither logged nor the
        /// paused agent throws <see cref="ReplayDivergedException"/>.</summary>
        public PipelineStepLogEntry? AdvanceReplay(string key, string expertName, ExpertDefinition expert)
        {
            if (!Replaying) return null;
            lock (_gate)
            {
                if (_log.TryGetValue(key, out var entry)) return entry;
            }
            if (key != _pausedKey || expertName != _pausedExpert || !Scope!.CanPause(expert))
                throw new ReplayDivergedException();
            Replaying = false;
            return null;
        }

        public IReadOnlyList<ChatMessage>? ResumeTurnFor(string key) => key == _pausedKey ? _resumeTurn : null;
        public string? InferenceReplyFor(string key) => key == _pausedKey ? _inferenceReply : null;

        public void Record(PipelineStepLogEntry entry)
        {
            lock (_gate) _log[entry.Key] = entry;
        }

        public IReadOnlyList<PipelineStepLogEntry> LogSnapshot()
        {
            lock (_gate) return [.. _log.Values];
        }
    }

    /// <summary>The root tool declarations and continuation identity of a pausable run.</summary>
    private sealed class PauseScope(
        IList<AITool> tools,
        IReadOnlyList<PipelineToolDeclaration> declarations,
        string rootMissionName,
        string definitionFingerprint,
        IReadOnlyDictionary<string, string> rootInputs,
        IReadOnlyList<string> admittedInputNames,
        string rootExecutionId,
        int ordinal)
    {
        private int _ordinal = ordinal;

        public IList<AITool> Tools { get; } = tools;
        public bool ClientInference { get; } = declarations is [{ Name: PipelineToolCall.ClientInference }];
        public bool CanPause(ExpertDefinition expert) => ClientInference ? expert.Kind == ExpertKinds.Llm : expert.IsAgent;
        public IReadOnlyList<PipelineToolDeclaration> Declarations { get; } = declarations;
        public string RootMissionName { get; } = rootMissionName;
        public string DefinitionFingerprint { get; } = definitionFingerprint;
        public string ToolScopeFingerprint { get; } = PipelineContinuationIdentity.ScopeFingerprint(declarations);
        public IReadOnlyDictionary<string, string> RootInputs { get; } = rootInputs;
        public IReadOnlyList<string> AdmittedInputNames { get; } = admittedInputNames;
        public string RootExecutionId { get; } = rootExecutionId;

        public int NextOrdinal() => ++_ordinal;
    }

    private sealed class ReplayDivergedException()
        : Exception("Replay reached a step that is neither logged nor the paused agent.");

    private sealed class LocalContinuationState
    {
        public int CurrentOrdinal { get; set; }
        public HashSet<int> Consumed { get; } = [];
    }
}
