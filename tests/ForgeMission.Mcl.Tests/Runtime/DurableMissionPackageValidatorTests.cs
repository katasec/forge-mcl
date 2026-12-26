using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ForgeMission.Core.Manifest;
using ForgeMission.Core.Runtime;

namespace ForgeMission.Tests.Runtime;

/// <summary>Resolved durable content is validated without local configuration or file access.</summary>
public class DurableMissionPackageValidatorTests
{
    [Fact]
    public void Generated_json_roundtrip_preserves_assets_and_canonical_hash()
    {
        var original = Rehash(RootPackage() with { Assets = [Asset("experts/Reader/read.py", [0, 1, 255])] });
        var (json, restored) = RoundTrip(original);
        AssertSameHashAndValid(original, restored);
        Assert.Contains("\"assets\"", json);
        var asset = Assert.Single(restored.Assets!);
        Assert.Equal(new byte[] { 0, 1, 255 }, asset.Bytes);
    }

    [Fact]
    public void Generated_json_roundtrip_without_assets_omits_them_and_keeps_canonical_hash()
    {
        var original = RootPackage();
        var (json, restored) = RoundTrip(original);
        AssertSameHashAndValid(original, restored);
        Assert.DoesNotContain("\"assets\"", json);
        Assert.DoesNotContain("\"selection\"", json);
        Assert.Null(restored.Assets);
        var explicitNull = JsonSerializer.Deserialize(json[..^1] + ",\"assets\":null}", PackageTestJsonContext.Default.DurableMissionPackageInput)!;
        Assert.Equal(original.PackageHash, DurableMissionPackageValidator.ComputeHash(explicitNull));
        Assert.Equal(original.PackageHash, DurableMissionPackageValidator.ComputeHash(original with { Assets = [] }));
    }

    private static DurableMissionPackageInput RootPackage() =>
        Package("mission Root(message) = { Reader }", "Root", "message", "Reader");

    private static (string Json, DurableMissionPackageInput Restored) RoundTrip(DurableMissionPackageInput original)
    {
        var json = JsonSerializer.Serialize(original, PackageTestJsonContext.Default.DurableMissionPackageInput);
        return (json, JsonSerializer.Deserialize(json, PackageTestJsonContext.Default.DurableMissionPackageInput)!);
    }

    private static void AssertSameHashAndValid(DurableMissionPackageInput original, DurableMissionPackageInput restored)
    {
        Assert.Equal(original.PackageHash, DurableMissionPackageValidator.ComputeHash(restored));
        Assert.True(DurableMissionPackageValidator.TryValidate(restored, out _, out var reason), reason);
    }

    [Fact]
    public void Construction_selects_parameterless_root_and_only_reachable_declared_names()
    {
        var reader = Resolved("Reader", "exec", "command: python3\ninputKeys: [{source_file: string}, {mode: string}, {token_count: string}, {output_dir: string}]\noutputKeys: [{text: string}]");
        var unused = Resolved("Unused", "llm", "inputKeys: [{unused: string}]");
        var source = "let mode = \"text\"\nmission Root = { Child }\nmission Child = { Reader }";
        Assert.True(DurableMissionPackageValidator.TryCreate(source, [reader, unused], [], out var package, out var reason), reason);
        Assert.Equal("", package!.RootInputName);
        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out reason), reason);
        Assert.Equal(["mode", "source_file", "token_count"], validated!.AdmittedInputNames);
        Assert.True(DurableMissionPackageValidator.TryValidateInputNames(validated, ["mode", "source_file"], out reason), reason);
        Assert.False(DurableMissionPackageValidator.TryValidateInputNames(validated, ["unused"], out _));
        Assert.False(DurableMissionPackageValidator.TryValidateInputNames(validated, ["mode", "mode"], out _));
    }

    [Theory]
    [InlineData("output")]
    [InlineData("apiKey")]
    [InlineData("FORGE_VALUE")]
    [InlineData("output_dir")]
    public void Reserved_named_inputs_are_rejected(string name)
    {
        var package = Package("mission Root(message) = { Reader }", "Root", "message", "Reader");
        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out _));
        Assert.False(DurableMissionPackageValidator.TryValidateInputNames(validated!, ["message", name], out _));
        Assert.False(DurableMissionPackageValidator.TryValidateInputNames(validated!, [], out _));
    }

    [Theory]
    [InlineData("../script.py")]
    [InlineData("/script.py")]
    [InlineData("x\\script.py")]
    [InlineData("INPUTS/file")]
    [InlineData("outputs/file")]
    [InlineData("MISSION.MCL")]
    [InlineData("experts/reader/EXPERT.md")]
    [InlineData("experts")]
    public void Assets_cannot_escape_or_replace_staged_files(string path)
    {
        var package = Rehash(Package("mission Root(message) = { Reader }", "Root", "message", "Reader")
            with { Assets = [Asset(path, [1])] });
        Assert.False(DurableMissionPackageValidator.TryValidate(package, out _, out _));
    }

    [Fact]
    public void Asset_digest_and_case_collisions_are_checked()
    {
        var package = Rehash(Package("mission Root(message) = { Reader }", "Root", "message", "Reader")
            with { Assets = [Asset("read.py", [1])] });
        Assert.False(DurableMissionPackageValidator.TryValidate(Rehash(package with { Assets = [package.Assets![0] with { Bytes = [2] }] }), out _, out _));
        Assert.False(DurableMissionPackageValidator.TryValidate(Rehash(package with { Assets = [Asset("read.py", [1]), Asset("READ.py", [1])] }), out _, out _));
    }

    [Fact]
    public void Assets_differing_only_in_the_ignored_executable_flag_hash_the_same()
    {
        var package = Package("mission Root(message) = { Reader }", "Root", "message", "Reader");
        var plain = package with { Assets = [Asset("read.py", [1])] };
        var flagged = package with { Assets = [Asset("read.py", [1]) with { Executable = true }] };
        Assert.Equal(DurableMissionPackageValidator.ComputeHash(plain), DurableMissionPackageValidator.ComputeHash(flagged));
    }

    [Theory]
    [InlineData("let value = env(\"PHASE76\")\nmission Root(message) = { Reader }")]
    [InlineData("mission Root(message) = { Reader with(value: env(\"PHASE76\")) }")]
    [InlineData("let provider = \"test\"\nmission Root(message) = { Reader }")]
    public void Authored_environment_and_reserved_bindings_are_rejected(string source)
    {
        var package = Package(source, "Root", "message", "Reader");
        Assert.False(DurableMissionPackageValidator.TryValidate(package, out _, out _));
    }

    [Fact]
    public void Actual_json_budget_includes_base64_and_escaping()
    {
        var package = Package("mission Root(message) = { Reader }", "Root", "message", "Reader");
        var bytes = new byte[3 * 1024 * 1024];
        Assert.False(DurableMissionPackageValidator.TryValidate(Rehash(package with { Assets = [Asset("large.bin", bytes)] }), out _, out var reason));
        Assert.Contains("serialized", reason);
        var markdown = package.ResolvedExperts[0].ExpertMarkdown + new string('<', 800_000);
        var entry = package.ResolvedExperts[0] with { ExpertMarkdown = markdown, LockHash = Hash(Encoding.UTF8.GetBytes(markdown)) };
        Assert.False(DurableMissionPackageValidator.TryValidate(Rehash(package with { ResolvedExperts = [entry] }), out _, out reason));
        Assert.Contains("serialized", reason);
    }

    [Fact]
    public void All_existing_kinds_more_than_two_experts_and_relative_model_assets_are_admitted()
    {
        var experts = new[] {
            Resolved("Llm"), Resolved("Rule", "rule", "check: true"),
            Resolved("Exec", "exec", "command: arbitrary-command\ninputKeys: [{message: string}]\noutputKeys: [{score: float}]"),
            Resolved("Onnx", "onnx", "model: ../../models/identity.onnx\ninputKeys: [{score: float}]\noutputKeys: [{result: float}]\nthreshold: 0.5"),
            Resolved("Http", "http", "endpoint: https://example.invalid/"), Resolved("Search", "search") };
        var source = "mission Root(message) = { Llm -> Rule -> Exec -> Onnx -> Http -> Search }";
        Assert.True(DurableMissionPackageValidator.TryCreate(source, experts, [Asset("models/identity.onnx", [1])], out var package, out var reason), reason);
        Assert.False(DurableMissionPackageValidator.TryValidate(Rehash(package! with { Assets = [] }), out _, out _));
        Assert.False(DurableMissionPackageValidator.TryCreate("mission Root = { Unknown }", [Resolved("Unknown", "future")], [], out _, out _));
    }

    private static DurableMissionPackageInput Rehash(DurableMissionPackageInput package) => package with { PackageHash = DurableMissionPackageValidator.ComputeHash(package) };
    private static string Hash(byte[] bytes) => "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static DurableMissionAssetInput Asset(string path, byte[] bytes) => new(path, "application/octet-stream", bytes, Hash(bytes));
    private static DurableResolvedExpertInput Resolved(string name, string kind = "llm", string extra = "")
    {
        var markdown = $"---\nname: {name}\nkind: {kind}\ninput: text\noutput: text\n{extra}\n---\nAnswer.";
        return new(name, "experts", $"experts/{name}/expert.md", Hash(Encoding.UTF8.GetBytes(markdown)), markdown);
    }
    [Fact]
    public void A_step_using_a_listed_profile_is_accepted_and_reports_that_profile()
    {
        var package = Package("mission Chat(message) = {\n    Answerer using anthropic\n}\n", "Chat", "message", "Answerer");

        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out var reason), reason);
        // Independently calculated from the pre-assets format-1 length-prefixed content.
        Assert.Equal("sha256:58e4db62aa532e40fb3a96a43be1968698f5a21e909b2d6613d3a5dff506e271", package.PackageHash);
        Assert.Equal(["anthropic"], validated!.ProviderProfileNames);
    }

    [Fact]
    public void Steps_without_using_run_on_the_default_profile()
    {
        var package = Package("mission Janus(task) = {\n    Proposer\n    -> Reviewer\n}\n", "Janus", "task", "Proposer", "Reviewer");

        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out var reason), reason);
        Assert.Equal([DurableMissionPackageValidator.DefaultProviderProfile], validated!.ProviderProfileNames);
    }

    [Fact]
    public void A_step_using_an_arbitrary_profile_reports_its_name()
    {
        var package = Package("mission Chat(message) = {\n    Answerer using forbidden\n}\n", "Chat", "message", "Answerer");

        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out var reason), reason);
        Assert.Equal(["forbidden"], validated!.ProviderProfileNames);
    }

    [Fact]
    public void Llm_steps_on_different_profiles_are_collected_in_order()
    {
        var package = Package("mission Janus(task) = {\n    Proposer using anthropic\n    -> Reviewer\n}\n", "Janus", "task", "Proposer", "Reviewer");

        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out var reason), reason);
        Assert.Equal(["anthropic", "default"], validated!.ProviderProfileNames);
    }

    [Theory]
    [InlineData("", "default")]
    [InlineData(" using review", "review")]
    public void Construction_pins_the_reachable_profile_and_hashes_only_its_pair(string usingClause, string profileName)
    {
        var source = $"mission Root(message) = {{ Child }}\nmission Child = {{ Reader{usingClause} }}\nmission Unused = {{ Reader using ignored }}";
        var entry = Package(source, "Root", "message", "Reader").ResolvedExperts;
        var profiles = new Dictionary<string, ProviderProfile>
        {
            [profileName] = new() { Provider = "anthropic", Model = "claude-opus-5-5", ApiKey = "exclude-key", Endpoint = "exclude-endpoint" },
            ["ignored"] = new() { Provider = "openai", Model = "gpt-4o" },
        };

        Assert.True(DurableMissionPackageValidator.TryCreate(source, entry, [], profiles, out var package, out var reason), reason);

        var (json, restored) = RoundTrip(package!);
        AssertSameHashAndValid(package!, restored);
        Assert.Equal(new DurableModelSelection("anthropic", "claude-opus-5-5"), restored.Selection);
        Assert.DoesNotContain("exclude-", json);
        Assert.DoesNotContain("gpt-4o", json);
        Assert.NotEqual(restored.PackageHash, DurableMissionPackageValidator.ComputeHash(restored with { Selection = null }));
        Assert.False(DurableMissionPackageValidator.TryValidate(restored with { Selection = new("openai", "gpt-4o") }, out _, out reason));
        Assert.Contains("hash", reason);
    }

    [Fact]
    public void Construction_rejects_CLI_credentials_even_without_the_TOML_reader()
    {
        var original = RootPackage();
        var profiles = new Dictionary<string, ProviderProfile>
        {
            ["default"] = new() { Provider = "cli", Cli = "codex", Model = "model", ApiKey = "exclude-key" },
        };

        Assert.False(DurableMissionPackageValidator.TryCreate(original.MissionSource, original.ResolvedExperts, [], profiles,
            out _, out var reason));
        Assert.Contains("apiKey", reason);
        Assert.DoesNotContain("exclude-key", reason);
    }

    [Fact]
    public void CLI_model_identifier_limit_applies_to_rehashed_packages()
    {
        var model = "0._-" + new string('m', 124);
        var package = RootPackage() with { Selection = new("claude-cli", model) };
        Assert.True(DurableMissionPackageValidator.TryValidate(Rehash(package), out _, out var reason), reason);
        var tooLong = package with { Selection = new("claude-cli", model + "m") };
        Assert.False(DurableMissionPackageValidator.TryValidate(Rehash(tooLong), out _, out _));
    }

    [Theory]
    [InlineData("claude", "claude-cli", "claude-opus-5-5", "default", "")]
    [InlineData("codex", "codex-cli", "gpt-6.3-astra", "review", " using review")]
    public void Construction_pins_the_CLI_and_model_in_the_existing_hashed_pair(
        string cli, string provider, string model, string name, string usingClause)
    {
        var source = $"mission Root(message) = {{ Reader{usingClause} }}";
        var profiles = new Dictionary<string, ProviderProfile> { [name] = new() { Provider = "cli", Cli = cli, Model = model } };

        Assert.True(DurableMissionPackageValidator.TryCreate(source, [Resolved("Reader")], [], profiles, out var package, out var reason), reason);

        var (_, restored) = RoundTrip(package!);
        AssertSameHashAndValid(package!, restored);
        Assert.Equal(new DurableModelSelection(provider, model), restored.Selection);
        Assert.True(DurableModelSelection.IsClientProvider(restored.Selection!.Provider));
        Assert.False(DurableMissionPackageValidator.TryValidate(restored with { Selection = new(provider, "other") }, out _, out reason));
        Assert.Contains("hash", reason);
        Assert.False(DurableMissionPackageValidator.TryValidate(restored with { Selection = new("openai", model) }, out _, out reason));
        Assert.Contains("hash", reason);
    }

    [Theory]
    [InlineData("claude", "claude-cli")]
    [InlineData("codex", "codex-cli")]
    public void Construction_preserves_CLI_effort_locally_and_keeps_the_existing_hash_and_JSON(string cli, string provider)
    {
        const string effort = " future level ";
        var original = RootPackage();
        var profiles = new Dictionary<string, ProviderProfile>
        {
            ["default"] = new() { Provider = "cli", Cli = cli, Model = "model", Effort = effort },
        };
        var withoutEffort = Rehash(original with { Assets = [], Selection = new(provider, "model") });

        Assert.True(DurableMissionPackageValidator.TryCreate(original.MissionSource, original.ResolvedExperts, [], profiles,
            out var package, out var reason), reason);
        Assert.Equal(effort, package!.Selection!.Effort);
        Assert.Equal(withoutEffort.PackageHash, package.PackageHash);
        Assert.True(DurableMissionPackageValidator.TryValidate(package, out var validated, out reason), reason);
        Assert.Equal(effort, validated!.Input.Selection!.Effort);

        var (json, restored) = RoundTrip(package);
        Assert.Equal(RoundTrip(withoutEffort).Json, json);
        Assert.Equal(withoutEffort.Selection, restored.Selection);
        AssertSameHashAndValid(withoutEffort, restored);
    }

    [Theory]
    [InlineData("cli", "codex", "")]
    [InlineData("cli", "codex", "  ")]
    [InlineData("cli", "codex", "invalid\nvalue")]
    [InlineData("cli", "claude", "invalid\nvalue")]
    [InlineData("anthropic", null, "high")]
    public void Construction_rejects_invalid_effort_without_the_TOML_reader(string provider, string? cli, string effort)
    {
        var original = RootPackage();
        var profiles = new Dictionary<string, ProviderProfile>
        {
            ["default"] = new() { Provider = provider, Cli = cli, Model = "model", Effort = effort },
        };

        Assert.False(DurableMissionPackageValidator.TryCreate(original.MissionSource, original.ResolvedExperts, [], profiles,
            out _, out var reason));
        Assert.Contains("effort", reason);
    }

    [Theory]
    [InlineData("codex-cli", "")]
    [InlineData("codex-cli", "  ")]
    [InlineData("codex-cli", "invalid\0value")]
    [InlineData("claude-cli", "invalid\0value")]
    [InlineData("anthropic", "high")]
    public void Validation_rejects_invalid_effort_on_an_existing_selection(string provider, string effort)
    {
        var original = Rehash(RootPackage() with { Selection = new(provider, "model") });
        var package = original with { Selection = original.Selection! with { Effort = effort } };

        Assert.False(DurableMissionPackageValidator.TryValidate(package, out _, out var reason));
        Assert.Contains("shape", reason);
    }

    [Fact]
    public void Construction_without_a_reachable_declaration_retains_the_original_hash()
    {
        var original = RootPackage();
        var profiles = new Dictionary<string, ProviderProfile> { ["unused"] = new() { Provider = "openai", Model = "gpt-4o" } };

        Assert.True(DurableMissionPackageValidator.TryCreate(original.MissionSource, original.ResolvedExperts, [], profiles,
            out var package, out var reason), reason);

        Assert.Null(package!.Selection);
        Assert.Equal(original.PackageHash, package.PackageHash);
    }

    [Fact]
    public void Construction_rejects_a_TOML_selection_with_mixed_reachable_profiles()
    {
        var original = Package("mission Root(message) = { Reader using first -> Reader }", "Root", "message", "Reader");
        var profiles = new Dictionary<string, ProviderProfile> { ["first"] = new() { Provider = "openai", Model = "gpt-4o" } };

        Assert.False(DurableMissionPackageValidator.TryCreate(original.MissionSource, original.ResolvedExperts, [], profiles,
            out _, out var reason));
        Assert.Contains("exactly one reachable LLM provider profile", reason);

        var rehashed = Rehash(original with { Selection = new("openai", "gpt-4o") });
        Assert.False(DurableMissionPackageValidator.TryValidate(rehashed, out _, out reason));
        Assert.Contains("exactly one reachable LLM provider profile", reason);
    }

    [Theory]
    [InlineData("", "gpt-4o")]
    [InlineData("openai", "gpt 4o")]
    [InlineData("cli", "m")]
    [InlineData("claude-cli", "--help")]
    [InlineData("codex-cli", "model/other")]
    public void Invalid_selection_tokens_are_rejected(string provider, string model)
    {
        var original = Rehash(RootPackage() with { Selection = new(provider, model) });

        Assert.False(DurableMissionPackageValidator.TryValidate(original, out _, out var reason));
        Assert.Contains("shape", reason);
    }

    private static DurableMissionPackageInput Package(string source, string mission, string input, params string[] experts)
    {
        var resolved = experts.Select(name =>
        {
            var markdown = $"---\nname: {name}\nkind: llm\ninput: {input}\noutput: answer\n---\nAnswer.\n\n{{{{{input}}}}}\n";
            var hash = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(markdown))).ToLowerInvariant();
            return new DurableResolvedExpertInput(name, "experts", $"experts/{name}/expert.md", hash, markdown);
        }).ToArray();
        var raw = new DurableMissionPackageInput(DurableMissionPackageValidator.CurrentFormatVersion, "", source, mission, input, resolved);
        return raw with { PackageHash = DurableMissionPackageValidator.ComputeHash(raw) };
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DurableMissionPackageInput))]
internal partial class PackageTestJsonContext : JsonSerializerContext;
