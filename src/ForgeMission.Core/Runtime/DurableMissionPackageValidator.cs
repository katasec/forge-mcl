using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Manifest;
using ForgeMission.Core.Resolution;
using ForgeMission.Parser;
using MclProgram = ForgeMission.Parser.Program;

namespace ForgeMission.Core.Runtime;

/// <summary>The single pure constructor and validator for resolved durable mission content.</summary>
public static class DurableMissionPackageValidator
{
    public const int LegacyFormatVersion = 1;
    public const int NamedProviderSelectionsFormatVersion = 2;
    public const int CurrentFormatVersion = LegacyFormatVersion;
    public const int MaxPackageUtf8Bytes = 4 * 1024 * 1024;
    public const string DefaultProviderProfile = "default";

    public static bool TryCreate(string missionSource, IReadOnlyList<DurableResolvedExpertInput> resolvedExperts,
        IReadOnlyList<DurableMissionAssetInput> assets, out DurableMissionPackageInput? package, out string? reason) =>
        TryCreate(missionSource, resolvedExperts, assets, null, out package, out reason);

    public static bool TryCreate(string missionSource, IReadOnlyList<DurableResolvedExpertInput> resolvedExperts,
        IReadOnlyList<DurableMissionAssetInput> assets, IReadOnlyDictionary<string, ProviderProfile>? providers,
        out DurableMissionPackageInput? package, out string? reason)
    {
        package = null;
        reason = null;
        try
        {
            var ast = MclParser.Parse(missionSource);
            var root = ast.Missions.FirstOrDefault();
            if (root is null)
            {
                reason = "The durable package has no root mission.";
                return false;
            }

            var raw = new DurableMissionPackageInput(LegacyFormatVersion, "", missionSource, root.Name,
                root.Params.FirstOrDefault() ?? "", resolvedExperts, assets);
            if (!TryValidateShape(raw, out reason) || !TryValidateContent(raw, ast,
                providers ?? ReadOnlyDictionary<string, ProviderProfile>.Empty, out var validated, out reason))
                return false;

            raw = validated!.Input;
            raw = raw with { PackageHash = ComputeHash(raw) };
            if (!TryValidateBudget(raw, out reason)) return false;

            package = raw;
            return true;
        }
        catch (ParseException exception)
        {
            reason = $"The durable package could not be parsed: {exception.Message}";
            return false;
        }
    }

    public static bool TryValidate(DurableMissionPackageInput package,
        out ValidatedDurableMissionPackage? validated, out string? reason)
    {
        validated = null;
        if (!TryValidateShape(package, out reason)) return false;

        if (!string.Equals(package.PackageHash, ComputeHash(package), StringComparison.OrdinalIgnoreCase))
        {
            reason = "The durable package hash does not match its canonical content.";
            return false;
        }

        return TryValidateBudget(package, out reason) && TryValidateContent(package, null, null, out validated, out reason);
    }

    private static bool TryValidateContent(DurableMissionPackageInput package, MclProgram? ast,
        IReadOnlyDictionary<string, ProviderProfile>? providers, out ValidatedDurableMissionPackage? validated, out string? reason)
    {
        validated = null;
        reason = null;
        try
        {
            var experts = ParseExperts(package);
            ast ??= MclParser.Parse(package.MissionSource);
            MissionValidator.Validate(ast, experts, missionFilePath: "mission.mcl",
                expertMarkdownByName: package.ResolvedExperts.ToDictionary(e => e.Name, e => e.ExpertMarkdown, StringComparer.Ordinal));
            ValidateSemantics(package, ast);
            ValidateAssets(package, experts);
            var names = DurableMissionInputPolicy.AdmittedNames(ast, experts, package.RootMissionName);
            var llmSteps = DurableMissionInputPolicy.ReachableSteps(ast, package.RootMissionName)
                .Where(step => experts.TryGetValue(step.ExpertName, out var expert) && expert.Kind == ExpertKinds.Llm)
                .ToArray();
            var profiles = llmSteps.Select(step => step.Using ?? DefaultProviderProfile)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (providers is not null)
            {
                package = PinSelections(package, profiles, providers);
                if (!TryValidateShape(package, out reason)) return false;
            }
            validated = new(package, ast, experts, names, profiles)
            {
                SelectedProviders = BindSelections(package, profiles),
                HasReachableAgent = llmSteps.Any(step => experts[step.ExpertName].IsAgent),
            };
            return true;
        }
        catch (Exception exception) when (exception is ExpertLoadException or AggregateExpertLoadException
            or ParseException or InvalidOperationException or ArgumentException)
        {
            reason = $"The durable package is invalid: {exception.Message}";
            return false;
        }
    }

    private static DurableMissionPackageInput PinSelections(DurableMissionPackageInput package, string[] profiles,
        IReadOnlyDictionary<string, ProviderProfile> providers)
    {
        if (profiles.Length == 0) return package;

        var declared = new Dictionary<string, ProviderProfile>(providers, StringComparer.Ordinal);
        if (profiles is [var singleton])
            return declared.TryGetValue(singleton, out var profile)
                ? package with { Selection = ResolveProfile(singleton, profile) }
                : package;

        return package with
        {
            FormatVersion = NamedProviderSelectionsFormatVersion,
            ProviderSelections = profiles.Select(name => PinNamedSelection(name, declared.GetValueOrDefault(name))).ToArray(),
        };
    }

    private static DurableProviderSelection PinNamedSelection(string name, ProviderProfile? profile)
    {
        var selection = ResolveProfile(name, profile);
        if (!DurableModelSelection.IsClientProvider(selection.Provider))
            throw new InvalidOperationException($"Provider profile '{name}' must use a subscription CLI when multiple profiles are reachable.");
        return new(name, selection);
    }

    private static DurableModelSelection ResolveProfile(string name, ProviderProfile? profile)
    {
        if (profile is null)
            throw new InvalidOperationException($"Provider profile '{name}' is missing.");
        if (profile.CliError is { } error)
            throw new InvalidOperationException($"Provider profile '{name}': {error}.");
        if (DurableModelSelection.IsClientProvider(profile.Provider))
            throw new InvalidOperationException($"Provider profile '{name}' must specify provider = \"cli\" and a cli field.");
        return new(profile.Provider == "cli" ? profile.Cli + "-cli" : profile.Provider, profile.Model) { Effort = profile.Effort };
    }

    private static IReadOnlyDictionary<string, DurableModelSelection> BindSelections(DurableMissionPackageInput package, string[] profiles)
    {
        if (package.ProviderSelections is { } entries) return BindNamedSelections(entries, profiles);
        if (package.Selection is not { } selection) return ReadOnlyDictionary<string, DurableModelSelection>.Empty;
        if (profiles is not [var name])
            throw new InvalidOperationException("A durable model selection requires exactly one reachable LLM provider profile.");
        return new Dictionary<string, DurableModelSelection>(StringComparer.Ordinal) { [name] = selection }.AsReadOnly();
    }

    private static IReadOnlyDictionary<string, DurableModelSelection> BindNamedSelections(DurableProviderSelection[] entries, string[] profiles)
    {
        var selected = entries.ToDictionary(entry => entry.ProfileName, entry => entry.Selection, StringComparer.Ordinal);
        var missing = profiles.FirstOrDefault(name => !selected.ContainsKey(name));
        if (missing is not null)
            throw new InvalidOperationException($"Provider profile '{missing}' is missing a selection.");
        if (selected.Count != profiles.Length)
            throw new InvalidOperationException("Named provider selections include an unreachable profile.");
        return selected.AsReadOnly();
    }

    public static bool TryValidateInputNames(ValidatedDurableMissionPackage package,
        IReadOnlyCollection<string> names, out string? reason)
    {
        reason = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!DurableMissionInputPolicy.IsIdentifier(name) || ContextKeys.IsReserved(name)
                || !seen.Add(name) || !package.AdmittedInputNames.Contains(name, StringComparer.Ordinal))
            {
                reason = $"Input name '{name}' is invalid, reserved, duplicated or undeclared.";
                return false;
            }
        }

        var root = package.Ast.Missions.First();
        if (root.Params.Any(parameter => !seen.Contains(parameter)))
        {
            reason = "All root mission parameters must be supplied explicitly.";
            return false;
        }

        return true;
    }

    public static string ComputeHash(DurableMissionPackageInput package)
    {
        var canonical = new StringBuilder();
        Append(canonical, package.FormatVersion.ToString(CultureInfo.InvariantCulture));
        Append(canonical, package.MissionSource);
        Append(canonical, package.RootMissionName);
        Append(canonical, package.RootInputName);
        foreach (var expert in package.ResolvedExperts.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            Append(canonical, expert.Name);
            Append(canonical, expert.LockSource);
            Append(canonical, expert.LockPath);
            Append(canonical, expert.LockHash);
            Append(canonical, expert.ExpertMarkdown);
        }

        if (package.Assets is { Count: > 0 } assets)
        {
            Append(canonical, "assets");
            Append(canonical, assets.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var asset in assets.OrderBy(a => a.Path, StringComparer.Ordinal))
            {
                Append(canonical, asset.Path);
                Append(canonical, asset.ContentType);
                Append(canonical, asset.Bytes.Length.ToString(CultureInfo.InvariantCulture));
                Append(canonical, asset.Sha256.ToLowerInvariant());
            }
        }

        if (package.Selection is { } selection)
        {
            Append(canonical, "selection");
            AppendSelection(canonical, selection);
        }
        if (package.ProviderSelections is { } entries)
            AppendNamedSelections(canonical, entries);

        return Hash(Encoding.UTF8.GetBytes(canonical.ToString()));
    }

    private static void AppendNamedSelections(StringBuilder canonical, DurableProviderSelection[] entries)
    {
        Append(canonical, "providerSelections");
        Append(canonical, entries.Length.ToString(CultureInfo.InvariantCulture));
        foreach (var entry in entries.OrderBy(entry => entry.ProfileName, StringComparer.Ordinal))
        {
            Append(canonical, entry.ProfileName);
            AppendSelection(canonical, entry.Selection);
        }
    }

    private static void AppendSelection(StringBuilder canonical, DurableModelSelection selection)
    {
        Append(canonical, selection.Provider);
        Append(canonical, selection.Model);
    }

    private static bool TryValidateShape(DurableMissionPackageInput package, out string? reason)
    {
        reason = ValidShape(package) ? null : "The durable package shape is invalid.";
        return reason is null;
    }

    private static bool TryValidateBudget(DurableMissionPackageInput package, out string? reason)
    {
        var size = JsonSerializer.SerializeToUtf8Bytes(package, DurablePackageJsonContext.Default.DurableMissionPackageInput).Length;
        reason = size <= MaxPackageUtf8Bytes ? null : $"The serialized durable package exceeds {MaxPackageUtf8Bytes / (1024 * 1024)} MiB.";
        return reason is null;
    }

    private static bool ValidShape(DurableMissionPackageInput? package) => package is not null
        && !string.IsNullOrWhiteSpace(package.MissionSource)
        && !string.IsNullOrWhiteSpace(package.RootMissionName) && package.RootInputName is not null
        && package.PackageHash is not null && package.ResolvedExperts is not null
        && package.ResolvedExperts.All(ValidExpertShape) && (package.Assets ?? []).All(ValidAssetShape)
        && ValidProviderShape(package)
        && MinimumContentBytes(package) <= MaxPackageUtf8Bytes
        && (package.ProviderSelections is not { } entries ||
            entries.Select(entry => entry.ProfileName).Distinct(StringComparer.Ordinal).Count() == entries.Length);

    private static bool ValidProviderShape(DurableMissionPackageInput package) => package.FormatVersion switch
    {
        LegacyFormatVersion => package.ProviderSelections is null
            && (package.Selection is not { } selection || ValidSelection(selection)),
        NamedProviderSelectionsFormatVersion => package.Selection is null
            && package.ProviderSelections is { Length: >= 2 } entries && entries.All(ValidNamedSelection),
        _ => false,
    };

    private static bool ValidNamedSelection(DurableProviderSelection? entry) => entry is not null
        && DurableMissionInputPolicy.IsIdentifier(entry.ProfileName)
        && entry.Selection is { } selection && DurableModelSelection.IsClientProvider(selection.Provider) && ValidSelection(selection);

    private static bool ValidSelection(DurableModelSelection selection) =>
        DurableModelSelection.IsClientProvider(selection.Provider)
            ? ProviderProfile.ValidCliModel(selection.Model) && ProviderProfile.ValidCliEffort(selection.Effort)
            : selection.Effort is null && selection.Provider != "cli"
                && ValidModelToken(selection.Provider) && ValidModelToken(selection.Model);

    private static bool ValidModelToken(string? token) => !string.IsNullOrEmpty(token)
        && !token.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));

    private static bool ValidExpertShape(DurableResolvedExpertInput? expert) => expert is not null
        && !string.IsNullOrWhiteSpace(expert.Name) && !string.IsNullOrWhiteSpace(expert.LockSource)
        && !string.IsNullOrWhiteSpace(expert.LockPath) && expert.LockHash is not null && expert.ExpertMarkdown is not null;

    private static bool ValidAssetShape(DurableMissionAssetInput? asset) => asset is not null
        && asset.Path is not null && !string.IsNullOrWhiteSpace(asset.ContentType) && asset.Bytes is not null && asset.Sha256 is not null;

    // A cheap lower bound avoids allocating serialization buffers for already-oversized values.
    // The source-generated serialization above remains the authoritative JSON/base64 measurement.
    private static long MinimumContentBytes(DurableMissionPackageInput package) => (long)package.MissionSource.Length
        + package.RootMissionName.Length + package.RootInputName.Length + package.PackageHash.Length
        + (package.Selection?.Provider.Length ?? 0) + (package.Selection?.Model.Length ?? 0)
        + (package.ProviderSelections ?? []).Sum(entry => (long)entry.ProfileName.Length + entry.Selection.Provider.Length + entry.Selection.Model.Length)
        + package.ResolvedExperts.Sum(e => (long)e.Name.Length + e.LockSource.Length + e.LockPath.Length + e.LockHash.Length + e.ExpertMarkdown.Length)
        + (package.Assets ?? []).Sum(a => (long)a.Path.Length + a.ContentType.Length + a.Sha256.Length + a.Bytes.LongLength);

    private static Dictionary<string, ExpertDefinition> ParseExperts(DurableMissionPackageInput package)
    {
        var experts = new Dictionary<string, ExpertDefinition>(StringComparer.Ordinal);
        foreach (var entry in package.ResolvedExperts)
        {
            if (!IsHash(entry.LockHash, Encoding.UTF8.GetBytes(entry.ExpertMarkdown)))
                throw new InvalidOperationException("Resolved expert content hash does not match.");
            var expert = ExpertLoader.ParseContent($"experts/{entry.Name}/expert.md", entry.ExpertMarkdown);
            if (!DurableMissionInputPolicy.IsIdentifier(entry.Name) || expert.Name != entry.Name || !experts.TryAdd(entry.Name, expert))
                throw new InvalidOperationException("Resolved expert name is inconsistent or duplicated.");
        }
        return experts;
    }

    private static void ValidateSemantics(DurableMissionPackageInput package, MclProgram ast)
    {
        var missions = ast.Missions.ToArray();
        RequireRootMetadata(package, missions.FirstOrDefault());
        RejectEnvAndReservedBindings(ast, missions);
    }

    private static void RequireRootMetadata(DurableMissionPackageInput package, MissionDeclaration? root)
    {
        if (root is null || root.Name != package.RootMissionName || (root.Params.FirstOrDefault() ?? "") != package.RootInputName)
            throw new InvalidOperationException("Root metadata must select the first mission and its first parameter.");
    }

    private static void RejectEnvAndReservedBindings(MclProgram ast, MissionDeclaration[] missions)
    {
        if (ast.Bindings.Any(b => b.Value is EnvLetValue || ContextKeys.IsReserved(b.Name))
            || missions.SelectMany(m => m.Params).Any(ContextKeys.IsReserved)
            || missions.SelectMany(m => m.Pipeline.Steps()).SelectMany(s => s.Context)
                .Any(b => b.Value is EnvBindingValue || ContextKeys.IsReserved(b.Key)))
            throw new InvalidOperationException("Environment expressions and reserved authored bindings are not admitted.");
    }

    private static void ValidateAssets(DurableMissionPackageInput package, Dictionary<string, ExpertDefinition> experts)
    {
        var files = GetFixedAssetPaths(experts.Keys);
        var assets = package.Assets ?? [];
        foreach (var asset in assets)
            AdmitAsset(asset, files);
        RequireOnnxModelAssets(experts, assets);
    }

    /// <summary>Gets the package's own files and expert markdown paths, which no asset may collide with.</summary>
    public static HashSet<string> GetFixedAssetPaths(IEnumerable<string> expertNames)
    {
        var files = new HashSet<string>(["mission.mcl", "mcl.lock", ForgeTomlReader.FileName], StringComparer.OrdinalIgnoreCase);
        foreach (var name in expertNames)
            if (!files.Add($"experts/{name}/expert.md")) throw new InvalidOperationException("Expert paths collide.");
        return files;
    }

    private static void AdmitAsset(DurableMissionAssetInput asset, HashSet<string> files)
    {
        if (!IsCanonicalPath(asset.Path) || asset.Path.Split('/')[0].Equals("inputs", StringComparison.OrdinalIgnoreCase)
            || asset.Path.Split('/')[0].Equals("outputs", StringComparison.OrdinalIgnoreCase)
            || files.Any(path => Collides(path, asset.Path)) || !IsHash(asset.Sha256, asset.Bytes))
            throw new InvalidOperationException("Asset path, collision or content hash is invalid.");
        files.Add(asset.Path);
    }

    private static void RequireOnnxModelAssets(
        Dictionary<string, ExpertDefinition> experts, IReadOnlyList<DurableMissionAssetInput> assets)
    {
        foreach (var expert in experts.Values.Where(e => e.Kind == ExpertKinds.Onnx))
            if (!assets.Any(asset => asset.Path.Equals(ResolveModelPath(expert), StringComparison.Ordinal)))
                throw new InvalidOperationException($"ONNX model for '{expert.Name}' is not an admitted asset.");
    }

    private static string ResolveModelPath(ExpertDefinition expert)
    {
        var model = RequirePackageRelative(expert.Model);
        return NormalizeSegments(["experts", expert.Name], model.Split('/'));
    }

    private static string RequirePackageRelative(string? model) =>
        string.IsNullOrWhiteSpace(model) || model.StartsWith('/') || model.Contains('\\') || model.Contains(':')
            ? throw new InvalidOperationException("ONNX model must be package-relative.")
            : model;

    // Applies "." and ".." segments under the base; ".." past the package root is rejected.
    private static string NormalizeSegments(List<string> segments, string[] relative)
    {
        foreach (var segment in relative)
        {
            if (segment == ".") continue;
            if (segment != "..") { segments.Add(segment); continue; }
            if (segments.Count == 0) throw new InvalidOperationException("ONNX model escapes the package.");
            segments.RemoveAt(segments.Count - 1);
        }
        return string.Join('/', segments);
    }

    internal static bool IsCanonicalPath(string path) => !string.IsNullOrEmpty(path)
        && !path.Contains('\\') && !path.Contains(':') && !path.Any(char.IsControl)
        && path.Split('/').All(segment => segment.Length > 0 && segment is not ("." or ".."));
    private static bool Collides(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase)
        || left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase) || right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);
    private static void Append(StringBuilder target, string value) => target.Append(value.Length).Append(':').Append(value);
    private static string Hash(byte[] bytes) => "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool IsHash(string expected, byte[] bytes) => string.Equals(expected, Hash(bytes), StringComparison.OrdinalIgnoreCase);
}

public sealed record DurableResolvedExpertInput(string Name, string LockSource, string LockPath, string LockHash, string ExpertMarkdown);
/// <param name="Executable">Ignored; not part of the hash. Deleted in Core 0.1.10 once Katasec.Forge.Client stops passing it.</param>
public sealed record DurableMissionAssetInput(string Path, string ContentType, byte[] Bytes, string Sha256, bool Executable = false);
[method: JsonConstructor]
public sealed record DurableMissionPackageInput(int FormatVersion, string PackageHash, string MissionSource,
    string RootMissionName, string RootInputName, IReadOnlyList<DurableResolvedExpertInput> ResolvedExperts,
    IReadOnlyList<DurableMissionAssetInput>? Assets = null)
{
    public DurableModelSelection? Selection { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DurableProviderSelection[]? ProviderSelections { get; init; }
}

public sealed record DurableProviderSelection(string ProfileName, DurableModelSelection Selection);

public sealed record DurableModelSelection(string Provider, string Model)
{
    [JsonIgnore]
    public string? Effort { get; init; }

    public static bool IsClientProvider(string? provider) =>
        provider is ProviderProfile.Claude + "-cli" or ProviderProfile.Codex + "-cli";
}

public sealed record ValidatedDurableMissionPackage(DurableMissionPackageInput Input, MclProgram Ast,
    Dictionary<string, ExpertDefinition> Experts, IReadOnlyList<string> AdmittedInputNames, IReadOnlyList<string> ProviderProfileNames)
{
    public bool HasReachableAgent { get; internal init; }
    public IReadOnlyDictionary<string, DurableModelSelection> SelectedProviders { get; internal init; } =
        ReadOnlyDictionary<string, DurableModelSelection>.Empty;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DurableMissionPackageInput))]
internal partial class DurablePackageJsonContext : JsonSerializerContext;
