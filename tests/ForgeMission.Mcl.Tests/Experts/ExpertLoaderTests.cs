using ForgeMission.Core.Experts;
using ForgeMission.Parser;

namespace ForgeMission.Tests.Experts;

public class ExpertLoaderTests : IDisposable
{
    [Theory]
    [InlineData("string", true)]
    [InlineData("float", true)]
    [InlineData("object", false)]
    public void Immutable_diagnostics_recognize_declared_string_parameters(string type, bool valid)
    {
        var markdown = $"---\nname: Reader\ninput: text\noutput: text\ninputKeys:\n  - goal: {type}\n---\nRead.";
        var expert = ExpertLoader.ParseContent("not-on-disk/Reader/expert.md", markdown);
        var ast = MclParser.Parse("mission Root(goal) = { Reader }");
        var definitions = new Dictionary<string, ExpertDefinition> { ["Reader"] = expert };
        var sources = new Dictionary<string, string> { ["Reader"] = markdown };
        if (valid) MissionValidator.Validate(ast, definitions, expertMarkdownByName: sources);
        else
        {
            var error = Assert.Throws<AggregateExpertLoadException>(() =>
                MissionValidator.Validate(ast, definitions, expertMarkdownByName: sources));
            Assert.Contains("MCL012", error.Errors.Single().Message);
            Assert.Equal(6, error.Errors.Single().Line);
        }
        Assert.Throws<ExpertLoadException>(() => MissionValidator.Validate(ast, definitions,
            expertMarkdownByName: new Dictionary<string, string>()));
    }
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public ExpertLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string ValidExpertMarkdown(
        string name   = "KubernetesArchitect",
        string input  = "MissionBrief",
        string output = "ArchitectureProposal",
        string body   = "You are a Kubernetes platform architect.") => $"""
        ---
        name: {name}
        input: {input}
        output: {output}
        ---

        {body}
        """;

    // Writes a flat expert file (legacy format)
    private void WriteFlatExpert(string filename, string content)
        => File.WriteAllText(Path.Combine(_dir, filename), content);

    // Writes a directory-per-expert (new format)
    private void WriteDirExpert(string name, string content)
    {
        var dir = Path.Combine(_dir, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "expert.md"), content);
    }

    // ---------------------------------------------------------------------------
    // Flat file format (backwards compat)

    [Fact]
    public void LoadAll_FlatFile_LoadsCorrectly()
    {
        WriteFlatExpert("KubernetesArchitect.md", ValidExpertMarkdown());
        var experts = new ExpertLoader(_dir).LoadAll();
        Assert.Single(experts);
        Assert.True(experts.ContainsKey("KubernetesArchitect"));
    }

    [Fact]
    public void LoadAll_FlatFile_ParsesFrontmatterFields()
    {
        WriteFlatExpert("KubernetesArchitect.md", ValidExpertMarkdown());
        var expert = new ExpertLoader(_dir).LoadAll()["KubernetesArchitect"];
        Assert.Equal("KubernetesArchitect", expert.Name);
        Assert.Equal("MissionBrief", expert.Input);
        Assert.Equal("ArchitectureProposal", expert.Output);
    }

    // ---------------------------------------------------------------------------
    // Directory-per-expert format (new)

    [Fact]
    public void LoadAll_DirectoryPerExpert_LoadsCorrectly()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown());
        var experts = new ExpertLoader(_dir).LoadAll();
        Assert.Single(experts);
        Assert.True(experts.ContainsKey("KubernetesArchitect"));
    }

    [Fact]
    public void LoadAll_DirectoryPerExpert_ParsesFrontmatterFields()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown());
        var expert = new ExpertLoader(_dir).LoadAll()["KubernetesArchitect"];
        Assert.Equal("KubernetesArchitect", expert.Name);
        Assert.Equal("MissionBrief", expert.Input);
        Assert.Equal("ArchitectureProposal", expert.Output);
    }

    [Fact]
    public void LoadAll_MultipleDirectoryExperts_LoadsAll()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown("KubernetesArchitect", "MissionBrief", "ArchitectureProposal"));
        WriteDirExpert("SecurityArchitect",   ValidExpertMarkdown("SecurityArchitect",   "ArchitectureProposal", "SecurityReview"));
        WriteDirExpert("PrincipalReviewer",   ValidExpertMarkdown("PrincipalReviewer",   "SecurityReview", "FinalReport"));
        var experts = new ExpertLoader(_dir).LoadAll();
        Assert.Equal(3, experts.Count);
    }

    [Fact]
    public void LoadAll_DirectoryWithoutExpertMd_IsIgnored()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown());
        Directory.CreateDirectory(Path.Combine(_dir, "EmptyDir")); // no expert.md
        var experts = new ExpertLoader(_dir).LoadAll();
        Assert.Single(experts);
    }

    [Fact]
    public void LoadAll_DuplicateExpertName_ThrowsNamingBothFiles()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown(body: "From directory"));
        WriteFlatExpert("Duplicate.md", ValidExpertMarkdown(body: "From flat file"));
        var dirFile  = Path.Combine(_dir, "KubernetesArchitect", "expert.md");
        var flatFile = Path.Combine(_dir, "Duplicate.md");

        var agg = Assert.Throws<AggregateExpertLoadException>(() => new ExpertLoader(_dir).LoadAll());

        var error = Assert.Single(agg.Errors);
        Assert.Contains("'KubernetesArchitect'", error.Message);
        Assert.Contains(dirFile, error.Message);
        Assert.Contains(flatFile, error.Message);
        Assert.Equal(flatFile, error.FilePath);
        Assert.Equal(2, error.Line);
    }

    [Fact]
    public void LoadAll_DuplicateExpertName_IsReportedWithOtherErrors()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown());
        WriteFlatExpert("Duplicate.md", ValidExpertMarkdown());
        WriteFlatExpert("Broken.md", "---\nname: Broken\ninput: x\n---\nBody");

        var agg = Assert.Throws<AggregateExpertLoadException>(() => new ExpertLoader(_dir).LoadAll());

        Assert.Equal(2, agg.Errors.Count);
        Assert.Contains(agg.Errors, e => e.Message.StartsWith("Duplicate expert name", StringComparison.Ordinal));
        Assert.Contains(agg.Errors, e => e.Message.Contains("'output'", StringComparison.Ordinal));
    }

    [Fact]
    public void LoadAll_MissingFrontmatterField_ThrowsExpertLoadException()
    {
        WriteDirExpert("Bad", "---\nname: Bad\n---\nBody");
        var agg = Assert.Throws<AggregateExpertLoadException>(() => new ExpertLoader(_dir).LoadAll());
        Assert.Contains("input", agg.Errors[0].Message);
    }

    // ---------------------------------------------------------------------------
    // Validation

    [Fact]
    public void Validate_MissingExpert_ThrowsExpertLoadException()
    {
        var ast = MclParser.Parse("""
            mission BuildOperator = {
                KubernetesArchitect
                -> SecurityArchitect
            }
            """);

        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown("KubernetesArchitect", "MissionBrief", "ArchitectureProposal"));
        var experts = new ExpertLoader(_dir).LoadAll();

        var ex = Assert.Throws<ExpertLoadException>(() => MissionValidator.Validate(ast, experts));
        Assert.Contains("SecurityArchitect", ex.Message);
    }

    [Fact]
    public void Validate_AllExpertsPresent_DoesNotThrow()
    {
        var ast = MclParser.Parse("""
            mission BuildOperator = {
                KubernetesArchitect
                -> SecurityArchitect
            }
            """);

        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown("KubernetesArchitect", "MissionBrief", "ArchitectureProposal"));
        WriteDirExpert("SecurityArchitect",   ValidExpertMarkdown("SecurityArchitect", "ArchitectureProposal", "SecurityReview"));
        var experts = new ExpertLoader(_dir).LoadAll();

        var ex = Record.Exception(() => MissionValidator.Validate(ast, experts));
        Assert.Null(ex);
    }

    [Fact]
    public void Validate_MissionUsedAsStep_DoesNotRequireMarkdownFile()
    {
        // Mission composition: a step that names another mission in the AST
        // is valid even without a markdown expert file.
        var ast = MclParser.Parse("""
            mission InnerMission = {
                RequirementsAnalyst
                -> PlatformArchitect
            }

            mission BuildOperator = {
                InnerMission
            }
            """);

        WriteDirExpert("RequirementsAnalyst", ValidExpertMarkdown("RequirementsAnalyst", "Brief", "Analysis"));
        WriteDirExpert("PlatformArchitect",   ValidExpertMarkdown("PlatformArchitect", "Analysis", "Design"));
        var experts = new ExpertLoader(_dir).LoadAll();

        var ex = Record.Exception(() => MissionValidator.Validate(ast, experts));
        Assert.Null(ex);
    }

    [Fact]
    public void Validate_SelfReferencingMission_ThrowsCircularReference()
    {
        var ast = MclParser.Parse("""
            mission X = {
                X
            }
            """);

        var ex = Assert.Throws<ExpertLoadException>(() =>
            MissionValidator.Validate(ast, [], missionFilePath: "mission.mcl"));

        Assert.Contains("Circular mission reference: 'X' -> 'X'", ex.Message);
        Assert.Equal("mission.mcl", ex.FilePath);
        Assert.True(ex.Line > 0);
    }

    [Fact]
    public void Validate_MultiMissionCycle_ThrowsCircularReference()
    {
        var ast = MclParser.Parse("""
            mission A = {
                B
            }

            mission B = {
                A
            }
            """);

        var ex = Assert.Throws<ExpertLoadException>(() =>
            MissionValidator.Validate(ast, [], missionFilePath: "mission.mcl"));

        Assert.Contains("Circular mission reference: 'A' -> 'B' -> 'A'", ex.Message);
        Assert.Equal("mission.mcl", ex.FilePath);
    }

    [Fact]
    public void Validate_AcyclicSubMission_DoesNotThrow()
    {
        var ast = MclParser.Parse("""
            mission A = {
                B
            }

            mission B = {
                SomeExpert
            }
            """);

        WriteDirExpert("SomeExpert", ValidExpertMarkdown("SomeExpert", "input", "output"));
        var experts = new ExpertLoader(_dir).LoadAll();

        var ex = Record.Exception(() => MissionValidator.Validate(ast, experts));

        Assert.Null(ex);
    }

    // ---------------------------------------------------------------------------
    // Role field

    [Fact]
    public void ParseFile_NoRoleField_IsJudgeFalse()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown());
        var expert = new ExpertLoader(_dir).LoadAll()["KubernetesArchitect"];
        Assert.False(expert.IsJudge);
    }

    [Fact]
    public void ParseFile_RoleJudge_IsJudgeTrue()
    {
        WriteDirExpert("QualityJudge", $"""
            ---
            name: QualityJudge
            input: explanation
            output: verdict
            role: judge
            ---

            You are a quality judge.
            """);
        var expert = new ExpertLoader(_dir).LoadAll()["QualityJudge"];
        Assert.True(expert.IsJudge);
    }

    [Fact]
    public void ParseFile_RoleCritic_IsJudgeFalse()
    {
        WriteDirExpert("PitchCritic", $"""
            ---
            name: PitchCritic
            input: draft
            output: critique
            role: critic
            ---

            You are a critic.
            """);
        var expert = new ExpertLoader(_dir).LoadAll()["PitchCritic"];
        Assert.False(expert.IsJudge);
    }

    // ---------------------------------------------------------------------------
    // Kind field

    [Fact]
    public void ParseFile_NoKindField_DefaultsToLlm()
    {
        WriteDirExpert("KubernetesArchitect", ValidExpertMarkdown());
        var expert = new ExpertLoader(_dir).LoadAll()["KubernetesArchitect"];
        Assert.Equal("llm", expert.Kind);
    }

    [Fact]
    public void ParseFile_KindHttp_SetsKind()
    {
        WriteDirExpert("Scorer", """
            ---
            name: Scorer
            input: features
            output: score
            kind: http
            endpoint: http://localhost:5000/score
            ---
            """);
        var expert = new ExpertLoader(_dir).LoadAll()["Scorer"];
        Assert.Equal("http", expert.Kind);
    }

    [Fact]
    public void ParseFile_KindHttp_ReadsEndpoint()
    {
        WriteDirExpert("Scorer", """
            ---
            name: Scorer
            input: features
            output: score
            kind: http
            endpoint: http://localhost:5000/score
            ---
            """);
        var expert = new ExpertLoader(_dir).LoadAll()["Scorer"];
        Assert.Equal("http://localhost:5000/score", expert.Endpoint);
    }

    [Fact]
    public void ParseFile_KindHttp_MissingEndpoint_Throws()
    {
        WriteDirExpert("Scorer", """
            ---
            name: Scorer
            input: features
            output: score
            kind: http
            ---
            """);
        var agg = Assert.Throws<AggregateExpertLoadException>(() => new ExpertLoader(_dir).LoadAll());
        Assert.Contains("endpoint", agg.Errors[0].Message);
    }

    // ---------------------------------------------------------------------------
    // kind: onnx validation

    private static string OnnxExpertMarkdown(
        string? model     = "./models/iso.onnx",
        string? inputKeys = "[{cpu: float}, {mem: float}]",
        string? outputKeys = "[{score: float}]",
        string? threshold = "0.85") =>
        $"""
        ---
        name: AnomalyDetector
        input: Normalised metric features
        output: Anomaly score
        kind: onnx
        {(model     is not null ? $"model: {model}"         : "")}
        {(inputKeys is not null ? $"inputKeys: {inputKeys}"       : "")}
        {(outputKeys is not null ? $"outputKeys: {outputKeys}" : "")}
        {(threshold is not null ? $"threshold: {threshold}" : "")}
        ---
        Detect anomalies.
        """;

    [Fact]
    public void OnnxExpert_ValidFrontmatter_ParsesAllFields()
    {
        WriteDirExpert("AnomalyDetector", OnnxExpertMarkdown());
        var experts = new ExpertLoader(_dir).LoadAll();
        var def = experts["AnomalyDetector"];
        Assert.Equal("onnx", def.Kind, ignoreCase: true);
        Assert.Equal("./models/iso.onnx", def.Model);
        Assert.Equal(["cpu", "mem"], def.InputKeys!.Select(field => field.Key));
        Assert.Equal(new("score", "float"), Assert.Single(def.OutputKeys!));
        Assert.Equal("0.85", def.Threshold);
    }

    [Theory]
    [InlineData("model")]
    [InlineData("inputKeys")]
    [InlineData("outputKeys")]
    [InlineData("threshold")]
    public void OnnxExpert_MissingRequiredField_ThrowsNamingIt(string field)
    {
        WriteDirExpert("AnomalyDetector", OnnxExpertMarkdownWithout(field));
        var agg = Assert.Throws<AggregateExpertLoadException>(() => new ExpertLoader(_dir).LoadAll());
        Assert.Contains(field, agg.Errors[0].Message);
    }

    private static string OnnxExpertMarkdownWithout(string field) => field switch
    {
        "model"     => OnnxExpertMarkdown(model: null),
        "inputKeys"    => OnnxExpertMarkdown(inputKeys: null),
        "outputKeys" => OnnxExpertMarkdown(outputKeys: null),
        "threshold" => OnnxExpertMarkdown(threshold: null),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    // ---------------------------------------------------------------------------
    // kind:exec validation (Spoke 5)

    private static string ExecExpertMarkdown(string command, string args = "") => $$"""
        ---
        name: StaticAnalyser
        kind: exec
        command: {{command}}
        {{(string.IsNullOrEmpty(args) ? "" : $"args: [{args}]")}}
        inputKeys: [{repo_path: string}]
        outputKeys: [{findings: string}]
        input: RepoPath
        output: Findings
        ---

        Runs static analysis.
        """;

    private static string TimedExecExpertMarkdown(string timeout) =>
        $"---\nname: Timed\nkind: exec\ncommand: echo\ninputKeys: [{{x: string}}]\noutputKeys: [{{y: string}}]\ninput: A\noutput: B\ntimeout: {timeout}\n---\nRun.";

    [Theory]
    [InlineData("30s", "30s")]
    [InlineData("2m", "2m")]
    [InlineData("\"\"", "")]
    public void ParseContent_AcceptedTimeout_IsKept(string yaml, string expected)
    {
        var expert = ExpertLoader.ParseContent("Timed/expert.md", TimedExecExpertMarkdown(yaml));
        Assert.Equal(expected, expert.Timeout);
    }

    [Theory]
    [InlineData("30", "30")]
    [InlineData("1h", "1h")]
    [InlineData("abc", "abc")]
    [InlineData("1.5s", "1.5s")]
    [InlineData("-5s", "-5s")]
    [InlineData("72000m", "72000m")]
    [InlineData("0s", "0s")]
    [InlineData("+5s", "+5s")]
    [InlineData("\" 5s\"", " 5s")]
    public void ParseContent_UnparseableTimeout_ThrowsNamingExpertAndValue(string yaml, string timeout)
    {
        var agg = Assert.Throws<AggregateExpertLoadException>(() =>
            ExpertLoader.ParseContent("Timed/expert.md", TimedExecExpertMarkdown(yaml)));
        var error = agg.Errors.Single();
        Assert.Contains("'Timed'", error.Message);
        Assert.Contains($"'{timeout}'", error.Message);
        Assert.Equal(9, error.Line);
        Assert.Equal(0, error.Column);
    }

    private static Program ExecMission => MclParser.Parse("""
        mission Audit = {
            StaticAnalyser
        }
        """);

    // ── typed context key validation ──────────────────────────────────────────

    private static string ExpertWithKeys(string name, string? outputKeys = null, string? inputKeys = null)
    {
        var lines = new System.Text.StringBuilder();
        lines.AppendLine($"---");
        lines.AppendLine($"name: {name}");
        lines.AppendLine($"input: something");
        lines.AppendLine($"output: something");
        if (outputKeys is not null) lines.AppendLine($"outputKeys:\n{outputKeys}");
        if (inputKeys  is not null) lines.AppendLine($"inputKeys:\n{inputKeys}");
        lines.AppendLine($"---");
        lines.AppendLine($"You are {name}.");
        return lines.ToString();
    }

    [Fact]
    public void ContextKeys_MatchingTypes_NoWarning()
    {
        WriteDirExpert("StepA", ExpertWithKeys("StepA", outputKeys: "  - score: float"));
        WriteDirExpert("StepB", ExpertWithKeys("StepB", inputKeys:  "  - score: float"));

        var ast      = MclParser.Parse("mission M = { StepA -> StepB }");
        var experts  = new ExpertLoader(_dir).LoadAll();
        MissionValidator.Validate(ast, experts);
    }

    [Theory]
    [InlineData("float", "string")]
    [InlineData("string", "float")]
    public void ContextKeys_TypeMismatch_ReportsMCL012(string output, string input)
    {
        WriteDirExpert("StepA", ExpertWithKeys("StepA", outputKeys: $"  - score: {output}"));
        WriteDirExpert("StepB", ExpertWithKeys("StepB", inputKeys: $"  - score: {input}"));

        var ast      = MclParser.Parse("mission M = { StepA -> StepB }");
        var experts  = new ExpertLoader(_dir).LoadAll();
        var errors = Assert.Throws<AggregateExpertLoadException>(() => MissionValidator.Validate(ast, experts));

        Assert.Contains("MCL012", Assert.Single(errors.Errors).Message);
        Assert.Contains("score", Assert.Single(errors.Errors).Message);
    }

    [Fact]
    public void ContextKeys_MissingUpstreamKey_ReportsMCL011()
    {
        WriteDirExpert("StepA", ExpertWithKeys("StepA"));
        WriteDirExpert("StepB", ExpertWithKeys("StepB", inputKeys: "  - score: float"));

        var ast      = MclParser.Parse("mission M = { StepA -> StepB }");
        var experts  = new ExpertLoader(_dir).LoadAll();
        var errors = Assert.Throws<AggregateExpertLoadException>(() => MissionValidator.Validate(ast, experts));

        Assert.Contains("MCL011", Assert.Single(errors.Errors).Message);
        Assert.Contains("score", Assert.Single(errors.Errors).Message);
    }

    [Fact]
    public void ContextKeys_PlainStepClearsDeclaredPipeFields()
    {
        WriteDirExpert("StepA", ExpertWithKeys("StepA", outputKeys: "  - score: float"));
        WriteDirExpert("InterveningText", ExpertWithKeys("InterveningText"));
        WriteDirExpert("StepB", ExpertWithKeys("StepB", inputKeys: "  - score: float"));

        var ast = MclParser.Parse("mission M = { StepA -> InterveningText -> StepB }");
        var experts = new ExpertLoader(_dir).LoadAll();
        var error = Assert.Throws<AggregateExpertLoadException>(() => MissionValidator.Validate(ast, experts));

        Assert.Contains("MCL011", Assert.Single(error.Errors).Message);
    }

    [Fact]
    public void ContextKeys_NoAnnotations_NoWarning()
    {
        WriteDirExpert("StepA", ExpertWithKeys("StepA"));
        WriteDirExpert("StepB", ExpertWithKeys("StepB"));

        var ast      = MclParser.Parse("mission M = { StepA -> StepB }");
        var experts  = new ExpertLoader(_dir).LoadAll();
        MissionValidator.Validate(ast, experts);
    }

    [Fact]
    public void ContextKeys_ParallelBlock_DoesNotAdvertiseFlatFields()
    {
        WriteDirExpert("StepA",  ExpertWithKeys("StepA",  outputKeys: "  - score: float"));
        WriteDirExpert("StepB",  ExpertWithKeys("StepB",  outputKeys: "  - label: string"));
        WriteDirExpert("StepC",  ExpertWithKeys("StepC",  inputKeys:  "  - score: float\n  - label: string"));

        var ast = MclParser.Parse("""
            mission M = {
                parallel { StepA StepB }
                -> StepC
            }
            """);
        var experts  = new ExpertLoader(_dir).LoadAll();
        var error = Assert.Throws<AggregateExpertLoadException>(() => MissionValidator.Validate(ast, experts));
        Assert.Equal(2, error.Errors.Count);
        Assert.All(error.Errors, issue => Assert.Contains("MCL011", issue.Message));
    }

    [Fact]
    public void Validate_ExecExpert_PackagedScript_Exists_DoesNotThrow()
    {
        var expertDir = Path.Combine(_dir, "StaticAnalyser");
        Directory.CreateDirectory(expertDir);
        File.WriteAllText(Path.Combine(expertDir, "expert.md"), ExecExpertMarkdown("python3", "./analysis.py"));
        File.WriteAllText(Path.Combine(expertDir, "analysis.py"), "# stub");

        var experts = new ExpertLoader(_dir).LoadAll();
        var ex      = Record.Exception(() => MissionValidator.Validate(ExecMission, experts));

        Assert.Null(ex);
    }


}
