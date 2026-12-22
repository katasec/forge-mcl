using System.Text.Json;
using System.Text.Json.Nodes;
using ForgeMission.Core.Resolution;

namespace ForgeMission.Cli.Services;

// First-use defaults in ~/.forge/config.json. Endpoints default individually, while the
// machine's localCli profile is a single choice and must never be filled in piecemeal.
internal static class ForgeSettings
{
    public static string DefaultPath { get; } = ForgeHome.ConfigPath;

    /// <summary>Adds missing defaults to the config file at <paramref name="path"/>,
    /// creating the file when absent. A present value, a section that is not an object and a file
    /// that does not parse are left alone (the host's JSON load reports the last). Stops forge with
    /// one error line when the file cannot be written: forge needs its config file.</summary>
    public static void WriteDefaults(string path)
    {
        try
        {
            if (WithDefaults(path) is { } config) Save(config, path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            CliDiagnostics.Die($"Cannot update {path}: {failure.Message}");
        }
    }

    /// <summary>The file's settings with the missing defaults added, or null when nothing changes.</summary>
    private static JsonObject? WithDefaults(string path)
    {
        var config = File.Exists(path) ? Parse(File.ReadAllText(path)) : new JsonObject();
        return config is not null && AddDefaults(config) ? config : null;
    }

    private static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool AddDefaults(JsonObject config)
    {
        var changed = AddEndpoint(config, "api", ForgeApiSettings.DefaultEndpoint);
        changed |= AddEndpoint(config, "oci", ForgeOciSettings.DefaultEndpoint);
        if (config.ContainsKey("localCli")) return changed;

        config["localCli"] = new JsonObject { ["provider"] = "claude", ["model"] = "claude-opus-5-5" };
        return true;
    }

    private static bool AddEndpoint(JsonObject config, string section, string endpoint)
    {
        if (!config.TryGetPropertyValue(section, out var node)) config[section] = node = new JsonObject();
        if (node is not JsonObject settings || settings.ContainsKey("endpoint")) return false;
        settings["endpoint"] = endpoint;
        return true;
    }

    /// <summary>Writes beside the file (same volume) and renames over it, so a failed write leaves
    /// the old file intact and no temp file behind.</summary>
    private static void Save(JsonObject config, string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            using (var stream = File.Create(temp))
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                config.WriteTo(writer);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

/// <summary>The config file's <c>api</c> section.</summary>
internal sealed class ForgeApiSettings
{
    internal const string Section = "Api";
    internal const string DefaultEndpoint = "https://api.forge.katasec.com";

    public string Endpoint { get; set; } = DefaultEndpoint;

    /// <summary>Trims whitespace and trailing slashes from the endpoint; blank means the default.</summary>
    public static void NormalizeEndpoint(ForgeApiSettings settings) =>
        settings.Endpoint = settings.Endpoint?.Trim().TrimEnd('/') is { Length: > 0 } endpoint
            ? endpoint
            : DefaultEndpoint;
}

/// <summary>The config file's <c>oci</c> section: the registry base a short mission selector
/// resolves against. A fully qualified reference names its own registry.</summary>
internal sealed class ForgeOciSettings
{
    internal const string Section = "Oci";
    internal const string DefaultEndpoint = "ghcr.io/katasec";

    public string Endpoint { get; set; } = DefaultEndpoint;

    /// <summary>Trims whitespace from the endpoint; blank means the default.</summary>
    public static void NormalizeEndpoint(ForgeOciSettings settings) =>
        settings.Endpoint = settings.Endpoint?.Trim() is { Length: > 0 } endpoint
            ? endpoint
            : DefaultEndpoint;
}
