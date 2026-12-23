using ForgeMission.Core.Adapters;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Runtime;
using ForgeMission.Parser;
using ForgeMission.Scout;
using Microsoft.Extensions.AI;
using StubChatClient = ForgeMission.Tests.Adapters.DirectExpertRunnerTests.StubChatClient;

namespace ForgeMission.Tests.Runtime;

/// <summary>
/// Phase 43.16 Task 3 — the awaited PipelineTraceEvent seam. Covers the nested Janus-shaped
/// trace, awaited started/completed ordering (including the gate proof), and the closed
/// tool-request shape. The Scout lifecycle test (SearchMissionPipelineTests) covers the same
/// seam for the pre-existing OnStepStart-derived behavior, now observed through OnTrace.
/// </summary>
public class PipelineTraceTests
{
    [Fact]
    public async Task Recording_awaits_request_and_keeps_nonjudge_envelope_as_text()
    {
        var ast = MclParser.Parse("mission Root(message) = { Draft }");
        var experts = Experts("Draft");
        experts["Draft"] = experts["Draft"] with { SystemPrompt = "Answer {{message}}" };
        var client = new StubChatClient("fail");
        var events = new List<PipelineTraceEvent>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new PipelineRunOptions("Root", new Dictionary<string, string> { ["message"] = "hello" },
            OnTrace: (fact, _) =>
            {
                events.Add(fact);
                return fact is PipelineModelRequested ? gate.Task : Task.CompletedTask;
            }) { RecordModelCalls = true, ChatHistory = new ChatHistory([]) };

        var run = new PipelineRunner(new DirectExpertRunner(client)).RunAsync(ast, experts, options);
        Assert.Empty(client.Requests);
        Assert.IsType<PipelineStepStarted>(events[0]);
        var request = Assert.IsType<PipelineModelRequested>(events[1]);
        Assert.Equal([new ClientMessage("system", "Answer hello"), new ClientMessage("user", "hello")], request.Messages);
        gate.SetResult();

        var result = await run;
        const string reply = """{"text":"stub output","status":"fail","reason":"stub reason"}""";
        Assert.Equal(request.Messages, Assert.Single(client.Requests).Select(m => new ClientMessage(m.Role.Value, m.Text)));
        Assert.Null(client.ResponseFormat);
        Assert.Equal(reply, Assert.IsType<PipelineModelSucceeded>(events[2]).Text);
        Assert.Equal(reply, Assert.IsType<PipelineStepCompleted>(events[3]).Envelope.Text);
        Assert.Equal(MissionStatus.Pass, result.Status);
        Assert.Equal(reply, result.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recording_write_failure_stops_before_call_or_after_one_reply(bool failRequest)
    {
        var ast = MclParser.Parse("mission Root loop(2) = { Draft }");
        var client = new StubChatClient("pass");
        var events = new List<PipelineTraceEvent>();
        var failure = new IOException("Recording unavailable");
        var options = new PipelineRunOptions("Root", OnTrace: (fact, _) =>
        {
            events.Add(fact);
            return (failRequest ? fact is PipelineModelRequested : fact is PipelineModelSucceeded)
                ? Task.FromException(failure) : Task.CompletedTask;
        }) { RecordModelCalls = true };

        var runner = new PipelineRunner(new DirectExpertRunner(client));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => runner.RunAsync(ast, Experts("Draft"), options)));
        Assert.Equal(failRequest ? 0 : 1, client.Requests.Count);
        Assert.DoesNotContain(events, fact => fact is PipelineModelFailed or PipelineStepCompleted);
    }

    [Fact]
    public async Task Recording_reports_exact_judge_prompt_and_raw_rejected_verdict_before_retry()
    {
        var ast = MclParser.Parse("mission Root loop(2) = { Review }");
        var experts = Experts("Review");
        experts["Review"] = experts["Review"] with { Role = "judge" };
        var client = new StubChatClient("pass", response: new ChatResponse([new ChatMessage(ChatRole.Assistant, "yes")]));
        var events = new List<PipelineTraceEvent>();
        var result = await new PipelineRunner(new DirectExpertRunner(client)).RunAsync(ast, experts, Recording(events));

        Assert.Equal(MissionStatus.Fail, result.Status);
        Assert.Contains("valid verdict", result.FailReason);
        var prompt = "You are Review.\nReturn only a JSON verdict matching this schema:\n" + DirectExpertRunner.StepEnvelopeSchemaJson;
        Assert.Equal(prompt, client.Requests[0][0].Text);
        Assert.Equal(prompt, Assert.IsType<PipelineModelRequested>(events[1]).Messages[0].Text);
        Assert.Equal("yes", Assert.IsType<PipelineModelSucceeded>(events[2]).Text);
        Assert.Equal("fail", Assert.IsType<PipelineStepCompleted>(events[3]).Envelope.Status);
        Assert.Equal([1, 2], events.OfType<PipelineModelSucceeded>().Select(fact => fact.Attempt));
        Assert.DoesNotContain(events, fact => fact is PipelineModelFailed);
    }

    [Fact]
    public async Task Recording_orders_nested_repeated_parallel_calls_by_step_key()
    {
        var ast = MclParser.Parse("mission Root = { parallel { Child Child } }\nmission Child = { Draft }");
        var client = new StubChatClient("pass");
        var events = new List<PipelineTraceEvent>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new PipelineRunOptions("Root", OnTrace: (fact, _) =>
        {
            events.Add(fact);
            return fact is PipelineModelSucceeded ? gate.Task : Task.CompletedTask;
        }) { RecordModelCalls = true };
        var run = new PipelineRunner(new DirectExpertRunner(client)).RunAsync(ast, Experts("Draft"), options);
        Assert.Single(client.Requests);
        Assert.Single(events.OfType<PipelineStepStarted>());
        gate.SetResult();
        Assert.Equal(MissionStatus.Pass, (await run).Status);
        Assert.Equal(8, events.Count);
        Assert.All(events, fact => Assert.Equal(["Root", "Child"], fact.MissionPath));
        Assert.All(events.Take(4), fact => Assert.Equal("Root@1#0.0/Child@1#0", fact.StepKey));
        Assert.All(events.Skip(4), fact => Assert.Equal("Root@1#0.1/Child@1#0", fact.StepKey));
    }

    [Theory]
    [InlineData("blank", "Client inference did not return a successful, nonblank reply.")]
    [InlineData("adapter", "Client inference timed out.")]
    [InlineData("provider", "The model provider returned a failed response.")]
    public async Task Recording_halts_on_safe_failure_without_retry(string mode, string expected)
    {
        var ast = MclParser.Parse("mission Root loop(2) = { Draft }");
        IChatClient client = mode switch
        {
            "blank" => new StubChatClient("pass", response: new ChatResponse([new ChatMessage(ChatRole.Assistant, " ")])),
            "adapter" => new FailedClient(new ModelInvocationException("Client inference timed out.")),
            _ => new FailedClient(new IOException("private provider data")),
        };
        var events = new List<PipelineTraceEvent>();
        var result = await new PipelineRunner(new DirectExpertRunner(client)).RunAsync(ast, Experts("Draft"), Recording(events));
        Assert.Equal(PipelineFailure.ClientInferenceFailed, result.Failure);
        Assert.Equal(expected, result.FailReason);
        Assert.Collection(events,
            fact => Assert.IsType<PipelineStepStarted>(fact),
            fact => Assert.IsType<PipelineModelRequested>(fact),
            fact => Assert.Equal(expected, Assert.IsType<PipelineModelFailed>(fact).Reason),
            fact => Assert.Equal(expected, Assert.IsType<PipelineStepCompleted>(fact).Envelope.Reason));
    }

    [Fact]
    public async Task Recording_propagates_whole_run_cancellation()
    {
        var ast = MclParser.Parse("mission Root = { Draft }");
        using var cancellation = new CancellationTokenSource();
        var client = new StubChatClient("pass");
        var options = new PipelineRunOptions("Root", OnTrace: (fact, _) =>
        {
            Assert.True(fact is PipelineStepStarted or PipelineModelRequested);
            if (fact is PipelineModelRequested) cancellation.Cancel();
            return Task.CompletedTask;
        }) { RecordModelCalls = true };
        var runner = new PipelineRunner(new DirectExpertRunner(client));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(ast, Experts("Draft"), options, cancellation.Token));
        Assert.Empty(client.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recording_honors_cancellation_after_raw_reply_or_step_completion(bool cancelAtStepCompletion)
    {
        var ast = MclParser.Parse("mission Root = { Draft }");
        using var cancellation = new CancellationTokenSource();
        var client = new StubChatClient("pass");
        var events = new List<PipelineTraceEvent>();
        var options = new PipelineRunOptions("Root", OnTrace: (fact, _) =>
        {
            events.Add(fact);
            if (cancelAtStepCompletion ? fact is PipelineStepCompleted : fact is PipelineModelSucceeded)
                cancellation.Cancel();
            return Task.CompletedTask;
        }) { RecordModelCalls = true };

        var runner = new PipelineRunner(new DirectExpertRunner(client));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(ast, Experts("Draft"), options, cancellation.Token));
        Assert.Single(client.Requests);
        Assert.Equal(cancelAtStepCompletion ? 4 : 3, events.Count);
        Assert.IsType<PipelineStepStarted>(events[0]);
        Assert.IsType<PipelineModelRequested>(events[1]);
        var reply = Assert.IsType<PipelineModelSucceeded>(events[2]);
        if (cancelAtStepCompletion)
            Assert.Equal(reply.Text, Assert.IsType<PipelineStepCompleted>(events[3]).Envelope.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recording_cancelled_completion_write_stops_parallel_loop_even_if_sibling_fails(bool siblingFails)
    {
        var ast = MclParser.Parse("mission Root loop(2) = { parallel { First Second } }");
        var experts = Experts("First", "Second");
        experts["First"] = experts["First"] with { Kind = ExpertKinds.Rule, Check = "word_count >= 0" };
        experts["Second"] = experts["Second"] with { Kind = ExpertKinds.Rule, Check = siblingFails ? "word_count >= 1" : "word_count >= 0" };
        var failure = new OperationCanceledException("History write timed out.");
        var events = new System.Collections.Concurrent.ConcurrentQueue<PipelineTraceEvent>();
        var options = new PipelineRunOptions("Root", OnTrace: (fact, _) =>
        {
            events.Enqueue(fact);
            if (fact is PipelineStepCompleted { ExpertName: "First", Attempt: 1 }) throw failure;
            return Task.CompletedTask;
        }) { RecordModelCalls = true };

        var runner = new PipelineRunner(new Dictionary<string, IExpertRunner>());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(ast, experts, options));
        Assert.Same(failure, error.InnerException);
        Assert.All(events, fact => Assert.Equal(1, fact.Attempt));
        var second = Assert.Single(events.OfType<PipelineStepCompleted>(), fact => fact.ExpertName == "Second");
        Assert.Equal(siblingFails ? "fail" : "pass", second.Envelope.Status);
    }

    [Fact]
    public async Task Recording_closes_cancelled_nested_sibling_once_before_loop_succeeds()
    {
        var ast = MclParser.Parse("""
            mission Root loop(2) = { parallel { Child Gate } }
            mission Child = { Search(query: "slow") }
            mission Gate = { Search(query: "gate") -> Check }
            """);
        var experts = Experts("Search", "Check");
        experts["Search"] = experts["Search"] with { Kind = ExpertKinds.Search };
        experts["Check"] = experts["Check"] with { Kind = ExpertKinds.Rule, Check = "word_count >= 1" };
        var events = new System.Collections.Concurrent.ConcurrentQueue<PipelineTraceEvent>();
        using var run = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var options = new PipelineRunOptions("Root", OnTrace: (fact, token) =>
        {
            Assert.Equal(run.Token, token);
            events.Enqueue(fact);
            return Task.CompletedTask;
        }) { RecordModelCalls = true };
        var runner = new PipelineRunner(new Dictionary<string, IExpertRunner>(), webSearch: new SiblingSearch());
        var result = await runner.RunAsync(ast, experts, options, run.Token);

        Assert.Equal(MissionStatus.Pass, result.Status);
        Assert.Equal(2, result.Attempts);
        var child = events.Where(fact => fact.MissionName == "Child").ToArray();
        Assert.Equal(4, child.Length);
        var cancelled = Assert.IsType<PipelineStepCompleted>(child[1]);
        Assert.Equal("Root@1#0.0/Child@1#0", cancelled.StepKey);
        Assert.Equal("fail", cancelled.Envelope.Status);
        Assert.Contains("cancelled", cancelled.Envelope.Reason);
        Assert.Empty(cancelled.Envelope.Text);
        Assert.Equal("Root@2#0.0/Child@1#0", Assert.IsType<PipelineStepStarted>(child[2]).StepKey);
        Assert.Equal("pass", Assert.IsType<PipelineStepCompleted>(child[3]).Envelope.Status);
        Assert.DoesNotContain(events, fact => fact is PipelineModelFailed);
    }

    private static PipelineRunOptions Recording(List<PipelineTraceEvent> events) =>
        new("Root", OnTrace: (fact, _) => { events.Add(fact); return Task.CompletedTask; }) { RecordModelCalls = true };

    private sealed class FailedClient(Exception error) : DelegatingChatClient(new StubChatClient("pass"))
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw error;
    }

    private sealed class SiblingSearch : IWebSearch
    {
        private int _attempt;

        public async Task<WebSearchResult> SearchAsync(WebSearchRequest request, CancellationToken ct = default)
        {
            if (request.Query == "slow" && ++_attempt == 1)
                await Task.Delay(Timeout.Infinite, ct);
            return new WebSearchResult("stub", _attempt == 1 ? "" : "ok", []);
        }
    }

    [Fact]
    public async Task Step_keys_distinguish_parallel_nested_and_repeated_calls()
    {
        var ast = MclParser.Parse("mission Root = { parallel { Child Child } -> Draft }\nmission Child = { Draft }");
        var events = new System.Collections.Concurrent.ConcurrentBag<PipelineTraceEvent>();
        await new PipelineRunner(new StubExpertRunner((_, _) => new StepEnvelope("done")))
            .RunAsync(ast, Experts("Draft"), new PipelineRunOptions("Root", OnTrace: (fact, _) => { events.Add(fact); return Task.CompletedTask; }) { StreamLlmDeltas = true });
        Assert.Equal(["Root@1#0.0/Child@1#0", "Root@1#0.1/Child@1#0", "Root@1#1"],
            events.OfType<PipelineStepCompleted>().Select(e => e.StepKey).Order(StringComparer.Ordinal));
        Assert.All(events, fact => Assert.False(string.IsNullOrWhiteSpace(fact.StepKey)));
        Assert.Equal(["Root@1#0.0/Child@1#0", "Root@1#0.1/Child@1#0", "Root@1#1"],
            events.OfType<PipelineStepDelta>().Select(e => e.StepKey).Order(StringComparer.Ordinal));
        foreach (var started in events.OfType<PipelineStepStarted>())
            Assert.Single(events.OfType<PipelineStepCompleted>(), completed => completed.StepKey == started.StepKey);
    }
    private static ExpertDefinition Expert(string name) =>
        new(name, "Input", "Output", $"You are {name}.");

    private static Dictionary<string, ExpertDefinition> Experts(params string[] names) =>
        names.ToDictionary(n => n, Expert, StringComparer.Ordinal);

    // ── 1. Deterministic nested Janus-shaped trace ──────────────────────────────

    [Fact]
    public async Task JanusShapedMission_TracesNegotiateRetryThenImplementAtCorrectPaths()
    {
        var ast = MclParser.Parse("""
            mission Negotiate loop(2) = {
                Proposer
                -> Approver
            }
            mission Implement = {
                Implementer
            }
            mission Janus = {
                Negotiate
                -> Implement
            }
            """);

        var approverCalls = 0;
        var stub = new StubExpertRunner((name, _) =>
        {
            if (name == "Approver" && ++approverCalls == 1)
                return new StepEnvelope("missing rollback", "fail", "include a rollback plan");
            return new StepEnvelope($"{name} output");
        });

        var events = new List<PipelineTraceEvent>();
        var result = await new PipelineRunner(stub)
            .RunAsync(ast, Experts("Proposer", "Approver", "Implementer"),
                new PipelineRunOptions("Janus", OnTrace: (evt, _) =>
                {
                    events.Add(evt);
                    return Task.CompletedTask;
                }));

        Assert.Equal(MissionStatus.Pass, result.Status);

        var negotiatePath = new[] { "Janus", "Negotiate" };
        var implementPath = new[] { "Janus", "Implement" };

        var proposerCompleted = events.OfType<PipelineStepCompleted>()
            .Where(e => e.ExpertName == "Proposer").ToList();
        var approverCompleted = events.OfType<PipelineStepCompleted>()
            .Where(e => e.ExpertName == "Approver").ToList();
        var implementerStarted = events.OfType<PipelineStepStarted>()
            .Single(e => e.ExpertName == "Implementer");

        // Proposer and Approver completed at [Janus, Negotiate] — the nested sub-mission path,
        // not the root [Janus] path. This is the essential Janus fix CreateChildOptions provides.
        Assert.Equal(2, proposerCompleted.Count);
        Assert.All(proposerCompleted, e => Assert.Equal(negotiatePath, e.MissionPath));
        Assert.Equal(2, approverCompleted.Count);
        Assert.All(approverCompleted, e => Assert.Equal(negotiatePath, e.MissionPath));
        Assert.Equal(["Janus@1#0/Negotiate@1#1", "Janus@1#0/Negotiate@2#1"], approverCompleted.Select(e => e.StepKey));

        // The first Approver completion carries the failed verdict at attempt 1; the second
        // negotiation attempt then occurs and approves at attempt 2.
        Assert.Equal(1, approverCompleted[0].Attempt);
        Assert.Equal("fail", approverCompleted[0].Envelope.Status);
        Assert.Equal(2, approverCompleted[1].Attempt);
        Assert.Equal("pass", approverCompleted[1].Envelope.Status);

        // Implementer runs at [Janus, Implement] only after the approving Approver completion —
        // never before, and never for the rejected first attempt.
        Assert.Equal(implementPath, implementerStarted.MissionPath);
        var implementerStartedIndex = events.IndexOf(implementerStarted);
        var approvingCompletedIndex = events.IndexOf(approverCompleted[1]);
        Assert.True(implementerStartedIndex > approvingCompletedIndex,
            "Implementer must start only after the approving Approver completion.");
    }

    // ── 2. Awaited started/completed ordering ───────────────────────────────────

    [Fact]
    public async Task OnTrace_GatesStepInvocation_AndObservesCompletedBeforeNextStarted()
    {
        var ast = MclParser.Parse("""
            mission TwoStep = {
                A
                -> B
            }
            """);
        var stub = new StubExpertRunner((name, _) => new StepEnvelope($"{name} done"));
        var events = new List<string>();
        var gate = new TaskCompletionSource();
        var reachedGate = new TaskCompletionSource();

        var options = new PipelineRunOptions("TwoStep", OnTrace: async (evt, _) =>
        {
            events.Add(evt switch
            {
                PipelineStepStarted s   => $"Started:{s.ExpertName}",
                PipelineStepCompleted c => $"Completed:{c.ExpertName}",
                _                        => "Other",
            });

            // Block only A's started fact — proves the runner awaits this sink before invoking
            // A's expert, not merely fires-and-forgets it.
            if (evt is PipelineStepStarted { ExpertName: "A" })
            {
                reachedGate.SetResult();
                await gate.Task;
            }
        });

        var runTask = new PipelineRunner(stub).RunAsync(ast, Experts("A", "B"), options);

        // Deterministic: once this completes, the started sink for A is provably parked on the
        // gate, so the runner has not — and cannot yet have — invoked A's expert.
        await reachedGate.Task;
        Assert.Empty(stub.Calls);
        Assert.Equal(["Started:A"], events);

        gate.SetResult();
        await runTask;

        // Completed for A is observed strictly before the next step's started fact.
        Assert.Equal(["Started:A", "Completed:A", "Started:B", "Completed:B"], events);
        Assert.Equal(["A", "B"], stub.Calls.Select(c => c.ExpertName));
    }
}
