using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using ForgeMission.Tests.Cli.Harness;

namespace ForgeMission.Tests.Cli;

// ~/.forge/config.json defaults and preservation through the CLI process.
public sealed class ForgeConfigTests
{
    // Pins through the process: a malformed ~/.forge/config.json stops the command with exit 1,
    // nothing on stdout, and an error naming the file.
    [Fact]
    public async Task Invalid_json_stops_with_a_clear_error()
    {
        await using var harness = ForgeCliHarness.Start();
        harness.WriteConfig("{ api: ");

        var result = await harness.RunAsync("whoami");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardOutput);
        Assert.Contains(ConfigPath(harness), result.StandardError);
        Assert.Empty(harness.Proxy.Attempts);
    }

    // api.endpoint is trimmed of whitespace and trailing slashes; blank means the hosted default.
    [Fact]
    public async Task The_configured_api_endpoint_is_where_a_hosted_command_is_sent()
    {
        await using var harness = ForgeCliHarness.Start();
        var stub = await harness.StartStubAsync(_ => new StubResponse(500, "boom"));
        harness.SignIn("https://example.invalid");
        harness.WriteConfig($$"""{ "api": { "endpoint": "  {{stub.Address}}/ " } }""");

        var result = await harness.RunAsync(harness.WriteLocalRun());

        Assert.Equal((1, ""), (result.ExitCode, result.StandardOutput));
        Assert.Equal(("POST", "/api/CreateMissionConversation"), (Assert.Single(stub.Requests).Method, stub.Requests[0].PathAndQuery));
        Assert.Empty(harness.Proxy.Attempts);
    }

    [Fact]
    public async Task A_blank_api_endpoint_is_the_hosted_default()
    {
        await using var harness = ForgeCliHarness.Start();
        harness.SignIn("https://example.invalid");
        harness.WriteConfig("""{ "api": { "endpoint": " " } }""");

        var result = await harness.RunAsync(harness.WriteLocalRun());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(new ProxyAttempt("CONNECT", "api.forge.katasec.com:443"), harness.Proxy.Attempts);
    }

    // forge run reaches the hosted conversations at the configured endpoint with the saved key.
    [Fact]
    public async Task Conversation_commands_go_to_the_configured_api_endpoint()
    {
        await using var harness = ForgeCliHarness.Start();
        var stub = await harness.StartStubAsync(_ => new StubResponse(500, "boom"));
        harness.SignIn("https://example.invalid");
        harness.WriteConfig($$"""{ "api": { "endpoint": "{{stub.Address}}" } }""");

        var result = await harness.RunAsync(harness.WriteLocalRun());

        Assert.Equal(1, result.ExitCode);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("POST", "/api/CreateMissionConversation", "Bearer fg_test_key"), (request.Method, request.PathAndQuery, request.Headers["Authorization"]));
        Assert.Empty(harness.Proxy.Attempts);
    }

    // oci.endpoint is the base a short mission selector resolves against; absent or blank means
    // ghcr.io/katasec. The pull is the run's first network call, seen as a CONNECT to the registry.
    [Theory]
    [InlineData("""{ "oci": { "endpoint": " registry.example.com/team " } }""", "registry.example.com:443")]
    [InlineData("{}", "ghcr.io:443")]
    [InlineData("""{ "oci": { "endpoint": " " } }""", "ghcr.io:443")]
    public async Task A_short_selector_is_pulled_from_the_configured_oci_endpoint(string config, string registry)
    {
        await using var harness = ForgeCliHarness.Start();
        harness.SignIn("https://example.invalid");
        harness.WriteConfig(config);

        var result = await harness.RunAsync("run", "ocr", "hello");

        Assert.Equal((1, ""), (result.ExitCode, result.StandardOutput));
        Assert.Equal(new ProxyAttempt("CONNECT", registry), harness.Proxy.Attempts[0]);
    }

    // Decision 8: on first use forge writes its defaults to ~/.forge/config.json and keeps what is
    // already there. Every command gets this; --help is the cheapest one that runs no network call.
    [Fact]
    public async Task A_missing_config_file_is_written_with_the_defaults()
    {
        await using var harness = ForgeCliHarness.Start();

        var result = await harness.RunAsync("--help");

        Assert.Equal(0, result.ExitCode);
        AssertDefaultProfileAndSettings(harness, """{ "api": { "endpoint": "https://api.forge.katasec.com" }, "oci": { "endpoint": "ghcr.io/katasec" } }""");
    }

    // A present value is never overwritten, even blank; a section in another case is the same
    // section; a section that is not an object is left alone.
    [Theory]
    [InlineData("""{ "other": "kept", "api": { "endpoint": "https://custom.example" } }""",
        """{ "other": "kept", "api": { "endpoint": "https://custom.example" }, "oci": { "endpoint": "ghcr.io/katasec" } }""")]
    [InlineData("""{ "Api": { "Endpoint": "https://custom.example" } }""",
        """{ "Api": { "Endpoint": "https://custom.example" }, "oci": { "endpoint": "ghcr.io/katasec" } }""")]
    [InlineData("""{ "api": { "endpoint": " " }, "oci": {} }""",
        """{ "api": { "endpoint": " " }, "oci": { "endpoint": "ghcr.io/katasec" } }""")]
    [InlineData("""{ "api": "text" }""",
        """{ "api": "text", "oci": { "endpoint": "ghcr.io/katasec" } }""")]
    [InlineData("""{"api":{"endpoint":"a"},"oci":{"endpoint":"b"}}""",
        """{"api":{"endpoint":"a"},"oci":{"endpoint":"b"}}""")]
    public async Task An_existing_config_file_keeps_its_settings_and_gains_the_missing_defaults(string before, string after)
    {
        await using var harness = ForgeCliHarness.Start();
        harness.WriteConfig(before);

        await harness.RunAsync("--help");

        AssertDefaultProfileAndSettings(harness, after);
    }

    // Nothing to add, or nothing that parses: the file is not rewritten.
    [Theory]
    [InlineData("""{"api":{"endpoint":"a"},"oci":{"endpoint":"b"},"localCli":{"provider":"codex","model":"gpt-6.3-astra"}}""")]
    [InlineData("""{"api":{"endpoint":"a"},"oci":{"endpoint":"b"},"localCli":{"provider":"codex"}}""")]
    [InlineData("""{"api":{"endpoint":"a"},"oci":{"endpoint":"b"},"localCli":null}""")]
    [InlineData("""{"api":{"endpoint":"a"},"oci":{"endpoint":"b"},"LocalCLI":{"provider":"hosted"}}""")]
    [InlineData("{ api: ")]
    public async Task A_complete_or_malformed_config_file_is_left_byte_for_byte(string contents)
    {
        await using var harness = ForgeCliHarness.Start();
        harness.WriteConfig(contents);

        await harness.RunAsync("--help");

        Assert.Equal(contents, File.ReadAllText(ConfigPath(harness)));
    }

    // forge needs its config file: when it cannot be written, forge stops before any command runs.
    [SkippableFact]
    [UnsupportedOSPlatform("windows")]
    public async Task An_unwritable_config_file_stops_forge_at_startup()
    {
        Skip.If(OperatingSystem.IsWindows(), "The read-only directory is POSIX file modes.");
        await using var harness = ForgeCliHarness.Start();
        var directory = Path.Combine(harness.Home, ".forge");
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var result = await harness.RunAsync("project", "create");

            Assert.Equal((1, ""), (result.ExitCode, result.StandardOutput));
            Assert.StartsWith($"error: Cannot update {ConfigPath(harness)}: ", result.StandardError.Trim());
            Assert.Single(result.StandardError.Trim().Split('\n'));
            Assert.Empty(harness.Proxy.Attempts);
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void AssertDefaultProfileAndSettings(ForgeCliHarness harness, string settings)
    {
        var expected = JsonNode.Parse(settings)!.AsObject();
        expected["localCli"] = JsonNode.Parse("""{"provider":"claude","model":"claude-opus-5-5"}""");
        var actual = JsonNode.Parse(File.ReadAllText(ConfigPath(harness)));
        Assert.True(JsonNode.DeepEquals(expected, actual), actual?.ToJsonString());
    }

    private static string ConfigPath(ForgeCliHarness harness) => Path.Combine(harness.Home, ".forge", "config.json");
}
