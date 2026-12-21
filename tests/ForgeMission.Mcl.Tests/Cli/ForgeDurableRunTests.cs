using System.IO.Pipelines;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ForgeMission.Conversations.Contracts;
using ForgeMission.Core.Adapters;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Runtime;
using ForgeMission.Parser;
using ForgeMission.Tests.Adapters;
using ForgeMission.Tests.Cli.Harness;
using Microsoft.Extensions.AI;

namespace ForgeMission.Tests.Cli;

// forge run --project (Phase 76, Hands by default): the durable run opens the project, attaches
// Hands rooted at the project folder before it submits the turn, and feeds the followed events
// to the attachment. The CLI is loaded through reflection like the other CLI tests. The output
// pins capture the console, so the class runs in the console collection.
[Collection(ConsoleCollection.Name)]
public sealed class ForgeDurableRunTests : IDisposable
{
    private const string Source = "mission Review(task) = {\n  Researcher\n}\n";
    private const string ExpertAssignment = "Inspect the selected source for {{task}}.";
    private const string Expert = "---\nname: Researcher\nkind: llm\nrole: agent\ninput: task\noutput: answer\n---\n" + ExpertAssignment;
    private static readonly Assembly Forge = Assembly.LoadFrom(ForgeCliHarness.ForgeDllPath);
    private static readonly MethodInfo RunTurn = Forge.GetType("ForgeMission.Cli.Commands.ForgeDurableRun", throwOnError: true)!
        .GetMethod("RunTurnAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo RunProject = Forge.GetType("ForgeMission.Cli.Commands.HostedMissionCommands", throwOnError: true)!
        .GetMethod("RunProject", BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly string _home = Path.Combine(Path.GetTempPath(), "forge-durable-run-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _projectId = Guid.NewGuid();

    public ForgeDurableRunTests() => Directory.CreateDirectory(_home);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Hands_attaches_before_the_turn_is_submitted_and_receives_the_followed_events()
    {
        var projectFile = await WriteProjectAsync("Review@1");
        using var host = new RunHost(_projectId);

        var exit = await InvokeRunTurnAsync(host, projectFile);

        Assert.Equal(0, exit);
        var routes = host.Requests;
        Assert.True(routes.IndexOf("/api/AttachMissionHands") is >= 0 and var attach &&
            attach < routes.IndexOf("/api/SubmitMissionTurn"), string.Join(", ", routes));
        Assert.Contains("/api/ClaimMissionHandsWork", routes);
        Assert.Equal(MissionHandsProfile.ProjectWorkspaceAndTerminal, host.Launch!.Profile);
        Assert.Null(host.Launch.Package!.Selection);
    }

    [Theory]
    [InlineData("irrelevant", "The Hands request was judged irrelevant to the user prompt.")]
    [InlineData("uncertain", "The Hands reviewer did not establish relevance to the user prompt.")]
    [InlineData(null, "The Hands reviewer could not complete the review.")]
    public async Task The_hosted_reviewer_is_tool_free_and_reports_the_safe_denial_reason(string? reviewAnswer, string expectedReason)
    {
        const string unrelatedInput = "private input for the primary mission";
        var projectFile = await WriteProjectAsync("Review@1", ["source", "."]);
        await File.WriteAllTextAsync(Path.Combine(_home, "mission.mcl"), Source.Replace("Review(task)", "Review(task, style)", StringComparison.Ordinal));
        await File.AppendAllTextAsync(Path.Combine(_home, "forge.toml"), """
            [providers.default]
            provider = "anthropic"
            model = "claude-opus-5-5"
            """);
        var declaration = await File.ReadAllBytesAsync(projectFile);
        using var host = new RunHost(_projectId, reviewHands: true, reviewAnswer: reviewAnswer);
        using var console = new ConsoleCapture();

        var exit = await InvokeRunTurnAsync(host, projectFile, verbose: true, inputs: [$"style={unrelatedInput}"]);

        Assert.Equal((0, "done\n"), (exit, console.Out));
        Assert.Collection(host.Created,
            primary =>
            {
                Assert.Equal((_projectId, MissionHandsProfile.ProjectWorkspaceAndTerminal), (primary.ProjectId, primary.Launch.Profile));
                Assert.Equal(new MissionModelSelection("anthropic", "claude-opus-5-5"), primary.Launch.Package!.Selection);
            },
            review =>
            {
                Assert.Equal((_projectId, MissionHandsProfile.NoHands), (review.ProjectId, review.Launch.Profile));
                Assert.Equal(new MissionModelSelection("openai", "gpt-6-luna"), review.Launch.Package!.Selection);
            });
        Assert.Equal(declaration, await File.ReadAllBytesAsync(projectFile));
        var reviewed = Assert.IsType<SubmitMissionTurnRequest>(host.ReviewSubmitted);
        using var reviewInput = JsonDocument.Parse(reviewed.Text!);
        var payload = reviewInput.RootElement;
        Assert.Equal(5, payload.EnumerateObject().Count());
        Assert.Equal("write a file", payload.GetProperty("originalPrompt").GetString());
        Assert.Equal("Read", payload.GetProperty("toolName").GetString());
        Assert.Equal("""{"file_path":"secret.md"}""", payload.GetProperty("arguments").GetRawText());
        Assert.Equal(ExpertAssignment, payload.GetProperty("expertAssignment").GetString());
        Assert.Equal(["source", "."], payload.GetProperty("workspaceFolders").EnumerateArray().Select(folder => folder.GetString()));
        Assert.DoesNotContain(unrelatedInput, reviewed.Text);
        Assert.DoesNotContain(_home, reviewed.Text);
        var result = Assert.IsType<SubmitMissionToolResultRequest>(host.HandsResult);
        Assert.Single(host.Requests, route => route == "/api/SubmitMissionHandsResult");
        Assert.Equal(MissionToolOutcome.DeniedByPolicy, result.Outcome);
        Assert.Equal(expectedReason, result.Reason);
        Assert.Contains($"Read observed.md → denied by policy ({expectedReason})", console.Error);
        Assert.DoesNotContain(ExpertAssignment, console.Error);
        Assert.DoesNotContain("Private reviewer failure details", console.Error);
    }

    [Theory]
    [InlineData("""{"text":"relevant","status":"pass","reason":"In scope."}""", MissionStatus.Pass)]
    [InlineData("relevant", MissionStatus.Fail)]
    public async Task Hosted_review_requires_a_structured_verdict_even_when_streaming_is_enabled(string reply, MissionStatus expected)
    {
        var projectFile = await WriteProjectAsync("Review@1", ["source", "."]);
        using var host = new RunHost(_projectId, reviewHands: true);
        using var console = new ConsoleCapture();
        Assert.Equal(0, await InvokeRunTurnAsync(host, projectFile));
        var package = Assert.Single(host.Created, c => c.Launch.Profile == MissionHandsProfile.NoHands).Launch.Package!;
        var reviewer = Assert.Single(package.ResolvedExperts);
        var expert = ExpertLoader.ParseContent(reviewer.LockPath, reviewer.ExpertMarkdown);
        var inputs = new Dictionary<string, string> { [package.RootInputName] = host.ReviewSubmitted!.Text! };
        var options = new PipelineRunOptions(package.RootMissionName, inputs) { StreamLlmDeltas = true, ChatHistory = new([]) };
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, reply));
        using var client = new DirectExpertRunnerTests.StubChatClient("pass", response: response);

        var result = await new PipelineRunner(new DirectExpertRunner(client)).RunAsync(
            MclParser.Parse(package.MissionSource), new() { [expert.Name] = expert }, options);

        Assert.Equal(host.ReviewSubmitted.Text, Assert.Single(client.Requests)[^1].Text);
        Assert.Equal("step_envelope", Assert.IsType<ChatResponseFormatJson>(client.ResponseFormat).SchemaName);
        Assert.Equal(expected, result.Status);
        if (expected == MissionStatus.Pass) Assert.Equal("relevant", result.Text);
        else Assert.Contains("not a valid verdict", result.FailReason);
    }

    [Fact]
    public async Task Any_mission_runs_and_an_old_missions_key_is_ignored()
    {
        var projectFile = await WriteProjectAsync("Other@1");
        using var host = new RunHost(_projectId);

        var exit = await InvokeRunTurnAsync(host, projectFile);

        Assert.Equal(0, exit);
        Assert.Contains("/api/CreateMissionConversation", host.Requests);
    }

    [Fact]
    public void An_explicit_project_option_is_used_as_given()
    {
        Assert.Equal("elsewhere.json", RunProject.Invoke(null, ["elsewhere.json", _home]));
    }

    [Fact]
    public void Without_the_option_the_project_file_in_the_directory_is_used()
    {
        Assert.Equal(Path.Combine(_home, "forge.project.json"), RunProject.Invoke(null, [null, _home]));
    }

    // Every run needs a project file. Deliberate (Phase 76 decision 2b): forge-client's shared open
    // reports it with its one message, after sign-in and package preparation, before any network call.
    [Fact]
    public async Task A_run_without_a_project_file_stops_with_a_clear_message()
    {
        await using var harness = ForgeCliHarness.Start();
        harness.SignIn("https://example.invalid");
        var directory = harness.WorkingDirectory;
        Directory.CreateDirectory(Path.Combine(directory, "experts", "Researcher"));
        await File.WriteAllTextAsync(Path.Combine(directory, "m.mcl"), Source);
        await File.WriteAllTextAsync(Path.Combine(directory, "experts", "Researcher", "expert.md"), Expert);

        var result = await harness.RunAsync("run", "./m.mcl", "hello");

        Assert.Equal((1, ""), (result.ExitCode, result.StandardOutput));
        Assert.Equal("run failed: No forge.project.json found in the current directory. Run `forge project create` to create one.",
            result.StandardError.Trim());
        Assert.Empty(harness.Proxy.Attempts);
    }

    // Output pins (Phase 76 M0): what forge run prints, kept while it moves to the shared client path.
    [Fact]
    public async Task A_reply_is_printed_on_stdout_and_the_conversation_on_stderr()
    {
        using var host = new RunHost(_projectId);
        using var console = new ConsoleCapture();

        var exit = await RunTurnAsync(host);

        Assert.Equal((0, "done\n"), (exit, console.Out));
        Assert.Equal($"conversation: {host.ConversationId}\n", WithoutHandsNotice(console.Error));
    }

    [Fact]
    public async Task A_turn_without_a_reply_prints_only_the_conversation_and_exits_1()
    {
        using var host = new RunHost(_projectId, turnEvents: []);
        using var console = new ConsoleCapture();

        var exit = await RunTurnAsync(host);

        Assert.Equal((1, "", $"conversation: {host.ConversationId}\n"), (exit, console.Out, WithoutHandsNotice(console.Error)));
    }

    [Fact]
    public async Task An_error_event_prints_its_reason_or_else_its_text_on_stderr()
    {
        using var host = new RunHost(_projectId, turnEvents:
        [
            (ConversationEventKind.Error, "error text", "error reason"),
            (ConversationEventKind.Error, "text only", null),
            (ConversationEventKind.ParticipantMessage, "done", null),
        ]);
        using var console = new ConsoleCapture();

        var exit = await RunTurnAsync(host);

        Assert.Equal(0, exit);
        Assert.Equal("done\n", console.Out);
        Assert.Equal($"error: error reason\nerror: text only\nconversation: {host.ConversationId}\n", WithoutHandsNotice(console.Error));
    }

    // --verbose renders the turn with RunTranscript on stderr; stdout stays the answer.
    [Fact]
    public async Task Verbose_prints_the_expert_steps_and_errors_once_on_stderr_and_the_same_stdout()
    {
        using var host = new RunHost(_projectId, turnEvents:
        [
            (ConversationEventKind.ParticipantStarted, "Researcher", null),
            (ConversationEventKind.Error, "text only", null),
            (ConversationEventKind.ParticipantMessage, "done", null),
        ]);
        using var console = new ConsoleCapture();

        var exit = await RunTurnAsync(host, verbose: true);

        Assert.Equal((0, "done\n"), (exit, console.Out));
        // The attachment's own notice lands on stderr at a time of its own, so the pin checks
        // order and count rather than the exact text.
        var error = console.Error;
        var lines = error.Split('\n');
        Assert.Single(lines, line => line == "error: text only");
        Assert.Single(lines, line => line == "done");
        Assert.True(error.IndexOf("[Researcher · ", StringComparison.Ordinal) is var step and >= 0
            && step < error.IndexOf("error: text only", StringComparison.Ordinal)
            && error.IndexOf("error: text only", StringComparison.Ordinal) < error.IndexOf("done\n", StringComparison.Ordinal), error);
        Assert.Contains($"conversation: {host.ConversationId}\n", error);
    }

    /// <summary>The controlled Host's claim finds no work, and the attachment reports that on
    /// stderr at a time of its own; the pins compare the rest.</summary>
    private static string WithoutHandsNotice(string error) =>
        string.Join("", error.Split('\n').Where(line => !line.StartsWith("error: file operation", StringComparison.Ordinal))
            .Select(line => line.Length == 0 ? "" : line + "\n"));

    private async Task<int> RunTurnAsync(RunHost host, bool verbose = false, string[]? inputs = null) =>
        await InvokeRunTurnAsync(host, await WriteProjectAsync("Review@1"), verbose, inputs);

    private Task<int> InvokeRunTurnAsync(RunHost host, string projectFile, bool verbose = false, string[]? inputs = null) =>
        (Task<int>)RunTurn.Invoke(null,
            [host, projectFile, Path.Combine(_home, "mission.mcl"), "write a file", inputs ?? [], "ghcr.io/katasec", verbose, CancellationToken.None])!;

    // forge run --input (Phase 76 decision 7): name=value is text; name=@file is the file. A text
    // file's contents become the input's text; a binary file is uploaded for an exec step. The prompt
    // goes under the root mission's input (`task` here) and the turn carries no text.
    [Fact]
    public async Task Named_inputs_send_a_text_files_contents_and_upload_a_binary_file()
    {
        await File.WriteAllTextAsync(Path.Combine(_home, "notes.txt"), "hello from notes\n");
        await File.WriteAllBytesAsync(Path.Combine(_home, "image.bin"), [0, 255, 1]);
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_home);
        using var host = new RunHost(_projectId);
        int exit;
        try { exit = await RunTurnAsync(host, inputs: ["style=terse", "notes=@notes.txt", "image=@image.bin"]); }
        finally { Directory.SetCurrentDirectory(previous); }

        Assert.Equal(0, exit);
        var routes = host.Requests;
        Assert.True(routes.IndexOf("/api/UploadMissionInput") is >= 0 and var upload &&
            upload < routes.IndexOf("/api/SubmitMissionTurn"), string.Join(", ", routes));
        Assert.Single(routes, route => route == "/api/UploadMissionInput");
        var submitted = host.Submitted!;
        Assert.Null(submitted.Text);
        Assert.Null(submitted.Workspace);
        Assert.Equal(new Dictionary<string, string> { ["task"] = "write a file", ["style"] = "terse", ["notes"] = "hello from notes\n" },
            submitted.Inputs!.Strings);
        var file = Assert.Single(submitted.Inputs.Artifacts);
        Assert.Equal(("image", 3L, submitted.CommandId), (file.Key, file.Value.ByteLength, host.UploadedCommandId));
    }

    // Every bad value is refused before any network call.
    [Theory]
    [InlineData("style")]
    [InlineData("=terse")]
    [InlineData("9style=terse")]
    [InlineData("style=terse", "style=long")]
    [InlineData("code=@experts")]
    [InlineData("code=@missing.txt")]
    [InlineData("task=other")]
    public async Task A_bad_input_is_refused_before_the_turn_is_submitted(params string[] inputs)
    {
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_home);
        using var host = new RunHost(_projectId);
        try { await Assert.ThrowsAsync<ArgumentException>(() => RunTurnAsync(host, inputs: inputs)); }
        finally { Directory.SetCurrentDirectory(previous); }

        Assert.Empty(host.Requests);
    }

    [Fact]
    public async Task Missing_skill_is_named_before_hosted_admission()
    {
        await using var harness = ForgeCliHarness.Start();
        var stub = await harness.StartStubAsync(_ => new StubResponse(500, "controlled stop"));
        harness.SignIn("https://example.invalid");
        harness.WriteConfig($$"""{"api": {"endpoint":"{{stub.Address}}" } }""");
        var args = harness.WriteLocalRun();
        var skill = "test-skill-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.toml"),
            "[package]\nassets = [\"forge.skills.json\"]\n");
        await File.WriteAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.skills.json"),
            $$"""[{"name":"{{skill}}","input":"skill_text"}]""");

        var result = await harness.RunAsync(args);

        Assert.Equal((1, ""), (result.ExitCode, result.StandardOutput));
        Assert.Contains($"Required skill '{skill}' is not installed.", result.StandardError);
        Assert.Empty(stub.Requests);
        Assert.Empty(harness.Proxy.Attempts);
    }

    [Fact]
    public async Task A_caller_cannot_override_a_required_skill_input()
    {
        await using var harness = ForgeCliHarness.Start();
        harness.SignIn("https://example.invalid");
        var args = harness.WriteLocalRun();
        var skill = "test-skill-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.toml"),
            "[package]\nassets = [\"forge.skills.json\"]\n");
        await File.WriteAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.skills.json"),
            $$"""[{"name":"{{skill}}","input":"skill_text"}]""");

        var result = await harness.RunAsync([.. args, "--input", "skill_text=override"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"required skill '{skill}' owns input 'skill_text'", result.StandardError);
        Assert.Empty(harness.Proxy.Attempts);
    }

    private async Task<string> WriteProjectAsync(string mission, string[]? folders = null)
    {
        folders ??= ["."];
        foreach (var folder in folders)
            Directory.CreateDirectory(Path.Combine(_home, folder));
        Directory.CreateDirectory(Path.Combine(_home, "experts", "Researcher"));
        await File.WriteAllTextAsync(Path.Combine(_home, "mission.mcl"), Source);
        await File.WriteAllTextAsync(Path.Combine(_home, "experts", "Researcher", "expert.md"), Expert);
        await File.WriteAllTextAsync(Path.Combine(_home, "forge.toml"), "[experts]\nResearcher = \"https://invalid.example/Researcher\"\n");
        var projectFile = Path.Combine(_home, "forge.project.json");
        await File.WriteAllTextAsync(projectFile,
            "{\"projectId\":\"" + _projectId + "\",\"missions\":[\"" + mission + "\"],\"folders\":" + JsonSerializer.Serialize(folders) + "}");
        return projectFile;
    }

    // The primary run's stream holds its reply until the client handles the Hands request.
    // When enabled, the reviewer has its own conversation and a controlled answer.
    private sealed class RunHost(Guid projectId,
        IReadOnlyList<(ConversationEventKind Kind, string? Text, string? Reason)>? turnEvents = null,
        bool reviewHands = false, string? reviewAnswer = "irrelevant")
        : HttpMessageHandler, IHttpClientFactory
    {
        private readonly IReadOnlyList<(ConversationEventKind Kind, string? Text, string? Reason)> _turnEvents =
            turnEvents ?? [(ConversationEventKind.ParticipantMessage, "done", null)];
        private readonly TaskCompletionSource _handsHandled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly List<string> _requests = [];
        private readonly Dictionary<Guid, StartedRun> _runs = [];

        public DurableMissionLaunch? Launch { get; private set; }
        public SubmitMissionTurnRequest? Submitted { get; private set; }
        public SubmitMissionTurnRequest? ReviewSubmitted { get; private set; }
        public SubmitMissionToolResultRequest? HandsResult { get; private set; }
        public Guid? UploadedCommandId { get; private set; }

        public Guid ConversationId { get; private set; }

        public CreateMissionConversationRequest[] Created
        {
            get { lock (_gate) return [.. _runs.Values.Select(run => run.Create)]; }
        }

        public List<string> Requests
        {
            get { lock (_gate) return [.. _requests]; }
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
        {
            BaseAddress = new Uri("https://controlled-host.invalid/"),
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var route = request.RequestUri!.AbsolutePath;
            lock (_gate) _requests.Add(route);
            if (route == "/api/UploadMissionInput")
                return Upload(request, await request.Content!.ReadAsByteArrayAsync(ct));
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return route switch
            {
                "/api/CreateMissionConversation" => Create(body),
                "/api/GetConversation" => Snapshot(body),
                "/api/SubmitMissionTurn" => Submit(body),
                "/api/StreamConversationEvents" => Stream(body),
                "/api/ClaimMissionHandsWork" => Claim(body),
                "/api/GetMissionHandsWork" when reviewHands => Work(body),
                "/api/SubmitMissionHandsResult" when reviewHands => Result(body),
                // Every other Hands route: the attachment waits for work.
                _ => Raw("{\"status\":\"awaitingHands\"}"),
            };
        }

        private HttpResponseMessage Create(string body)
        {
            var created = Read<CreateMissionConversationRequest>(body);
            var id = ConversationDeterministicIds.MissionConversation(created.CommandId);
            lock (_gate)
            {
                if (_runs.Count == 0)
                {
                    ConversationId = id;
                    Launch = created.Launch;
                }
                _runs.Add(id, new StartedRun(id, created));
            }
            return Json(new CreateMissionConversationResponse(id, 1, created.Launch));
        }

        // ForgeAPI's reply to an upload: the reference bound to the command and input name.
        private HttpResponseMessage Upload(HttpRequestMessage request, byte[] bytes)
        {
            var commandId = Guid.Parse(request.Headers.GetValues("X-Forge-Command-Id").Single());
            UploadedCommandId = commandId;
            var name = request.Headers.GetValues("X-Forge-Input-Name").Single();
            return Json(new MissionContentReference(ConversationDeterministicIds.Body(commandId, "mission-content/input/" + name),
                bytes.Length, ConversationBodies.Sha256Hex(bytes), "application/octet-stream", MissionContentKind.Input));
        }

        private HttpResponseMessage Submit(string body)
        {
            var submitted = Read<SubmitMissionTurnRequest>(body);
            var run = RunFor(submitted.ConversationId);
            run.AttemptId = Guid.NewGuid();
            if (run.Id == ConversationId)
            {
                Submitted = submitted;
                if (reviewHands)
                {
                    using var arguments = JsonDocument.Parse("""{"file_path":"secret.md"}""");
                    run.Tool = new(Guid.NewGuid(), run.Id, run.AttemptId, "Review", "Researcher", "read", "Read",
                        arguments.RootElement.Clone());
                }
            }
            else
            {
                ReviewSubmitted = submitted;
                if (reviewAnswer is null)
                    return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("Private reviewer failure details") };
            }
            return Json(new SubmitMissionTurnResponse(run.Id, Guid.NewGuid(), run.AttemptId, 2, ConversationRunStatus.Running));
        }

        private HttpResponseMessage Claim(string body)
        {
            if (reviewHands)
            {
                var claim = Read<ClaimMissionHandsWorkRequest>(body);
                return Json(new ClaimMissionHandsWorkResponse(MissionHandsStatus.InFlight, null, RunFor(claim.ConversationId).Tool!.ToolRequestId));
            }
            _handsHandled.TrySetResult();
            return Json(new ClaimMissionHandsWorkResponse(MissionHandsStatus.AwaitingHands, "nothing to claim in this test", null));
        }

        private HttpResponseMessage Work(string body)
        {
            var query = Read<GetMissionHandsWorkRequest>(body);
            var run = RunFor(query.ConversationId);
            var attachment = new MissionHandsAttachment(run.Id, query.AttachmentId, query.ApplicationSessionId,
                run.Create.Launch, DateTimeOffset.UtcNow);
            return Json(new MissionHandsWorkItem(MissionHandsStatus.InFlight, attachment, run.Tool, 4));
        }

        private HttpResponseMessage Result(string body)
        {
            HandsResult = Read<SubmitMissionToolResultRequest>(body);
            _handsHandled.TrySetResult();
            return Json(new MissionHandsResult(MissionHandsStatus.Completed, 4));
        }

        private HttpResponseMessage Stream(string body)
        {
            var run = RunFor(Read<ReadConversationEventsRequest>(body).ConversationId);
            var pipe = new Pipe();
            _ = Task.Run(async () =>
            {
                var sequence = 3L;
                var primary = run.Id == ConversationId;
                if (primary)
                {
                    using var observedArguments = JsonDocument.Parse("""{"file_path":"observed.md"}""");
                    var observed = run.Tool is { } tool ? tool with { Arguments = observedArguments.RootElement } : null;
                    await WriteEventAsync(pipe.Writer, run, sequence++, ConversationEventKind.MissionHandsRequested, null, null, null, observed);
                    // The timeout lets the test fail on its assertions if the client does not handle the request.
                    await Task.WhenAny(_handsHandled.Task, Task.Delay(TimeSpan.FromSeconds(5)));
                    if (HandsResult is { } result)
                        await WriteEventAsync(pipe.Writer, run, sequence++, ConversationEventKind.MissionHandsResult, result.Content,
                            result.Reason, null, outcome: result.Outcome);
                }
                var events = primary ? _turnEvents : [(ConversationEventKind.ParticipantMessage, reviewAnswer, null)];
                foreach (var (kind, text, reason) in events)
                    await WriteEventAsync(pipe.Writer, run, sequence++, kind, text, reason, null);
                await WriteEventAsync(pipe.Writer, run, sequence, ConversationEventKind.RunStatus, null, null, ConversationRunStatus.Completed);
                await pipe.Writer.CompleteAsync();
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) };
        }

        private static async Task WriteEventAsync(PipeWriter writer, StartedRun run, long sequence, ConversationEventKind kind,
            string? text, string? reason, ConversationRunStatus? status, MissionToolRequest? tool = null, MissionToolOutcome? outcome = null)
        {
            var item = new ConversationEvent(tool?.ToolRequestId ?? Guid.NewGuid(), 1, run.Id, run.AttemptId, sequence, kind,
                ConversationParticipant.User, null, text, reason, null, status, DateTimeOffset.UtcNow,
                MissionHandsRequest: tool, MissionHandsOutcome: outcome);
            var json = JsonSerializer.Serialize(item, ConversationContractsJsonContext.Default.ConversationEvent);
            await writer.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"));
        }

        private HttpResponseMessage Snapshot(string body)
        {
            var run = RunFor(Read<GetConversationRequest>(body).ConversationId);
            var snapshot = new ConversationSnapshot(run.Id, null, 1, ConversationRunStatus.Completed,
                DateTimeOffset.UtcNow, ConversationPurpose.MissionConversation, projectId, run.Create.Launch);
            return Json(new GetConversationResponse(snapshot));
        }

        private StartedRun RunFor(Guid conversationId)
        {
            lock (_gate) return _runs[conversationId];
        }

        private sealed record StartedRun(Guid Id, CreateMissionConversationRequest Create)
        {
            public Guid AttemptId { get; set; }
            public MissionToolRequest? Tool { get; set; }
        }

        private static T Read<T>(string body) =>
            (T)JsonSerializer.Deserialize(body, typeof(T), ConversationContractsJsonContext.Default)!;

        private static HttpResponseMessage Json<T>(T value) =>
            Raw(JsonSerializer.Serialize(value, typeof(T), ConversationContractsJsonContext.Default));

        private static HttpResponseMessage Raw(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }
}
