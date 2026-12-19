using System.Text.Json;
using ForgeMission.Core.Runtime;

namespace ForgeMission.Cli.Commands;

/// <summary>Resolves a local mission's required skills before opening its hosted conversation.</summary>
internal static class RunSkills
{
    private const string DescriptorPath = "forge.skills.json";
    private static readonly string[] InstallRoots = [".agents", ".codex", ".claude"];

    internal static async Task<IReadOnlyList<RunInputs.Input>> BindAsync(
        DurableMissionPackageInput package, string selector,
        IReadOnlyList<RunInputs.Input> inputs, CancellationToken ct)
    {
        var descriptor = package.Assets?.SingleOrDefault(asset => asset.Path == DescriptorPath);
        if (descriptor is null) return inputs;
        RequireLocalMission(selector);

        var requirements = ReadRequirements(descriptor.Bytes);
        RequireUnclaimedInputs(requirements, inputs, package.RootInputName);
        var values = new List<RunInputs.Input>(inputs);
        foreach (var requirement in requirements)
            values.Add(new(requirement.Input, await ReadSkillAsync(requirement.Name, ct), null));
        return values;
    }

    private static void RequireLocalMission(string selector)
    {
        if (selector.EndsWith(".mcl", StringComparison.OrdinalIgnoreCase) && File.Exists(selector))
            return;

        throw Invalid("run a local .mcl file to use installed skills.");
    }

    private static IReadOnlyList<Requirement> ReadRequirements(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw Invalid("expected a JSON array of skill requirements.");
            return document.RootElement.EnumerateArray().Select(ReadRequirement).ToArray();
        }
        catch (JsonException exception)
        {
            throw Invalid($"invalid JSON. {exception.Message}");
        }
    }

    private static Requirement ReadRequirement(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object
            || entry.EnumerateObject().Any(property => property.Name is not ("name" or "input")))
            throw Invalid("expected a requirement object with 'name' and 'input'.");

        var name = ReadString(entry, "name");
        if (!IsSkillSlug(name))
            throw Invalid($"invalid installed skill name '{name}'. Use a lowercase slug.");
        var input = ReadString(entry, "input");
        if (!DurableMissionInputPolicy.IsIdentifier(input))
            throw Invalid($"skill '{name}' has an invalid named input '{input}'.");

        return new(name, input);
    }

    private static string ReadString(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw Invalid($"'{property}' must be a string.");

    private static bool IsSkillSlug(string name) =>
        name.Length > 0 && name[0] != '-' && name[^1] != '-'
        && name.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-');

    private static void RequireUnclaimedInputs(
        IReadOnlyList<Requirement> requirements, IReadOnlyList<RunInputs.Input> inputs, string rootInput)
    {
        var names = inputs.Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        names.Add(rootInput);
        foreach (var requirement in requirements)
            if (!names.Add(requirement.Input))
                throw Invalid($"required skill '{requirement.Name}' owns input '{requirement.Input}', which is already supplied.");
    }

    private static async Task<string> ReadSkillAsync(string name, CancellationToken ct)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home))
            throw new InvalidOperationException($"Cannot locate the home directory for required skill '{name}'.");

        foreach (var root in InstallRoots)
        {
            var path = Path.Combine(home, root, "skills", name, "SKILL.md");
            if (File.Exists(path))
                return await RunInputs.ReadRequiredTextAsync(path, $"required skill '{name}'", ct);
        }

        throw new ArgumentException($"Required skill '{name}' is not installed. Install it before running this mission.");
    }

    private static ArgumentException Invalid(string message) => new($"{DescriptorPath}: {message}");

    private sealed record Requirement(string Name, string Input);
}
