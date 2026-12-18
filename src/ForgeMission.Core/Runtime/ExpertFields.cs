using System.Globalization;
using System.Text;
using System.Text.Json;
using ForgeMission.Core.Experts;

namespace ForgeMission.Core.Runtime;

/// <summary>The typed data contract at an expert boundary.</summary>
internal static class ExpertFields
{
    public static bool IsKnownType(string type) =>
        SupportsNamedInput(type) || type?.ToLowerInvariant() is "object" or "array";

    public static bool SupportsNamedInput(string type) =>
        type?.ToLowerInvariant() is "string" or "bool" or "int" or "float";

    public static IReadOnlyDictionary<string, object> PrepareInputs(
        ExpertDefinition expert, Func<string, (object? Value, bool Named)> resolve)
    {
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, type) in expert.InputKeys ?? [])
        {
            if (expert.Kind == ExpertKinds.Exec && ContextKeys.IsRuntimeDirectory(name)) continue;
            var (value, named) = resolve(name);
            if (value is null)
                throw Error(expert, $"is missing input field '{name}'.");
            if (named && value is string text)
                value = ParseNamedInput(type, text);
            if (!Matches(type, value))
                throw Error(expert, $"input field '{name}' must be {type}.");
            inputs.Add(name, value);
        }

        return inputs;
    }

    public static StepEnvelope Publish(ExpertDefinition expert, StepEnvelope result, Dictionary<string, object> context)
    {
        if (expert.OutputKeys is not { } fields || result.Status == StepEnvelope.Fail) return result;

        var data = result.StructuredValues ?? Parse(expert, result.Text);
        var published = SelectOutput(expert, fields, data);
        foreach (var (name, value) in published)
            context[name] = value;

        return result with { Text = Encode(published), StructuredValues = null };
    }

    // Native adapters construct a typed object. Exec supplies the object from its one stdout parse.
    public static Dictionary<string, object> ReadObject(ExpertDefinition expert, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw Error(expert, "must emit a JSON object.");

        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
            if (!data.TryAdd(property.Name, ReadValue(property.Value)))
                throw Error(expert, $"emitted duplicate field '{property.Name}'.");

        return data;
    }

    public static string WriteInputs(ExpertDefinition expert, IReadOnlyDictionary<string, object> context)
    {
        var fields = (expert.InputKeys ?? []).Where(field => context.ContainsKey(field.Key))
            .Select(field => new KeyValuePair<string, object>(field.Key, context[field.Key]));
        return Encode(fields);
    }

    private static Dictionary<string, object> SelectOutput(
        ExpertDefinition expert, IReadOnlyList<KeyValuePair<string, string>> fields,
        IReadOnlyDictionary<string, object> data)
    {
        var output = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, type) in fields)
        {
            if (ContextKeys.IsReserved(name))
                throw Error(expert, $"cannot publish reserved field '{name}'.");
            if (!data.TryGetValue(name, out var value))
                throw Error(expert, $"is missing output field '{name}'.");
            if (!Matches(type, value))
                throw Error(expert, $"output field '{name}' must be {type}.");
            output.Add(name, value);
        }

        return output;
    }

    private static Dictionary<string, object> Parse(ExpertDefinition expert, string text)
    {
        using var document = ParseDocument(expert, text);
        return ReadObject(expert, document.RootElement);
    }

    public static JsonDocument ParseDocument(ExpertDefinition expert, string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException exception) { throw Error(expert, $"produced invalid JSON: {exception.Message}"); }
    }

    private static object ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString()!,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when element.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when element.TryGetDouble(out var number) => number,
        _ => element.Clone(),
    };

    private static object ParseNamedInput(string type, string value) => type switch
    {
        "int" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) => integer,
        "float" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
        "bool" when bool.TryParse(value, out var boolean) => boolean,
        _ => value,
    };

    private static bool Matches(string type, object value) => type.ToLowerInvariant() switch
    {
        "string" => value is string,
        "bool" => value is bool,
        "int" => value is long or int,
        "float" => value is int or long || value is double d && double.IsFinite(d) || value is float f && float.IsFinite(f),
        "object" => value is JsonElement { ValueKind: JsonValueKind.Object },
        "array" => value is JsonElement { ValueKind: JsonValueKind.Array },
        _ => false,
    };

    private static string Encode(IEnumerable<KeyValuePair<string, object>> fields) =>
        Encoding.UTF8.GetString(RuntimeJson.WriteObject(fields).Span);

    private static ExpertLoadException Error(ExpertDefinition expert, string message) =>
        new($"Expert '{expert.Name}' {message}");
}
