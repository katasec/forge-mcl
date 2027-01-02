using ForgeMission.Core.Experts;

namespace ForgeMission.Core.Manifest;

// Minimal TOML reader for forge.toml — handles only the schema we need:
//   [section] and [section.name] headers
//   key = "string value"
//   key = env("VAR") or env("VAR", "default")
//   key = ["string", "array"], on one line or across several
//   key = 100
//   key = true
// No inline tables or general TOML semantics — TOML is a superset of what we parse.
public static class ForgeTomlReader
{
    public static readonly string FileName = "forge.toml";

    public static ForgeManifest? TryRead(string missionFilePath) => Read(missionFilePath, distributionOnly: false);

    public static ForgeManifest? TryReadDistribution(string missionFilePath) => Read(missionFilePath, distributionOnly: true);

    private static ForgeManifest? Read(string missionFilePath, bool distributionOnly)
    {
        var dir      = Path.GetDirectoryName(Path.GetFullPath(missionFilePath))!;
        var tomlPath = Path.Combine(dir, FileName);

        if (!File.Exists(tomlPath))
            return null;

        var lines = File.ReadAllLines(tomlPath);
        return Parse(lines, tomlPath, distributionOnly);
    }

    private static ForgeManifest Parse(string[] lines, string path, bool distributionOnly)
    {
        var rows = ReadRows(lines, path, distributionOnly);
        return new ForgeManifest
        {
            Experts = rows.Experts,
            Providers = BuildProviders(rows.Profiles, distributionOnly, path),
            Execution = BuildExecution(rows.Execution, path),
            Capabilities = new CapabilityConfig { Artifacts = BuildArtifactCapabilities(rows.Inputs, rows.Modes, path) },
            Package = new PackageConfig(rows.Assets ?? []) { HasExplicitAssets = rows.Assets is not null },
        };
    }

    private static ManifestRows ReadRows(string[] lines, string path, bool distributionOnly)
    {
        var rows = new ManifestRows();
        var section = new ManifestSection("");
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Split('#')[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                section = ReadSection(line, rows, distributionOnly, index + 1, path);
                continue;
            }
            if (distributionOnly && section.Name is not ("experts" or "package") && section.Profile is null) continue;
            if (ReadAssignment(line, lines, ref index, section, distributionOnly, path) is { } assignment)
                AddRow(rows, section, assignment.Key, assignment.Value, index + 1, path);
        }
        return rows;
    }

    private static ManifestSection ReadSection(string line, ManifestRows rows, bool distributionOnly, int number, string path)
    {
        if (!line.EndsWith(']')) throw new ForgeTomlException($"Line {number}: malformed section header", path);
        var header = line[1..^1].Trim();
        if (header.StartsWith("providers.", StringComparison.Ordinal))
        {
            var name = SectionName(header, "providers.", "provider", number, path);
            var profile = new ProviderSection(name);
            rows.Profiles.Add(profile);
            return new("providers", Profile: profile);
        }
        if (distributionOnly) return new(header);
        if (header.StartsWith("capabilities.artifacts.inputs.", StringComparison.Ordinal))
        {
            var name = SectionName(header, "capabilities.artifacts.inputs.", "artifact input", number, path);
            rows.Inputs[name] = new(StringComparer.Ordinal);
            return new("artifactInput", name);
        }
        if (header.StartsWith("capabilities.artifacts.modes.", StringComparison.Ordinal))
        {
            var name = SectionName(header, "capabilities.artifacts.modes.", "artifact mode", number, path);
            rows.Modes[name] = new(StringComparer.Ordinal);
            return new("artifactMode", name);
        }
        return new(header);
    }

    private static string SectionName(string header, string prefix, string kind, int number, string path)
    {
        var name = header[prefix.Length..].Trim();
        if (name.Length == 0) throw new ForgeTomlException($"Line {number}: empty {kind} name", path);
        return name;
    }

    private static (string Key, TomlValue Value)? ReadAssignment(string line, string[] lines, ref int index,
        ManifestSection section, bool distributionOnly, string path)
    {
        var equals = line.IndexOf('=');
        if (equals <= 0) throw new ForgeTomlException($"Line {index + 1}: expected key = value", path);
        var key = line[..equals].Trim();
        var raw = line[(equals + 1)..].Trim();
        // A CLI selector can follow a credential. Check the whole profile before resolving any values.
        if (section.Profile is { } profile)
        {
            profile.Fields.Add(new(key, raw, index + 1));
            return null;
        }
        if (raw.StartsWith('[') && !raw.EndsWith(']')) raw = ReadMultilineArray(raw, lines, ref index, path);
        if ((distributionOnly || section.Name == "package") && raw.StartsWith("env(", StringComparison.Ordinal))
            throw new ForgeTomlException($"Line {index + 1}: distribution metadata must be literal", path);
        return (key, ResolveValue(raw, index + 1, path));
    }

    private static TomlValue ResolveHostedModel(string raw, int lineNum, string path)
    {
        var parts = ReadEnvArguments(raw, lineNum, path);
        if (parts.Length != 2 || parts[0].Trim() != "\"MCL_MODEL\"" || !IsLiteralString(parts[1].Trim()))
            throw new ForgeTomlException($"Line {lineNum}: hosted model expressions require env(\"MCL_MODEL\", \"literal fallback\")", path);
        return ResolveEnvValue(parts);
    }

    private static bool IsLiteralString(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"'
        && !value.AsSpan(1, value.Length - 2).Contains('"');

    private static void AddRow(ManifestRows rows, ManifestSection section, string key, TomlValue value, int number, string path)
    {
        switch (section.Name)
        {
            case "experts": rows.Experts[key] = value.AsString(number, path); break;
            case "package":
                if (key != "assets") throw new ForgeTomlException($"[package] unknown field \"{key}\"", path);
                rows.Assets = value.AsStringArray("[package].assets", path);
                break;
            case "execution":
                if (key is not ("backend" or "defaultTimeout")) throw new ForgeTomlException($"[execution] unknown field \"{key}\"", path);
                rows.Execution[key] = value.AsString(number, path);
                break;
            case "artifactInput" when section.Key is not null:
                AddKnownArtifactField(rows.Inputs[section.Key], key, value, number, path, ["content_types", "max_size_mb"]);
                break;
            case "artifactMode" when section.Key is not null:
                AddKnownArtifactField(rows.Modes[section.Key], key, value, number, path, ["output_content_type", "output_extension", "default"]);
                break;
        }
    }

    private static Dictionary<string, ProviderProfile> BuildProviders(List<ProviderSection> profiles, bool distributionOnly, string path)
    {
        var providers = new Dictionary<string, ProviderProfile>(StringComparer.Ordinal);
        foreach (var sections in profiles.GroupBy(p => p.Name))
        {
            var name = sections.Key;
            if (sections.Count() > 1 && sections.Any(p => p.HasCliSelector))
                throw new ForgeTomlException($"[providers.{name}] duplicate CLI profile", path);

            var rows = ResolveProviderFields(sections.Last(), distributionOnly, path);
            if (distributionOnly && rows.Count == 0) continue;
            AssertField(rows, "provider", $"[providers.{name}]", path);
            AssertField(rows, "model", $"[providers.{name}]", path);
            var knownProviders = new[] { "openai", "anthropic", "azure", "ollama", "xai", "cli" };
            if (!knownProviders.Contains(rows["provider"]))
                throw new ForgeTomlException($"[providers.{name}] provider \"{rows["provider"]}\" is not recognised. Known providers: {string.Join(", ", knownProviders)}", path);
            var profile = new ProviderProfile
            {
                Provider = rows["provider"],
                Model = rows["model"],
                Cli = rows.GetValueOrDefault("cli"),
                Effort = rows.GetValueOrDefault("effort"),
                ApiKey = rows.GetValueOrDefault("apiKey"),
                Endpoint = rows.GetValueOrDefault("endpoint"),
            };
            if (profile.CliError is { } error)
                throw new ForgeTomlException($"[providers.{name}] {error}", path);
            providers[name] = profile;
        }
        return providers;
    }

    private static Dictionary<string, string> ResolveProviderFields(ProviderSection section, bool distributionOnly, string path)
    {
        var isCli = section.HasCliSelector;
        string[] allowed = isCli ? ["provider", "model", "cli", "effort"] : ["provider", "model", "apiKey", "endpoint"];
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, raw, line) in section.Fields)
        {
            if (distributionOnly && !isCli && key is not ("provider" or "model")) continue;
            if (!allowed.Contains(key))
                throw new ForgeTomlException($"[providers.{section.Name}] unknown field \"{key}\"", path);
            if (isCli && rows.ContainsKey(key))
                throw new ForgeTomlException($"Line {line}: duplicate CLI field \"{key}\"", path);
            if ((isCli || distributionOnly && key == "provider") && !IsLiteralString(raw))
                throw new ForgeTomlException($"Line {line}: field \"{key}\" must be literal", path);
            var value = distributionOnly && key == "model" && raw.StartsWith("env(", StringComparison.Ordinal)
                ? ResolveHostedModel(raw, line, path) : ResolveValue(raw, line, path);
            rows[key] = value.AsString(line, path);
        }
        return rows;
    }

    private static ExecutionConfig BuildExecution(Dictionary<string, string> rows, string path)
    {
        if (rows.TryGetValue("backend", out var backend) && backend != "process")
            throw new ForgeTomlException($"[execution] backend \"{backend}\" is not recognised. Known backends: process", path);
        var defaultTimeout = rows.GetValueOrDefault("defaultTimeout", ExecTimeout.Default);
        if (!ExecTimeout.TryParse(defaultTimeout, out _))
            throw new ForgeTomlException($"[execution] defaultTimeout \"{defaultTimeout}\" is not a valid timeout. Use <int>s or <int>m, e.g. \"30s\" or \"2m\"", path);
        return new ExecutionConfig { Backend = rows.GetValueOrDefault("backend", "process"), DefaultTimeout = defaultTimeout };
    }

    private sealed record ManifestSection(string Name, string? Key = null, ProviderSection? Profile = null);
    private sealed record ProviderField(string Key, string Raw, int Line);
    private sealed record ProviderSection(string Name)
    {
        internal List<ProviderField> Fields { get; } = [];
        internal bool HasCliSelector => Fields.Any(f => f.Key == "cli" || f is { Key: "provider", Raw: "\"cli\"" });
    }
    private sealed class ManifestRows
    {
        internal Dictionary<string, string> Experts { get; } = new(StringComparer.Ordinal);
        internal List<ProviderSection> Profiles { get; } = [];
        internal Dictionary<string, string> Execution { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Dictionary<string, TomlValue>> Inputs { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Dictionary<string, TomlValue>> Modes { get; } = new(StringComparer.Ordinal);
        internal IReadOnlyList<string>? Assets { get; set; }
    }
    // Parses "string value", env("VAR") or env("VAR", "default"), strips surrounding quotes.
    private static TomlValue ResolveValue(string raw, int lineNum, string path)
    {
        if (raw.StartsWith("env(", StringComparison.Ordinal))
            return ResolveEnvValue(ReadEnvArguments(raw, lineNum, path));

        if (raw.StartsWith('"') && raw.EndsWith('"') && raw.Length >= 2)
            return TomlValue.String(raw[1..^1]);

        if (raw.StartsWith('[') && raw.EndsWith(']'))
            return TomlValue.StringArray(ParseStringArray(raw, lineNum, path));

        if (int.TryParse(raw, out var i))
            return TomlValue.Int(i);

        if (raw is "true" or "false")
            return TomlValue.Bool(raw == "true");

        throw new ForgeTomlException(
            $"Line {lineNum}: value must be a quoted string, env() call, string array, integer, or boolean", path);
    }

    private static string[] ReadEnvArguments(string raw, int lineNum, string path)
    {
        if (!raw.EndsWith(')'))
            throw new ForgeTomlException($"Line {lineNum}: malformed env() call", path);

        return SplitArgs(raw[4..^1]);
    }

    // env("VAR") or env("VAR", "default"): the variable's value, else the default, else empty.
    private static TomlValue ResolveEnvValue(string[] parts)
    {
        var varName = parts[0].Trim().Trim('"');
        var def     = parts.Length > 1 ? parts[1].Trim().Trim('"') : null;

        return TomlValue.String(Environment.GetEnvironmentVariable(varName) ?? def ?? string.Empty);
    }

    private static ArtifactCapabilities BuildArtifactCapabilities(
        Dictionary<string, Dictionary<string, TomlValue>> inputRows,
        Dictionary<string, Dictionary<string, TomlValue>> modeRows,
        string path)
    {
        var inputs = new Dictionary<string, ArtifactInputCapability>(StringComparer.Ordinal);
        foreach (var (name, rows) in inputRows)
        {
            Require(rows, "content_types", $"[capabilities.artifacts.inputs.{name}]", path);
            Require(rows, "max_size_mb", $"[capabilities.artifacts.inputs.{name}]", path);

            inputs[name] = new ArtifactInputCapability
            {
                ContentTypes = rows["content_types"].AsStringArray($"[capabilities.artifacts.inputs.{name}].content_types", path),
                MaxSizeMb = rows["max_size_mb"].AsInt($"[capabilities.artifacts.inputs.{name}].max_size_mb", path),
            };
        }

        var modes = new Dictionary<string, ArtifactModeCapability>(StringComparer.Ordinal);
        foreach (var (name, rows) in modeRows)
        {
            Require(rows, "output_content_type", $"[capabilities.artifacts.modes.{name}]", path);
            Require(rows, "output_extension", $"[capabilities.artifacts.modes.{name}]", path);

            modes[name] = new ArtifactModeCapability
            {
                OutputContentType = rows["output_content_type"].AsString($"[capabilities.artifacts.modes.{name}].output_content_type", path),
                OutputExtension = rows["output_extension"].AsString($"[capabilities.artifacts.modes.{name}].output_extension", path),
                Default = rows.TryGetValue("default", out var d)
                    && d.AsBool($"[capabilities.artifacts.modes.{name}].default", path),
            };
        }

        return new ArtifactCapabilities { Inputs = inputs, Modes = modes };
    }

    private static void AddKnownArtifactField(
        Dictionary<string, TomlValue> rows,
        string key,
        TomlValue value,
        int lineNum,
        string path,
        string[] known)
    {
        if (!known.Contains(key))
            throw new ForgeTomlException($"Line {lineNum}: unknown artifact capability field \"{key}\"", path);
        rows[key] = value;
    }

    private static string ReadMultilineArray(string firstLine, string[] lines, ref int index, string path)
    {
        var parts = new List<string> { firstLine };
        while (++index < lines.Length)
        {
            var line = lines[index].Split('#')[0].Trim();
            parts.Add(line);
            if (line.EndsWith(']')) return string.Join(" ", parts);
        }

        throw new ForgeTomlException("Unterminated array value", path);
    }

    private static string[] ParseStringArray(string raw, int lineNum, string path)
    {
        var inner = raw[1..^1].Trim();
        if (inner.Length == 0) return [];

        var values = SplitArgs(inner)
            .Select(v => v.Trim().TrimEnd(',').Trim())
            .Where(v => v.Length > 0)
            .Select(v =>
            {
                if (!v.StartsWith('"') || !v.EndsWith('"') || v.Length < 2)
                    throw new ForgeTomlException($"Line {lineNum}: array values must be quoted strings", path);
                return v[1..^1];
            })
            .ToArray();
        return values;
    }

    private static string[] SplitArgs(string s)
    {
        var results = new List<string>();
        var depth   = 0;
        var start   = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') depth = 1 - depth;
            if (s[i] == ',' && depth == 0)
            {
                results.Add(s[start..i]);
                start = i + 1;
            }
        }
        results.Add(s[start..]);
        return [.. results];
    }

    private static void AssertField(Dictionary<string, string> rows, string key, string context, string path)
    {
        if (!rows.ContainsKey(key) || rows[key].Length == 0)
            throw new ForgeTomlException($"{context} missing required field \"{key}\"", path);
    }

    private static void Require(Dictionary<string, TomlValue> rows, string key, string context, string path)
    {
        if (!rows.ContainsKey(key))
            throw new ForgeTomlException($"{context} missing required field \"{key}\"", path);
    }

    private readonly record struct TomlValue(
        string? StringValue,
        string[]? StringArrayValue,
        int? IntValue,
        bool? BoolValue)
    {
        public static TomlValue String(string value) => new(value, null, null, null);
        public static TomlValue StringArray(string[] value) => new(null, value, null, null);
        public static TomlValue Int(int value) => new(null, null, value, null);
        public static TomlValue Bool(bool value) => new(null, null, null, value);

        public string AsString(int lineNum, string path) =>
            StringValue ?? throw new ForgeTomlException($"Line {lineNum}: value must be a quoted string or env() call", path);

        public string AsString(string context, string path) =>
            StringValue ?? throw new ForgeTomlException($"{context} must be a quoted string", path);

        public string[] AsStringArray(string context, string path) =>
            StringArrayValue ?? throw new ForgeTomlException($"{context} must be a string array", path);

        public int AsInt(string context, string path) =>
            IntValue ?? throw new ForgeTomlException($"{context} must be an integer", path);

        public bool AsBool(string context, string path) =>
            BoolValue ?? throw new ForgeTomlException($"{context} must be a boolean", path);
    }
}
