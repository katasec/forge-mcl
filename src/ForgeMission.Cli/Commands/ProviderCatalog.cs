namespace ForgeMission.Cli.Commands;

// The provider catalog surfaced by `forge provider list` / `forge provider scaffold`: the known
// provider names, the fields each needs, a one-line note, and a ready-to-paste forge.toml block.
internal sealed record ProviderCatalogEntry(
    string Name,
    string RequiredFields,
    string Notes,
    string ScaffoldBlock);

internal static class ProviderCatalog
{
    // Listing order is the order `forge provider list` prints.
    public static IReadOnlyList<ProviderCatalogEntry> Entries { get; } =
    [
        new ProviderCatalogEntry(
            "openai",
            "apiKey, model",
            "Default OpenAI endpoint",
            """
            [providers.default]
            provider = "openai"
            model    = "gpt-4o-mini"         # or: gpt-4o, gpt-4-turbo
            apiKey   = env("MCL_API_KEY")     # set MCL_API_KEY before running
            # endpoint = "..."               # optional — omit for default OpenAI endpoint
            """),
        new ProviderCatalogEntry(
            "anthropic",
            "apiKey, model",
            "Anthropic (Claude models)",
            """
            [providers.default]
            provider = "anthropic"
            model    = "claude-sonnet-4-6"   # or: claude-opus-4-8, claude-haiku-4-5-20251001
            apiKey   = env("ANTHROPIC_API_KEY")
            """),
        new ProviderCatalogEntry(
            "azure",
            "apiKey, model, endpoint",
            "Azure OpenAI Service",
            """
            [providers.default]
            provider = "azure"
            model    = "gpt-4o"
            apiKey   = env("AZURE_OPENAI_API_KEY")
            endpoint = "https://<your-resource>.openai.azure.com/openai/deployments/<deployment>/chat/completions?api-version=2024-02-01"
            """),
        new ProviderCatalogEntry(
            "ollama",
            "model",
            "Local Ollama (no apiKey required)",
            """
            [providers.default]
            provider = "ollama"
            model    = "llama3"              # any model pulled with 'ollama pull <name>'
            endpoint = "http://localhost:11434/v1"  # omit to use this default
            # no apiKey required for local Ollama
            """),
        new ProviderCatalogEntry(
            "cli",
            "cli, model",
            "Signed-in Claude Code or Codex for tool-free forge run",
            """
            [providers.default]
            provider = "cli"
            cli = "claude"
            model = "claude-opus-5-5"
            """),
        new ProviderCatalogEntry(
            "xai",
            "apiKey, model",
            "xAI (Grok models)",
            """
            [providers.default]
            provider = "xai"
            model    = "grok-4.5"
            apiKey   = env("XAI_API_KEY")     # xAI keys start with "xai-"
            # endpoint = "..."               # optional — omit for https://api.x.ai/v1
            """),
    ];

    public static ProviderCatalogEntry? Find(string name) =>
        Entries.FirstOrDefault(e => e.Name == name);
}
