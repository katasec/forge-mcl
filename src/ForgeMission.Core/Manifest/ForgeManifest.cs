using ForgeMission.Core.Experts;

namespace ForgeMission.Core.Manifest;

public sealed class ForgeManifest
{
    public PackageConfig Package { get; init; } = new([]);
    // Expert name → OCI reference (e.g. "ghcr.io/katasec/forge-k8s-architect@0.1.0")
    // Only OCI experts are declared here. Local experts are resolved by name, no declaration needed.
    public IReadOnlyDictionary<string, string> Experts { get; init; }
        = new Dictionary<string, string>();

    // Profile name → provider config. "default" is always required when steps use an LLM.
    public IReadOnlyDictionary<string, ProviderProfile> Providers { get; init; }
        = new Dictionary<string, ProviderProfile>();

    // [execution] section — operator-level config for kind:exec experts.
    public ExecutionConfig Execution { get; init; } = new();

    // [capabilities.*] sections — package/catalog/runtime capability metadata.
    public CapabilityConfig Capabilities { get; init; } = new();
}

public sealed record PackageConfig(IReadOnlyList<string> Assets);

public sealed class ExecutionConfig
{
    // Execution backend for kind:exec experts. Only "process" is supported in the AOT CLI binary.
    public string Backend        { get; init; } = "process";

    // Default timeout for kind:exec experts. Overridden per-expert via the 'timeout' frontmatter field.
    public string DefaultTimeout { get; init; } = ExecTimeout.Default;
}

public sealed class ProviderProfile
{
    public string Provider  { get; init; } = "";
    public string Model     { get; init; } = "";
    public string? Cli      { get; init; }
    public string? Effort   { get; init; }
    public string? ApiKey   { get; init; }
    public string? Endpoint { get; init; }

    internal const string Claude = "claude";
    internal const string Codex = "codex";

    internal string? CliError => Provider switch
    {
        "cli" when Cli is not (Claude or Codex) => "cli must be either claude or codex",
        "cli" when ApiKey is not null || Endpoint is not null => "CLI profiles cannot specify apiKey or endpoint",
        "cli" when !ValidCliModel(Model) => "invalid CLI model identifier",
        _ when Effort is not null && (Provider != "cli" || Cli != Codex) => "the effort field requires provider = \"cli\" and cli = \"codex\"",
        "cli" when !ValidCliEffort(Effort) => "effort must be nonblank and contain no control characters",
        "cli" => null,
        _ when Cli is not null => "the cli field requires provider = \"cli\"",
        _ => null,
    };

    internal static bool ValidCliModel(string? model) => model is { Length: > 0 and <= 128 }
        && char.IsAsciiLetterOrDigit(model[0])
        && model.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    internal static bool ValidCliEffort(string? effort) => effort is null
        || (!string.IsNullOrWhiteSpace(effort) && !effort.Any(char.IsControl));
}

public sealed class CapabilityConfig
{
    public ArtifactCapabilities Artifacts { get; init; } = new();
}

public sealed class ArtifactCapabilities
{
    public IReadOnlyDictionary<string, ArtifactInputCapability> Inputs { get; init; }
        = new Dictionary<string, ArtifactInputCapability>();

    public IReadOnlyDictionary<string, ArtifactModeCapability> Modes { get; init; }
        = new Dictionary<string, ArtifactModeCapability>();
}

public sealed class ArtifactInputCapability
{
    public IReadOnlyList<string> ContentTypes { get; init; } = [];
    public int MaxSizeMb { get; init; }
}

public sealed class ArtifactModeCapability
{
    public string OutputContentType { get; init; } = "";
    public string OutputExtension   { get; init; } = "";
    public bool Default             { get; init; }
}
