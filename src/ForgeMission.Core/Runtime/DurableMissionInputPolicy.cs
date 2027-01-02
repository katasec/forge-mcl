using ForgeMission.Core.Experts;
using ForgeMission.Parser;

namespace ForgeMission.Core.Runtime;

// One value-only input policy shared by package admission and root-tool replay.
public static class DurableMissionInputPolicy
{
    public static bool TryValidateInputNames(IReadOnlyCollection<string> requiredNames,
        IReadOnlyCollection<string> admittedNames,
        IReadOnlyCollection<string> suppliedNames, out string? reason)
    {
        reason = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in suppliedNames)
        {
            if (!IsValidInputName(name)
                || !seen.Add(name) || !admittedNames.Contains(name, StringComparer.Ordinal))
            {
                reason = $"Input name '{name}' is invalid, reserved, duplicated or undeclared.";
                return false;
            }
        }

        if (requiredNames.Any(parameter => !seen.Contains(parameter)))
        {
            reason = "All root mission parameters must be supplied explicitly.";
            return false;
        }

        return true;
    }

    internal static IReadOnlyList<string> AdmittedNames(
        Program ast, IReadOnlyDictionary<string, ExpertDefinition> experts, string rootName)
    {
        var root = ast.FindMission(rootName);
        return (root?.Params ?? []).Concat(ReachableSteps(ast, rootName)
                .Where(step => experts.ContainsKey(step.ExpertName))
                .SelectMany(step => (experts[step.ExpertName].InputKeys ?? []).Select(field => field.Key)))
            .Where(IsValidInputName)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    internal static IEnumerable<Step> ReachableSteps(Program ast, string rootName)
    {
        var missions = ast.Missions.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        return Visit(rootName);

        IEnumerable<Step> Visit(string name)
        {
            if (!visited.Add(name) || !missions.TryGetValue(name, out var mission)) yield break;
            foreach (var step in mission.Pipeline.Steps())
            {
                if (!missions.ContainsKey(step.ExpertName)) { yield return step; continue; }
                foreach (var child in Visit(step.ExpertName)) yield return child;
            }
        }
    }

    /// <summary>Checks identifier syntax and excludes names reserved by the runtime.</summary>
    public static bool IsValidInputName(string name) => IsIdentifier(name) && !ContextKeys.IsReserved(name);

    /// <summary>The input-name rule: an ASCII letter, then ASCII letters, digits or '_'. ForgeAPI
    /// applies the same rule to an upload's input name.</summary>
    public static bool IsIdentifier(string name) => !string.IsNullOrEmpty(name)
        && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
