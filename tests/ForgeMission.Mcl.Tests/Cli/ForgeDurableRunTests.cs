using System.IO.Pipelines;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ForgeMission.Conversations.Contracts;
using ForgeMission.Tests.Cli.Harness;

namespace ForgeMission.Tests.Cli;

// The CLI runs one local turn and follows its recorded history. The console collection also
// isolates the in-process PATH used to select the test subscription CLI.
[Collection(ConsoleCollection.Name)]
public sealed class ForgeDurableRunTests : IDisposable
{
    private const string Source = "mission Review(task) = {\n  Researcher\n}\n";
    private const string ExpertAssignment = "Inspect the selected source for {{task}}.";
    private const string ModelExpert = "---\nname: Researcher\nkind: llm\nrole: judge\ninput: task\noutput: answer\n---\n" + ExpertAssignment;
    private const string ModelReply = """{"status":"pass","text":"done"}""";
    private const string RuleExpert = "---\nname: Researcher\nkind: rule\ncheck: word_count >= 1\ninput: task\noutput: answer\n---\nCheck.\n";
    private static readonly Assembly Forge = Assembly.LoadFrom(ForgeCliHarness.ForgeDllPath);
    private static readonly MethodInfo RunTurn = Forge.GetType("ForgeMission.Cli.Commands.ForgeDurableRun", throwOnError: true)!
        .GetMethod("RunTurnAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo RunProject = Forge.GetType("ForgeMission.Cli.Commands.HostedMissionCommands", throwOnError: true)!
        .GetMethod("RunProject", BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly string _home = Path.Combine(Path.GetTempPath(), "forge-durable-run-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _projectId = Guid.NewGuid();
    private readonly string? _originalPath = Environment.GetEnvironmentVariable("PATH");
    private string? _cliBin;

    public ForgeDurableRunTests() => Directory.CreateDirectory(_home);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _originalPath);
        Directory.Delete(_home, recursive: true);
        if (_cliBin is not null)
            Directory.Delete(_cliBin, recursive: true);
    }

    [SkippableFact]
    public async Task Local_run_pins_the_subscription_and_records_an_expert_turn()
    {
        Skip.If(OperatingSystem.IsWindows(), "The fake subscription CLI is a POSIX executable.");
        var projectFile = await WriteProjectAsync("Review@1", ["source", "."], reply: ModelReply);
        var declaration = await File.ReadAllBytesAsync(projectFile);
        using var host = new RunHost(_projectId);
        using var console = new ConsoleCapture();

        Assert.Equal(0, await InvokeRunTurnAsync(host, projectFile));

        Assert.Equal("done\n", console.Out);
        Assert.Equal(declaration, await File.ReadAllBytesAsync(projectFile));
        var history = Assert.IsType<LocalRunHistoryDefinition>(host.History);
        Assert.Equal(MissionHandsProfile.NoHands, history.Profile);
        Assert.Equal(Source, history.MissionSource);
        Assert.Equal("Review", history.RootMissionName);
        Assert.Equal(["task"], history.RequiredInputs);
        Assert.Equal(new LocalRunExpert("Researcher", "llm", "task", "answer", true), Assert.Single(history.Experts));
        Assert.Equal(new MissionProviderSelection("default", new MissionModelSelection("codex-cli", TestSubscriptionCli.Model)),
            Assert.Single(history.ProviderSelections));
        Assert.Equal("/api/CreateMissionConversation", host.Requests[0]);
        Assert.DoesNotContain(host.Requests, route => route.Contains("Hands", StringComparison.Ordinal));
        Assert.DoesNotContain("/api/SubmitMissionTurn", host.Requests);
        Assert.Equal([typeof(LocalRunStepStarted), typeof(LocalRunModelRequested), typeof(LocalRunModelSucceeded),
            typeof(LocalRunStepSucceeded), typeof(LocalRunSucceeded)], host.Facts.Select(fact => fact.GetType()));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Agent_read_statuses_appear_only_on_verbose_stderr(bool verbose)
    {
        Skip.If(OperatingSystem.IsWindows(), "The fake subscription CLI is a POSIX executable.");
        const string reads = """
            {"reads":[{"file_path":"notes.txt","offset":0,"limit":1},{"file_path":"../private.txt","offset":0,"limit":1}],"answer":""}
            """;
        var projectFile = await WriteProjectAsync("Review@1", ["source"],
            reply: """{"reads":[],"answer":"done"}""", readRequest: reads);
        await File.WriteAllTextAsync(Path.Combine(_home, "source", "notes.txt"), "private content");
        await File.WriteAllTextAsync(Path.Combine(_home, "private.txt"), "outside content");
        using var host = new RunHost(_projectId);
        using var console = new ConsoleCapture();

        var exit = await InvokeRunTurnAsync(host, projectFile, verbose);

        Assert.Equal((0, "done\n"), (exit, console.Out));
        Assert.Equal(MissionHandsProfile.ProjectWorkspace, host.History!.Profile);
        var reports = console.Error.Split('\n').Where(line => line.Contains("Hands Read", StringComparison.Ordinal));
        Assert.Equal(verbose ? ["Hands Read OK", "Hands Read DENIED"] : Array.Empty<string>(), reports);
        Assert.DoesNotContain("notes.txt", console.Error);
        Assert.DoesNotContain("private.txt", console.Error);
        Assert.DoesNotContain("private content", console.Error);
        Assert.DoesNotContain("outside content", console.Error);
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
        await File.WriteAllTextAsync(Path.Combine(directory, "experts", "Researcher", "expert.md"), RuleExpert);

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

        Assert.Equal((0, "write a file\n"), (exit, console.Out));
        Assert.Equal($"conversation: {host.ConversationId}\n", console.Error);
    }

    [Fact]
    public async Task A_turn_without_a_reply_prints_only_the_conversation_and_exits_1()
    {
        using var host = new RunHost(_projectId, turnEvents: []);
        using var console = new ConsoleCapture();

        var exit = await RunTurnAsync(host);

        Assert.Equal((1, "", $"conversation: {host.ConversationId}\n"), (exit, console.Out, console.Error));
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
        Assert.Equal($"error: error reason\nerror: text only\nconversation: {host.ConversationId}\n", console.Error);
    }

    // --verbose renders the turn with RunTranscript on stderr; stdout stays the answer.
    [SkippableFact]
    public async Task Verbose_prints_the_raw_model_reply_and_deduplicates_the_expert_and_final_answer()
    {
        Skip.If(OperatingSystem.IsWindows(), "The fake subscription CLI is a POSIX executable.");
        using var host = new RunHost(_projectId);
        using var console = new ConsoleCapture();
        var project = await WriteProjectAsync("Review@1", reply: ModelReply);

        var exit = await InvokeRunTurnAsync(host, project, verbose: true);

        Assert.Equal((0, "done\n"), (exit, console.Out));
        Assert.Equal("done", Assert.IsType<LocalRunStepSucceeded>(host.Facts[^2]).Text);
        Assert.Equal("done", Assert.IsType<LocalRunSucceeded>(host.Facts[^1]).Text);
        var error = console.Error;
        var lines = error.Split('\n');
        Assert.Single(lines, line => line == "done");
        var started = Array.FindIndex(lines, line => line.StartsWith("[Review:Researcher · ", StringComparison.Ordinal));
        var request = Array.FindIndex(lines, line => line.StartsWith("model request [step 1]: [", StringComparison.Ordinal));
        var result = Array.IndexOf(lines, $"model result [step 1]: {ModelReply}");
        var answer = Array.IndexOf(lines, "done");
        Assert.True(started >= 0 && started < request && request < result && result < answer, error);
        Assert.DoesNotContain(ModelReply, console.Out);
        Assert.Contains($"conversation: {host.ConversationId}\n", error);
    }

    private async Task<int> RunTurnAsync(RunHost host, bool verbose = false, string[]? inputs = null) =>
        await InvokeRunTurnAsync(host, await WriteProjectAsync("Review@1"), verbose, inputs);

    private async Task<int> InvokeRunTurnAsync(RunHost host, string projectFile, bool verbose = false, string[]? inputs = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return await (Task<int>)RunTurn.Invoke(null,
            [host, projectFile, Path.Combine(_home, "mission.mcl"), "write a file", inputs ?? [], "ghcr.io/katasec", verbose, timeout.Token])!;
    }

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
        try
        {
            var project = await WriteProjectAsync("Review@1",
                source: Source.Replace("Review(task)", "Review(task, style, notes, image)", StringComparison.Ordinal));
            exit = await InvokeRunTurnAsync(host, project, inputs: ["style=terse", "notes=@notes.txt", "image=@image.bin"]);
        }
        finally { Directory.SetCurrentDirectory(previous); }

        Assert.Equal(0, exit);
        var routes = host.Requests;
        Assert.True(routes.IndexOf("/api/UploadMissionInput") is >= 0 and var upload &&
            upload < routes.IndexOf("/api/StartLocalMissionTurn"), string.Join(", ", routes));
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
        await File.AppendAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.toml"),
            "\n[package]\nassets = [\"forge.skills.json\"]\n");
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
        await File.AppendAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.toml"),
            "\n[package]\nassets = [\"forge.skills.json\"]\n");
        await File.WriteAllTextAsync(Path.Combine(harness.WorkingDirectory, "forge.skills.json"),
            $$"""[{"name":"{{skill}}","input":"skill_text"}]""");

        var result = await harness.RunAsync([.. args, "--input", "skill_text=override"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"required skill '{skill}' owns input 'skill_text'", result.StandardError);
        Assert.Empty(harness.Proxy.Attempts);
    }

    private async Task<string> WriteProjectAsync(string mission, string[]? folders = null, string source = Source,
        string? reply = null, string? readRequest = null)
    {
        folders ??= ["."];
        foreach (var folder in folders)
            Directory.CreateDirectory(Path.Combine(_home, folder));
        Directory.CreateDirectory(Path.Combine(_home, "experts", "Researcher"));
        await File.WriteAllTextAsync(Path.Combine(_home, "mission.mcl"), source);
        var model = readRequest is null ? ModelExpert : ModelExpert.Replace("role: judge", "role: agent");
        await File.WriteAllTextAsync(Path.Combine(_home, "experts", "Researcher", "expert.md"), reply is null ? RuleExpert : model);
        await File.WriteAllTextAsync(Path.Combine(_home, "forge.toml"),
            "[experts]\nResearcher = \"https://invalid.example/Researcher\"\n\n" + (reply is null ? "" : TestSubscriptionCli.Profile));
        if (reply is not null)
        {
            _cliBin ??= Directory.CreateTempSubdirectory("forge-test-cli-").FullName;
            TestSubscriptionCli.Install(_cliBin, reply, readRequest);
            Environment.SetEnvironmentVariable("PATH", _cliBin + Path.PathSeparator + _originalPath);
        }
        var projectFile = Path.Combine(_home, "forge.project.json");
        await File.WriteAllTextAsync(projectFile,
            "{\"projectId\":\"" + _projectId + "\",\"missions\":[\"" + mission + "\"],\"folders\":" + JsonSerializer.Serialize(folders) + "}");
        return projectFile;
    }

    /// <summary>Projects committed local facts into the SSE stream the CLI follows.</summary>
    private sealed class RunHost(Guid projectId,
        IReadOnlyList<(ConversationEventKind Kind, string? Text, string? Reason)>? turnEvents = null)
        : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Pipe _stream = new();
        private readonly Lock _gate = new();
        private readonly List<string> _requests = [];
        private Guid _attemptId;
        private long _sequence;
        private ConversationRunStatus _status = ConversationRunStatus.Queued;

        public LocalRunHistoryDefinition? History { get; private set; }
        public SubmitMissionTurnRequest? Submitted { get; private set; }
        public Guid? UploadedCommandId { get; private set; }
        public Guid ConversationId { get; private set; }
        public List<LocalRunFact> Facts { get; } = [];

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
                "/api/GetConversation" => Snapshot(),
                "/api/StartLocalMissionTurn" => await StartAsync(body),
                "/api/AppendLocalRunFact" => await AppendAsync(body),
                "/api/StreamConversationEvents" => Stream(),
                _ => throw new InvalidOperationException($"Unexpected conversation route: {route}"),
            };
        }

        private HttpResponseMessage Create(string body)
        {
            var created = JsonSerializer.Deserialize(body, ConversationContractsJsonContext.StrictLocalRun.CreateMissionConversationRequest)!;
            ConversationId = ConversationDeterministicIds.MissionConversation(created.CommandId);
            History = created.History;
            return Json(new CreateMissionConversationResponse(ConversationId, 0), HttpStatusCode.Created);
        }

        private HttpResponseMessage Upload(HttpRequestMessage request, byte[] bytes)
        {
            var commandId = Guid.Parse(request.Headers.GetValues("X-Forge-Command-Id").Single());
            UploadedCommandId = commandId;
            var name = request.Headers.GetValues("X-Forge-Input-Name").Single();
            return Json(new MissionContentReference(ConversationDeterministicIds.Body(commandId, "mission-content/input/" + name),
                bytes.Length, ConversationBodies.Sha256Hex(bytes), "application/octet-stream", MissionContentKind.Input), HttpStatusCode.Accepted);
        }

        private async Task<HttpResponseMessage> StartAsync(string body)
        {
            var submitted = Read<SubmitMissionTurnRequest>(body);
            Submitted = submitted;
            _attemptId = ConversationDeterministicIds.MissionTurnAttempt(submitted.CommandId);
            _status = ConversationRunStatus.Running;
            await EmitAsync(ConversationEventKind.UserMessage, submitted.Text ?? submitted.Inputs?.Strings.GetValueOrDefault("task"));
            await EmitAsync(ConversationEventKind.RunStatus, status: _status);
            return Json(new StartLocalMissionTurnResponse(ConversationId, ConversationDeterministicIds.MissionTurn(submitted.CommandId),
                _attemptId, _sequence, _status, DateTimeOffset.UtcNow.AddMinutes(5)), HttpStatusCode.Accepted);
        }

        private async Task<HttpResponseMessage> AppendAsync(string body)
        {
            var request = Read<AppendLocalRunFactRequest>(body);
            Assert.Equal((ConversationId, _attemptId, Facts.Count + 1), (request.ConversationId, request.RunId, request.Ordinal));
            Facts.Add(request.Fact);
            await (request.Fact switch
            {
                LocalRunStepStarted step => EmitAsync(ConversationEventKind.ParticipantStarted,
                    $"{step.MissionPath[^1]}:{step.ExpertName}", attempt: step.Attempt, stepOrdinal: request.Ordinal),
                LocalRunModelRequested model => EmitAsync(ConversationEventKind.ModelRequested,
                    JsonSerializer.Serialize(model.Messages, ConversationContractsJsonContext.Default.LocalRunModelMessageArray), stepOrdinal: model.StepOrdinal),
                LocalRunModelSucceeded model => EmitAsync(ConversationEventKind.ModelResult, model.Text, stepOrdinal: model.StepOrdinal),
                LocalRunModelFailed model => EmitAsync(ConversationEventKind.ModelResult, reason: model.Text, stepOrdinal: model.StepOrdinal),
                LocalRunStepSucceeded step => EmitAsync(ConversationEventKind.ParticipantMessage, step.Text, attempt: 1, stepOrdinal: step.StepOrdinal),
                LocalRunStepFailed step => EmitAsync(ConversationEventKind.Error, reason: step.Text, attempt: 1, stepOrdinal: step.StepOrdinal),
                LocalRunSucceeded run => FinishAsync(ConversationRunStatus.Completed, run.Text),
                LocalRunFailed run => FinishAsync(ConversationRunStatus.Failed, run.Text),
                _ => throw new InvalidOperationException("Unexpected local fact."),
            });
            return Json(new LocalRunFactReceipt(_attemptId, request.Ordinal, _sequence, _status));
        }

        private async Task FinishAsync(ConversationRunStatus status, string text)
        {
            if (turnEvents is not null)
                foreach (var (kind, value, reason) in turnEvents)
                    await EmitAsync(kind, value, reason);
            else if (status == ConversationRunStatus.Failed)
                await EmitAsync(ConversationEventKind.Error, reason: text);
            else if (!string.IsNullOrWhiteSpace(text))
                await EmitAsync(ConversationEventKind.ParticipantMessage, text);
            _status = status;
            await EmitAsync(ConversationEventKind.RunStatus, status: status);
            await _stream.Writer.CompleteAsync();
        }

        private async Task EmitAsync(ConversationEventKind kind, string? text = null, string? reason = null,
            int? attempt = null, int? stepOrdinal = null, ConversationRunStatus? status = null)
        {
            var item = new ConversationEvent(Guid.NewGuid(), 1, ConversationId, _attemptId, ++_sequence, kind,
                ConversationParticipant.Forge, attempt, text, reason, null, status, DateTimeOffset.UtcNow, StepOrdinal: stepOrdinal);
            var json = JsonSerializer.Serialize(item, ConversationContractsJsonContext.Default.ConversationEvent);
            await _stream.Writer.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"));
        }

        private HttpResponseMessage Stream() => new(HttpStatusCode.OK)
        {
            Content = new StreamContent(_stream.Reader.AsStream()),
        };

        private HttpResponseMessage Snapshot() => Json(new GetConversationResponse(new ConversationSnapshot(
            ConversationId, null, _sequence, _status, DateTimeOffset.UtcNow,
            ConversationPurpose.MissionConversation, projectId, PinnedLaunch: null, History: History)));

        private static T Read<T>(string body) =>
            (T)JsonSerializer.Deserialize(body, typeof(T), ConversationContractsJsonContext.Default)!;

        private static HttpResponseMessage Json<T>(T value, HttpStatusCode status = HttpStatusCode.OK) => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, typeof(T), ConversationContractsJsonContext.Default),
                Encoding.UTF8, "application/json"),
        };
    }
}
