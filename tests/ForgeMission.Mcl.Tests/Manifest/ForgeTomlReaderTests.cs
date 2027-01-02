using ForgeMission.Core.Manifest;

namespace ForgeMission.Tests.Manifest;

public class ForgeTomlReaderTests : IDisposable
{
    // One temp root per test (xUnit makes a new instance per test), deleted in Dispose, so no
    // test leaves folders behind even when it fails.
    private readonly string _tempRoot = Directory.CreateTempSubdirectory("forge-toml-tests-").FullName;

    public void Dispose() => Directory.Delete(_tempRoot, recursive: true);

    private string NewTempDir(string prefix) => Directory.CreateDirectory(Path.Combine(_tempRoot, prefix + Path.GetRandomFileName())).FullName;

    [Fact]
    public void Repeated_named_sections_reset_rows_and_unknown_section_preserves_line_validation()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"
            model = "old"
            apiKey = "discarded"
            [providers.default]
            provider = "ollama"
            model = "new"
            [experts]
            Reader = "local-reader"
            [ignored]
            marker = "literal"
            """);
        try
        {
            var manifest = ForgeTomlReader.TryRead(path)!;
            Assert.Equal("new", manifest.Providers["default"].Model);
            Assert.Null(manifest.Providers["default"].ApiKey);
            Assert.Equal("local-reader", manifest.Experts["Reader"]);
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(path)!, "forge.toml"), "\ninvalid assignment\n");
            Assert.Contains("expected key = value", Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path)).Message);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void Distribution_excludes_key_only_profiles_execution_and_capabilities_without_evaluation()
    {
        var path = WriteTempManifest("""
            [providers.default]
            apiKey = env(
            [execution]
            backend = env("PHASE76_MISSING_BACKEND")
            [capabilities.artifacts.inputs.source_file]
            max_size_mb = env("PHASE76_MISSING_SIZE")
            [experts]
            Reader = "ghcr.io/example/reader@1"
            [package]
            assets = [
                "experts/Reader/read.py",
                "models/identity.onnx"
            ]
            """);
        try
        {
            var result = ForgeTomlReader.TryReadDistribution(path)!;
            Assert.Equal("ghcr.io/example/reader@1", result.Experts["Reader"]);
            Assert.Equal(["experts/Reader/read.py", "models/identity.onnx"], result.Package.Assets);
            Assert.True(result.Package.HasExplicitAssets);
            Assert.Empty(result.Providers);
            Assert.Empty(result.Capabilities.Artifacts.Inputs);
            Assert.Equal("process", result.Execution.Backend);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void Distribution_reads_provider_and_model_without_evaluating_credentials_or_endpoint()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "anthropic"
            model = "claude-opus-5-5"
            apiKey = env(
            endpoint = env(
            """);

        var profile = ForgeTomlReader.TryReadDistribution(path)!.Providers["default"];

        Assert.Equal("anthropic", profile.Provider);
        Assert.Equal("claude-opus-5-5", profile.Model);
        Assert.Null(profile.ApiKey);
        Assert.Null(profile.Endpoint);
    }

    [Theory]
    [InlineData("claude", "claude-opus-5-5")]
    [InlineData("codex", "gpt-6.3-astra")]
    public void Both_readers_accept_literal_CLI_profiles_in_any_field_order(string cli, string model)
    {
        var path = WriteTempManifest($"""
            [providers.review]
            model = "{model}"
            cli = "{cli}"
            provider = "cli"
            """);

        foreach (var manifest in new[] { ForgeTomlReader.TryRead(path), ForgeTomlReader.TryReadDistribution(path) })
        {
            var profile = manifest!.Providers["review"];
            Assert.Equal("cli", profile.Provider);
            Assert.Equal(cli, profile.Cli);
            Assert.Equal(model, profile.Model);
            Assert.Null(profile.Effort);
            Assert.Null(profile.ApiKey);
            Assert.Null(profile.Endpoint);
        }
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    public void Both_readers_preserve_unfamiliar_CLI_effort(string cli)
    {
        const string effort = " future-level --verbose ";
        var path = WriteTempManifest($"""
            [providers.default]
            effort = "{effort}"
            model = "model"
            provider = "cli"
            cli = "{cli}"
            """);

        Assert.Equal(effort, ForgeTomlReader.TryRead(path)!.Providers["default"].Effort);
        Assert.Equal(effort, ForgeTomlReader.TryReadDistribution(path)!.Providers["default"].Effort);
    }

    [Theory]
    [InlineData("codex", "\"\"", "effort must be nonblank")]
    [InlineData("codex", "\"  \"", "effort must be nonblank")]
    [InlineData("codex", "\"not\tallowed\"", "no control characters")]
    [InlineData("codex", "\"multiple\nlines\"", "expected key = value")]
    [InlineData("codex", "env(\"FORGE_EFFORT\", \"high\")", "field \"effort\" must be literal")]
    [InlineData("codex", "42", "field \"effort\" must be literal")]
    [InlineData("codex", "\"one\"\neffort = \"two\"", "duplicate CLI field \"effort\"")]
    [InlineData("claude", "\"not\tallowed\"", "no control characters")]
    public void Both_readers_reject_invalid_effort_fields(string cli, string value, string expectedError)
    {
        var path = WriteTempManifest($"""
            [providers.default]
            provider = "cli"
            model = "model"
            cli = "{cli}"
            effort = {value}
            """);

        var error = Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
        Assert.Contains(expectedError, error.Message);
        Assert.Equal(error.Message, Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryReadDistribution(path)).Message);
    }

    [Theory]
    [InlineData("provider = \"cli\"\nmodel = \"m\"")]
    [InlineData("provider = \"openai\"\ncli = \"codex\"\nmodel = \"m\"")]
    [InlineData("provider = \"cli\"\ncli = \"./claude\"\nmodel = \"m\"")]
    [InlineData("provider = \"cli\"\ncli = \"codex --help\"\nmodel = \"m\"")]
    [InlineData("provider = env(\"NO_PROVIDER\", \"cli\")\ncli = \"codex\"\nmodel = \"m\"")]
    [InlineData("provider = \"cli\"\ncli = env(\"NO_CLI\", \"codex\")\nmodel = \"m\"")]
    [InlineData("provider = \"cli\"\ncli = \"codex\"\nmodel = env(\"MCL_MODEL\", \"m\")")]
    [InlineData("provider = \"cli\"\ncli = \"codex\"\nmodel = \"--help\"")]
    [InlineData("provider = \"cli\"\ncli = \"codex\"\nmodel = \"m --help\"")]
    [InlineData("provider = \"cli\"\ncli = \"codex\"\nmodel = \"m/2\"")]
    [InlineData("provider = \"cli\"\ncli = \"codex\"\nmodel = \"mé\"")]
    public void Both_readers_reject_invalid_CLI_selectors(string fields)
    {
        var path = WriteTempManifest("[providers.default]\n" + fields);
        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryReadDistribution(path));
    }

    [Theory]
    [InlineData("apiKey = env(")]
    [InlineData("endpoint = \"https://example.invalid\"")]
    [InlineData("flags = \"--help\"")]
    [InlineData("provider = \"openai\"")]
    [InlineData("cli = \"claude\"")]
    [InlineData("model = \"previous\"")]
    [InlineData("provider = \"openai\"\nmodel = \"old\"\n[providers.default]")]
    public void Both_readers_reject_extra_or_duplicate_CLI_fields_before_resolving_them(string extra)
    {
        var path = WriteTempManifest($"""
            [providers.default]
            {extra}
            provider = "cli"
            cli = "codex"
            model = "model"
            """);

        var error = Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
        Assert.DoesNotContain("malformed env", error.Message);
        Assert.Equal(error.Message, Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryReadDistribution(path)).Message);
    }

    [Theory]
    [InlineData(null, "gpt-4o-mini")]
    [InlineData("gpt-4o", "gpt-4o")]
    public void Distribution_model_uses_MCL_MODEL_or_its_literal_fallback(string? value, string expected)
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"
            model = env("MCL_MODEL", "gpt-4o-mini")
            """);
        var previous = Environment.GetEnvironmentVariable("MCL_MODEL");
        try
        {
            Environment.SetEnvironmentVariable("MCL_MODEL", value);
            Assert.Equal(expected, ForgeTomlReader.TryReadDistribution(path)!.Providers["default"].Model);
        }
        finally { Environment.SetEnvironmentVariable("MCL_MODEL", previous); }
    }

    [Theory]
    [InlineData("[experts]\nReader = env(\"PHASE76\")")]
    [InlineData("[package]\nassets = env(\"PHASE76\")")]
    [InlineData("[providers.default]\nprovider = \"openai\"\nmodel = env(\"UNAPPROVED\", \"gpt-4o-mini\")")]
    [InlineData("[providers.default]\nprovider = \"openai\"\nmodel = env(\"MCL_MODEL\", env(\"UNAPPROVED\"))")]
    [InlineData("[providers.default]\nprovider = env(\"MCL_MODEL\", \"openai\")\nmodel = \"gpt-4o-mini\"")]
    public void Distribution_rejects_selected_environment_expressions(string source)
    {
        var path = WriteTempManifest(source);
        try { Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryReadDistribution(path)); }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void Full_reader_also_reads_literal_package_assets()
    {
        var path = WriteTempManifest("[package]\nassets = [\"script.py\"]");
        try
        {
            var package = ForgeTomlReader.TryRead(path)!.Package;
            Assert.Equal(["script.py"], package.Assets);
            Assert.True(package.HasExplicitAssets);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("[package]", false)]
    [InlineData("[package]\nassets = []", true)]
    public void Both_readers_distinguish_an_absent_asset_list_from_an_explicit_empty_list(string toml, bool hasExplicitAssets)
    {
        var path = WriteTempManifest(toml);

        foreach (var manifest in new[] { ForgeTomlReader.TryRead(path), ForgeTomlReader.TryReadDistribution(path) })
        {
            Assert.Empty(manifest!.Package.Assets);
            Assert.Equal(hasExplicitAssets, manifest.Package.HasExplicitAssets);
        }
    }

    // Write a forge.toml to a temp dir next to a fake mission.mcl and return the mission path.
    private string WriteTempManifest(string toml)
    {
        var dir         = NewTempDir("forge-toml-test-");
        var missionPath = Path.Combine(dir, "mission.mcl");
        var tomlPath    = Path.Combine(dir, "forge.toml");
        File.WriteAllText(missionPath, "");
        File.WriteAllText(tomlPath, toml);
        return missionPath;
    }

    [Fact]
    public void NoForgeToml_ReturnsNull()
    {
        var dir         = NewTempDir("forge-toml-missing-");
        var missionPath = Path.Combine(dir, "mission.mcl");
        File.WriteAllText(missionPath, "");

        var result = ForgeTomlReader.TryRead(missionPath);

        Assert.Null(result);
    }

    [Fact]
    public void ExpertsSection_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [experts]
            KubernetesArchitect = "ghcr.io/katasec/forge-k8s-architect@0.1.0"
            SecurityArchitect   = "ghcr.io/katasec/forge-security-architect@0.1.0"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);
        Assert.Equal("ghcr.io/katasec/forge-k8s-architect@0.1.0",      manifest.Experts["KubernetesArchitect"]);
        Assert.Equal("ghcr.io/katasec/forge-security-architect@0.1.0", manifest.Experts["SecurityArchitect"]);
    }

    [Fact]
    public void ProvidersDefault_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"
            model    = "gpt-4o-mini"
            apiKey   = "sk-test-key"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);
        var profile = manifest.Providers["default"];
        Assert.Equal("openai",      profile.Provider);
        Assert.Equal("gpt-4o-mini", profile.Model);
        Assert.Equal("sk-test-key", profile.ApiKey);
        Assert.Null(profile.Endpoint);
    }

    [Fact]
    public void MultipleProviderProfiles_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"
            model    = "gpt-4o-mini"
            apiKey   = "sk-test"

            [providers.fast]
            provider = "anthropic"
            model    = "claude-haiku-4-5-20251001"
            apiKey   = "sk-ant-test"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);
        Assert.Equal(2, manifest.Providers.Count);
        Assert.Equal("openai",    manifest.Providers["default"].Provider);
        Assert.Equal("anthropic", manifest.Providers["fast"].Provider);
    }

    [Fact]
    public void EnvCall_NoDefault_ResolvesVariable()
    {
        var previous = Environment.GetEnvironmentVariable("FORGE_TEST_KEY");
        Environment.SetEnvironmentVariable("FORGE_TEST_KEY", "resolved-from-env");
        try
        {
            var path = WriteTempManifest("""
                [providers.default]
                provider = "openai"
                model    = "gpt-4o-mini"
                apiKey   = env("FORGE_TEST_KEY")
                """);

            var manifest = ForgeTomlReader.TryRead(path);

            Assert.Equal("resolved-from-env", manifest!.Providers["default"].ApiKey);
        }
        finally { Environment.SetEnvironmentVariable("FORGE_TEST_KEY", previous); }
    }

    [Fact]
    public void EnvCall_WithDefault_UsesDefaultWhenUnset()
    {
        Environment.SetEnvironmentVariable("FORGE_MISSING_KEY", null);
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"
            model    = "gpt-4o-mini"
            apiKey   = env("FORGE_MISSING_KEY", "fallback-key")
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.Equal("fallback-key", manifest!.Providers["default"].ApiKey);
    }

    [Fact]
    public void ExpertsAndProviders_BothPresent_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [experts]
            Architect = "ghcr.io/katasec/architect@0.1.0"

            [providers.default]
            provider = "openai"
            model    = "gpt-4o-mini"
            apiKey   = "sk-test"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);
        Assert.Single(manifest.Experts);
        Assert.Single(manifest.Providers);
    }

    [Fact]
    public void EmptyFile_ReturnsEmptyManifest()
    {
        var path = WriteTempManifest("");

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);
        Assert.Empty(manifest.Experts);
        Assert.Empty(manifest.Providers);
    }

    [Fact]
    public void UnknownProvider_ThrowsForgeTomlException()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "groq"
            model    = "llama3"
            apiKey   = "key"
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }

    [Fact]
    public void UnknownField_ThrowsForgeTomlException()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider    = "openai"
            model       = "gpt-4o-mini"
            apiKey      = "key"
            temperature = "0.7"
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }

    [Fact]
    public void MissingProviderField_ThrowsForgeTomlException()
    {
        var path = WriteTempManifest("""
            [providers.default]
            model  = "gpt-4o-mini"
            apiKey = "key"
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }

    [Fact]
    public void WithEndpoint_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [providers.azure]
            provider = "azure"
            model    = "gpt-4o"
            apiKey   = "az-key"
            endpoint = "https://my-org.openai.azure.com/"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.Equal("https://my-org.openai.azure.com/", manifest!.Providers["azure"].Endpoint);
    }

    [Fact]
    public void InlineComment_IsIgnored()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"   # use OpenAI
            model    = "gpt-4o-mini"
            apiKey   = "sk-test"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.Equal("openai", manifest!.Providers["default"].Provider);
    }

    [Fact]
    public void ExecutionSection_DefaultsApplied_WhenAbsent()
    {
        var path = WriteTempManifest("""
            [providers.default]
            provider = "openai"
            model    = "gpt-4o-mini"
            apiKey   = "sk-test"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.Equal("process", manifest!.Execution.Backend);
        Assert.Equal("30s",     manifest!.Execution.DefaultTimeout);
    }

    [Theory]
    [InlineData("45s")]
    [InlineData("2m")]
    [InlineData("")]
    public void ExecutionSection_AcceptedDefaultTimeout_IsKept(string timeout)
    {
        var path = WriteTempManifest($"[execution]\ndefaultTimeout = \"{timeout}\"\n");

        Assert.Equal(timeout, ForgeTomlReader.TryRead(path)!.Execution.DefaultTimeout);
    }

    [Theory]
    [InlineData("30")]
    [InlineData("soon")]
    [InlineData("1,5m")]
    [InlineData("-5s")]
    [InlineData("5000000s")]
    [InlineData("0s")]
    [InlineData("+5s")]
    [InlineData(" 5s")]
    public void ExecutionSection_UnparseableDefaultTimeout_Throws(string timeout)
    {
        var path = WriteTempManifest($"[execution]\ndefaultTimeout = \"{timeout}\"\n");

        var error = Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
        Assert.Contains($"defaultTimeout \"{timeout}\"", error.Message);
    }

    [Fact]
    public void ExecutionSection_BackendAndTimeout_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [execution]
            backend        = "process"
            defaultTimeout = "60s"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.Equal("process", manifest!.Execution.Backend);
        Assert.Equal("60s",     manifest!.Execution.DefaultTimeout);
    }

    [Fact]
    public void ExecutionSection_UnknownBackend_Throws()
    {
        var path = WriteTempManifest("""
            [execution]
            backend = "wasm"
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }

    [Fact]
    public void ExecutionSection_UnknownField_Throws()
    {
        var path = WriteTempManifest("""
            [execution]
            backend    = "process"
            sandboxing = "true"
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }

    [Fact]
    public void ArtifactCapabilities_ParsedCorrectly()
    {
        var path = WriteTempManifest("""
            [capabilities.artifacts.inputs.source]
            content_types = [
              "image/jpeg",
              "image/png",
              "application/pdf",
            ]
            max_size_mb = 100

            [capabilities.artifacts.modes.text]
            output_content_type = "text/plain"
            output_extension = ".txt"
            default = true

            [capabilities.artifacts.modes.pdf]
            output_content_type = "application/pdf"
            output_extension = ".pdf"
            """);

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);

        var source = manifest.Capabilities.Artifacts.Inputs["source"];
        Assert.Equal(["image/jpeg", "image/png", "application/pdf"], source.ContentTypes);
        Assert.Equal(100, source.MaxSizeMb);

        var text = manifest.Capabilities.Artifacts.Modes["text"];
        Assert.Equal("text/plain", text.OutputContentType);
        Assert.Equal(".txt", text.OutputExtension);
        Assert.True(text.Default);

        var pdf = manifest.Capabilities.Artifacts.Modes["pdf"];
        Assert.Equal("application/pdf", pdf.OutputContentType);
        Assert.Equal(".pdf", pdf.OutputExtension);
        Assert.False(pdf.Default);
    }

    [Fact]
    public void ArtifactCapabilities_DefaultsToEmpty_WhenAbsent()
    {
        var path = WriteTempManifest("");

        var manifest = ForgeTomlReader.TryRead(path);

        Assert.NotNull(manifest);
        Assert.Empty(manifest.Capabilities.Artifacts.Inputs);
        Assert.Empty(manifest.Capabilities.Artifacts.Modes);
    }

    [Fact]
    public void ArtifactInput_MissingContentTypes_Throws()
    {
        var path = WriteTempManifest("""
            [capabilities.artifacts.inputs.source]
            max_size_mb = 100
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }

    [Fact]
    public void ArtifactMode_UnknownField_Throws()
    {
        var path = WriteTempManifest("""
            [capabilities.artifacts.modes.text]
            output_content_type = "text/plain"
            output_extension = ".txt"
            cost_hint = "cheap"
            """);

        Assert.Throws<ForgeTomlException>(() => ForgeTomlReader.TryRead(path));
    }
}
