using ForgeMission.Core.Adapters;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Runtime;
using ForgeMission.Parser;
using ForgeMission.Tests.Runtime;
using System.Diagnostics;
using System.Text.Json;

namespace ForgeMission.Tests.Adapters;

public class ExecExpertRunnerTests : IDisposable
{
    [Fact]
    public void Declined_input_classifier_preserves_other_IO_failures_and_cancellation()
    {
        var classify = typeof(ChildProcess).GetMethod("DeclinedInput", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(false, classify.Invoke(null, [new IOException("unrelated storage failure"), CancellationToken.None]));
        var closed = OperatingSystem.IsWindows() ? new IOException("closed", unchecked((int)0x8007006D))
            : new IOException("closed", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.Shutdown));
        Assert.Equal(true, classify.Invoke(null, [closed, CancellationToken.None]));
        Assert.Equal(false, classify.Invoke(null, [closed, new CancellationToken(true)]));
    }

    [SkippableFact]
    public async Task Caller_registration_is_live_in_the_same_workspace_and_process_local()
    {
        var relative = "inputs/later/content";
        var registry = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        var workspace = new PipelineExecutionWorkspace(_dir, registry);
        var script = Script("import json,sys,os\nd=json.load(sys.stdin)\nprint(json.dumps({'result':d['input']+'|'+os.environ.get('FORGE_INPUT_input','')}))\n");
        var ast = MclParser.Parse("mission Root(input) = { TestExec -> Pause -> TestExec }");
        var input = new Dictionary<string, string> { ["input"] = relative };
        var fake = new StubExpertRunner((_, context) =>
        {
            if (!context.Values.OfType<IReadOnlyList<Microsoft.Extensions.AI.ChatMessage>>().SelectMany(turn => turn)
                .SelectMany(message => message.Contents).OfType<Microsoft.Extensions.AI.FunctionResultContent>().Any())
                context["tool_calls"] = new List<Microsoft.Extensions.AI.FunctionCallContent> { new("call", "Read", new Dictionary<string, object?>()) };
            return new StepEnvelope("continued");
        });
        var tools = new List<Microsoft.Extensions.AI.AITool> { Microsoft.Extensions.AI.AIFunctionFactory.Create(() => "", "Read") };
        var options = new PipelineRunOptions("Root", input, RootTools: tools) { ExecutionWorkspace = workspace };
        var experts = new Dictionary<string, ExpertDefinition> { ["TestExec"] = ExecExpert(script),
            ["Pause"] = new("Pause", "text", "text", "", Role: "agent") };
        var runner = new PipelineRunner(fake);
        var pause = Assert.IsType<PipelineToolPause>((await runner.RunAsync(ast, experts, options)).Pause);
        Assert.Equal(relative + "|", fake.Calls[0].Context["result"]);
        using var checkpoint = JsonDocument.Parse(pause.Continuation.Payload);
        Assert.Equal(relative, checkpoint.RootElement.GetProperty("rootInputs").GetProperty("input").GetString());
        Assert.DoesNotContain(_dir, pause.Continuation.Payload);
        var absolute = Path.Combine(_dir, "inputs", "later", "content");
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        await File.WriteAllTextAsync(absolute, "verified");
        registry[relative] = "verified-digest";
        var after = await runner.ResumeAsync(ast, experts, new(pause.Continuation,
            new(pause.ToolCall.CallId, PipelineToolResultStatus.Succeeded)), options);
        using var output = JsonDocument.Parse(after.Text);
        Assert.Equal(absolute + "|" + absolute, output.RootElement.GetProperty("result").GetString());
        Assert.Equal(relative, input["input"]);
        Assert.Equal(relative, fake.Calls[^1].Context["input"]);
        Assert.Same(registry, workspace.ArtifactPaths);
    }
    [SkippableTheory]
    [InlineData(1)]
    [InlineData(262144)]
    [InlineData(4194292)]
    public async Task Child_may_decline_stdin_without_an_IO_failure(int length)
    {
        var script = Script("import os,json\nos.close(0)\nprint(json.dumps({'result':'declined'}))\n");
        var result = await new ExecExpertRunner().RunAsync(ExecExpert(script), new() { ["input"] = new string('x', length) });
        Assert.True(result.Status == "pass", result.Reason);
        Assert.Equal("declined", Assert.IsType<string>(result.StructuredValues!["result"]));
    }

    [SkippableFact]
    public async Task Workspace_bindings_are_process_local_expert_relative_and_alias_aware()
    {
        var python = RequirePython();
        var relative = "inputs/invoice/content.bin";
        var file = Path.Combine(_dir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "verified input");
        var script = Script("""
            import json,os,sys
            d=json.load(sys.stdin)
            assert open(d['source_file']).read() == 'verified input'
            assert os.environ['FORGE_SOURCE_FILE'] == d['source_file']
            assert os.environ['FORGE_INPUT_source_file'] == d['source_file']
            assert 'FORGE_INPUT_mode' not in os.environ
            assert os.path.realpath(os.getcwd()) == os.path.realpath(os.path.dirname(__file__))
            assert os.path.realpath(os.getcwd()) != os.path.realpath(d['work_dir'])
            open(os.path.join(d['output_dir'],'proof.txt'),'w').write(d['mode'])
            print(json.dumps({'result': 'bound'}))
            """);
        var expertDirectory = Path.Combine(_dir, "experts", "Execute");
        Directory.CreateDirectory(expertDirectory);
        File.Move(Path.Combine(_dir, script), Path.Combine(expertDirectory, script));
        var expert = new ExpertDefinition("Execute", "text", "text", "", Kind: "exec", Command: python.Command,
            Args: [.. python.PrefixArgs, script], InputKeys: [new("source_file", "string"), new("mode", "string"), new("work_dir", "string"), new("output_dir", "string")], OutputKeys: [new("result", "string")], ExpertDirectory: expertDirectory);
        var ast = MclParser.Parse("mission Root(invoice, mode) = { Child(invoice: invoice, mode: mode) }\nmission Child(invoice, mode) = { Execute(source_file: invoice) }");
        var workspace = new PipelineExecutionWorkspace(_dir, new Dictionary<string, string> { [relative] = "verified-digest" });
        var events = new List<PipelineTraceEvent>();
        var result = await new PipelineRunner(new StubExpertRunner((_, _) => new StepEnvelope("unused")))
            .RunAsync(ast, new() { ["Execute"] = expert }, new PipelineRunOptions("Root",
                new Dictionary<string, string> { ["invoice"] = relative, ["mode"] = "text" }, OnTrace: (fact, _) => { events.Add(fact); return Task.CompletedTask; })
            { ExecutionWorkspace = workspace });
        Assert.True(result.Status == MissionStatus.Pass, result.FailReason);
        var completed = Assert.Single(events.OfType<PipelineStepCompleted>());
        Assert.Equal("Root@1#0/Child@1#0", completed.StepKey);
        Assert.Equal("text", await File.ReadAllTextAsync(Path.Combine(workspace.GetStepOutputDirectory(completed.StepKey, 1), "proof.txt")));
    }

    [SkippableTheory]
    [InlineData("stdout", 4194305)]
    [InlineData("stderr", 65537)]
    public async Task Oversized_stream_fails_and_joins_without_waiting_for_timeout(string stream, int bytes)
    {
        var script = Script($"import sys,time\nsys.{stream}.write('x'*{bytes})\nsys.{stream}.flush()\ntime.sleep(30)\n");
        var started = Stopwatch.StartNew();
        var result = await new ExecExpertRunner().RunAsync(ExecExpert(script), []);
        Assert.Equal("fail", result.Status);
        Assert.Contains("exceeds", result.Reason);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(10));
    }

    [SkippableFact]
    public async Task Duplex_pressure_and_stdin_budget_are_bounded()
    {
        var script = Script("import sys,json\nsys.stderr.write('x'*60000)\nsys.stderr.flush()\nsys.stdout.write(' '*1000000)\nsys.stdout.flush()\nd=json.load(sys.stdin)\nprint(json.dumps({'result':str(len(d['input']))}))\n");
        var expert = ExecExpert(script);
        var result = await new ExecExpertRunner().RunAsync(expert, new() { ["input"] = new string('a', 1_000_000) });
        Assert.Equal("1000000", Assert.IsType<string>(result.StructuredValues!["result"]));
        Assert.Equal("pass", result.Status);
        var exact = await new ExecExpertRunner().RunAsync(expert, new() { ["input"] = new string('a', 4 * 1024 * 1024 - 12) });
        Assert.Equal((4 * 1024 * 1024 - 12).ToString(), Assert.IsType<string>(exact.StructuredValues!["result"]));
        Assert.Equal("pass", exact.Status);
        var rejected = await new ExecExpertRunner().RunAsync(expert, new() { ["input"] = new string('a', 4 * 1024 * 1024) });
        Assert.Equal("fail", rejected.Status);
        Assert.Contains("stdin", rejected.Reason);
    }

    [SkippableFact]
    public async Task Exact_stdout_and_stderr_byte_limits_are_accepted()
    {
        var script = Script("import sys,json\njson.load(sys.stdin)\nsys.stderr.write('x'*65536)\nsys.stderr.flush()\njson.dump({'result':'x'*(4194304-len('{\"result\": \"\"}'))},sys.stdout)\n");
        var result = await new ExecExpertRunner().RunAsync(ExecExpert(script), []);
        Assert.Equal("pass", result.Status);
        Assert.Equal(4194304 - "{\"result\": \"\"}".Length, Assert.IsType<string>(result.StructuredValues!["result"]).Length);
    }

    [SkippableFact]
    public async Task Caller_cancel_joins_child_before_return()
    {
        using var cancellation = new CancellationTokenSource();
        var (task, childPid, lifetime) = await StartScriptWithChild("30s", cancellation.Token);
        using (lifetime)
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(lifetime.Token));
            await AssertChildGone(childPid);
        }
    }

    [SkippableFact]
    public async Task Timeout_joins_child_before_return()
    {
        var (task, childPid, lifetime) = await StartScriptWithChild("1s", CancellationToken.None);
        using (lifetime)
        {
            Assert.Equal("fail", (await task.WaitAsync(lifetime.Token)).Status);
            await AssertChildGone(childPid);
        }
    }

    // Starts a script that spawns a child which would write late.txt after 2 s, and returns once
    // the child's pid is known.
    private async Task<(Task<StepEnvelope> Task, int ChildPid, CancellationTokenSource Lifetime)> StartScriptWithChild(
        string timeout, CancellationToken ct)
    {
        RequirePython();
        var pidFile = Path.Combine(_dir, "child.pid");
        var script = Script("import subprocess,sys,time,pathlib\np=subprocess.Popen([sys.executable,'-c',\"import time,pathlib;time.sleep(2);pathlib.Path('late.txt').write_text('escaped')\"])\npathlib.Path('child.pid').write_text(str(p.pid))\ntime.sleep(30)\n");
        var task = new ExecExpertRunner().RunAsync(ExecExpert(script, timeout: timeout), [], ct);
        var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(pidFile) || string.IsNullOrWhiteSpace(File.ReadAllText(pidFile)))
            await Task.Delay(10, lifetime.Token);
        return (task, int.Parse(File.ReadAllText(pidFile)), lifetime);
    }

    // The child sleeps 2 s before writing late.txt, so it must be gone well inside that window.
    private async Task AssertChildGone(int pid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(1);
        while (IsAlive(pid) && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.False(IsAlive(pid), $"child process {pid} is still running");
        Assert.False(File.Exists(Path.Combine(_dir, "late.txt")));
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }
    private static readonly Lazy<PythonInvocation?> WorkingPython = new(FindWorkingPython);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public ExecExpertRunnerTests() => Directory.CreateDirectory(_dir);
    public void Dispose()          => Directory.Delete(_dir, recursive: true);

    private string Script(string content, string name = "script.py")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return name; // relative name — WorkingDirectory is _dir
    }

    private ExpertDefinition ExecExpert(
        string args,
        string inputs    = "input",
        string outputKey = "result",
        string timeout   = "")
    {
        var python = RequirePython();
        return new("TestExec", "Input", "Output", "",
            Kind: "exec", Command: python.Command, Args: [..python.PrefixArgs, args], InputKeys: [new(inputs, "string")],
            OutputKeys: [new(outputKey, "string")], Timeout: timeout,
            ExpertDirectory: _dir);
    }

    [SkippableFact]
    public async Task RunAsync_ValidScript_WritesOutputKeyToContext()
    {
        var script = Script("import sys,json\nd=json.load(sys.stdin)\nprint(json.dumps({'result':d['input']}))\n");
        var runner  = new ExecExpertRunner();
        var expert  = ExecExpert(script);
        var context = new Dictionary<string, object> { ["input"] = "hello" };

        var envelope = await runner.RunAsync(expert, context);

        Assert.Equal("pass",  envelope.Status);
        Assert.Equal("hello", Assert.IsType<string>(envelope.StructuredValues!["result"]));

    }

    [SkippableFact]
    public async Task RunAsync_NonZeroExit_ReturnsFailEnvelope()
    {
        var script  = Script("import sys\nsys.exit(1)\n");
        var runner  = new ExecExpertRunner();
        var expert  = ExecExpert(script);
        var context = new Dictionary<string, object> { ["input"] = "x" };

        var envelope = await runner.RunAsync(expert, context);

        Assert.Equal("fail", envelope.Status);
        Assert.Contains("exited with code 1", envelope.Reason);
    }

    [SkippableFact]
    public async Task RunAsync_Timeout_ReturnsFailEnvelope()
    {
        var script  = Script("import time\ntime.sleep(10)\n");
        var runner  = new ExecExpertRunner();
        var expert  = ExecExpert(script, timeout: "1s");
        var context = new Dictionary<string, object> { ["input"] = "x" };

        var envelope = await runner.RunAsync(expert, context);

        Assert.Equal("fail", envelope.Status);
        Assert.Contains("timed out", envelope.Reason);
    }

    [SkippableFact]
    public async Task RunAsync_MissingOutputKey_ThrowsExpertLoadException()
    {
        var script  = Script("import json,sys\njson.load(sys.stdin)\nprint(json.dumps({'wrong_key':1}))\n");
        var runner  = new ExecExpertRunner();
        var expert  = ExecExpert(script);
        var context = new Dictionary<string, object> { ["input"] = "x" };

        var result = await runner.RunAsync(expert, context);
        Assert.Throws<ExpertLoadException>(() => ExpertFields.Publish(expert, result, context));
    }

    [SkippableFact]
    public async Task RunAsync_InvalidJson_ThrowsExpertLoadException()
    {
        var script  = Script("import sys\nsys.stdin.read()\nprint('not json')\n");
        var runner  = new ExecExpertRunner();
        var expert  = ExecExpert(script);
        var context = new Dictionary<string, object> { ["input"] = "x" };

        await Assert.ThrowsAsync<ExpertLoadException>(() => runner.RunAsync(expert, context));
    }

    [SkippableFact]
    public async Task RunAsync_MultipleInputKeys_AllSerializedToStdin()
    {
        var python = RequirePython();
        var script = Script(
            "import sys,json\n" +
            "d=json.load(sys.stdin)\n" +
            "print(json.dumps({'result': d['a'] + ' ' + d['b']}))\n");
        var runner  = new ExecExpertRunner();
        var expert  = new ExpertDefinition("TestExec", "Input", "Output", "",
            Kind: "exec", Command: python.Command, Args: [..python.PrefixArgs, script], InputKeys: [new("a", "string"), new("b", "string")],
            OutputKeys: [new("result", "string")], ExpertDirectory: _dir);
        var context = new Dictionary<string, object> { ["a"] = "hello", ["b"] = "world" };

        var envelope = await runner.RunAsync(expert, context);

        Assert.Equal("pass",        envelope.Status);
        Assert.Equal("hello world", Assert.IsType<string>(envelope.StructuredValues!["result"]));
    }

    [SkippableFact]
    public async Task RunAsync_CommandPlusArgs_DockerStyle()
    {
        var python = RequirePython();
        // command: python, args: script.py - mirrors docker/k8s command+args pattern
        var script  = Script("import sys,json\nd=json.load(sys.stdin)\nprint(json.dumps({'result':'ok'}))\n");
        var runner  = new ExecExpertRunner();
        var expert  = new ExpertDefinition("TestExec", "Input", "Output", "",
            Kind: "exec", Command: python.Command, Args: [..python.PrefixArgs, script],
            InputKeys: [new("input", "string")], OutputKeys: [new("result", "string")], ExpertDirectory: _dir);
        var context = new Dictionary<string, object> { ["input"] = "x" };

        var envelope = await runner.RunAsync(expert, context);

        Assert.Equal("pass", envelope.Status);
        Assert.Equal("ok",   Assert.IsType<string>(envelope.StructuredValues!["result"]));
    }

    [SkippableFact]
    public async Task RunAsync_ForwardsForgeEnvironmentVariables()
    {
        var outputDir = Path.Combine(_dir, "outputs");
        Directory.CreateDirectory(outputDir);
        var script = Script(
            "import os,json\n" +
            "out=os.environ['FORGE_OUTPUT_DIR']\n" +
            "open(os.path.join(out, 'proof.txt'), 'w').write('artifact proof')\n" +
            "print(json.dumps({'result':'wrote proof'}))\n");
        var runner  = new ExecExpertRunner();
        var expert  = ExecExpert(script);
        var context = new Dictionary<string, object>
        {
            ["input"] = "x",
            ["FORGE_OUTPUT_DIR"] = outputDir,
        };

        var envelope = await runner.RunAsync(expert, context);

        Assert.True(envelope.Status == "pass", envelope.Reason);
        Assert.Equal("wrote proof", Assert.IsType<string>(envelope.StructuredValues!["result"]));
        Assert.Equal("artifact proof", File.ReadAllText(Path.Combine(outputDir, "proof.txt")));
    }

    [SkippableTheory]
    [InlineData("{'result':'looks fine'}")]
    [InlineData("{'result':'unsure','status':'maybe'}")]
    public async Task RunAsync_JudgeReplyWithoutVerdict_FailsVerification(string reply)
    {
        var context = new Dictionary<string, object> { ["input"] = "x" };

        var envelope = await RunJudge(reply, context);

        Assert.Equal("fail", envelope.Status);
        Assert.StartsWith("The judge reply was not a valid verdict:", envelope.Reason);
        Assert.Equal(envelope.Reason, context["feedback"]);
    }

    [SkippableTheory]
    [InlineData("pass")]
    [InlineData("fail")]
    public async Task RunAsync_JudgeVerdict_ReturnsItsStatus(string status)
    {
        var context = new Dictionary<string, object> { ["input"] = "x" };

        var envelope = await RunJudge($"{{'result':'judged','status':'{status}','reason':'because'}}", context);

        Assert.Equal(status,   envelope.Status);
        Assert.Equal("judged", Assert.IsType<string>(envelope.StructuredValues!["result"]));
        Assert.Equal("because", envelope.Reason);
    }

    private async Task<StepEnvelope> RunJudge(string reply, Dictionary<string, object> context)
    {
        var script = Script($"import sys,json\nsys.stdin.read()\nprint(json.dumps({reply}))\n");
        var expert = ExecExpert(script) with { Role = "judge" };
        return await new ExecExpertRunner().RunAsync(expert, context);
    }

    private static PythonInvocation RequirePython()
    {
        var python = WorkingPython.Value;
        Skip.If(python is null, "No working Python 3 interpreter found (python3/python/py -3 probes failed)");
        return python!;
    }

    private static PythonInvocation? FindWorkingPython()
    {
        PythonInvocation[] candidates =
        [
            new("python3", []),
            new("python", []),
            new("py", ["-3"]),
        ];

        return candidates.FirstOrDefault(IsWorkingPython);
    }

    private static bool IsWorkingPython(PythonInvocation candidate)
    {
        const string probe = "import json,sys; print(json.dumps({'major': sys.version_info[0]}))";
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(candidate.Command)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
            }
        };

        foreach (var arg in candidate.PrefixArgs)
            process.StartInfo.ArgumentList.Add(arg);
        process.StartInfo.ArgumentList.Add("-c");
        process.StartInfo.ArgumentList.Add(probe);

        try
        {
            process.Start();
        }
        catch
        {
            return false;
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(3_000))
        {
            process.Kill(entireProcessTree: true);
            return false;
        }

        _ = stderrTask.Result;
        var stdout = stdoutTask.Result;
        if (process.ExitCode != 0)
            return false;

        try
        {
            using var json = JsonDocument.Parse(stdout);
            return json.RootElement.TryGetProperty("major", out var major)
                && major.GetInt32() >= 3;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record PythonInvocation(string Command, IReadOnlyList<string> PrefixArgs);
}
