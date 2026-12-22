using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace ForgeMission.Core.Runtime;

/// <summary>
/// The replay checkpoint (inner format 3). A resume runs the mission from the top: each step whose
/// key is in <see cref="Log"/> returns its recorded result instead of running, until the step at
/// <see cref="PausedKey"/> continues its tool turn.
/// </summary>
internal sealed record PipelineContinuationCheckpoint(
    int FormatVersion,
    string SessionId,
    string RootExecutionId,
    int ContinuationOrdinal,
    string RootMissionName,
    string RootDefinitionFingerprint,
    string RootToolScopeFingerprint,
    IReadOnlyList<PipelineToolDeclaration> ToolDeclarations,
    IReadOnlyList<string> MissionPath,
    string ExpertName,
    int Attempt,
    IReadOnlyList<ChatMessage> TurnMessages,
    IReadOnlyDictionary<string, string> RootInputs,
    IReadOnlyList<string> AdmittedInputNames,
    IReadOnlyList<PipelineStepLogEntry> Log,
    string PausedKey);

/// <summary>One completed step: its envelope and the context keys it wrote. Binding and environment
/// values are never here; they are re-derived on replay.</summary>
internal sealed record PipelineStepLogEntry(
    string Key,
    string Text,
    string Status,
    string? Reason,
    IReadOnlyDictionary<string, PipelineLoggedValue> Writes);

/// <summary>A step-written value, preserving its data type for replay.</summary>
internal sealed record PipelineLoggedValue(string? Text, double? Number, long? Integer = null,
    bool? Boolean = null, JsonElement? Json = null)
{
    public object ToContextValue()
    {
        if (Integer is { } integer) return integer;
        if (Number is { } number) return number;
        if (Boolean is { } boolean) return boolean;
        if (Json is { } json) return json;
        return Text ?? string.Empty;
    }

    public static PipelineLoggedValue? From(object value) => value switch
    {
        string text => new PipelineLoggedValue(text, null),
        double number => new PipelineLoggedValue(null, number),
        long integer => new PipelineLoggedValue(null, null, Integer: integer),
        bool boolean => new PipelineLoggedValue(null, null, Boolean: boolean),
        JsonElement json => new PipelineLoggedValue(null, null, Json: json),
        _ => null,
    };
}

internal sealed record ClientMessage(string Role, string Text);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ClientMessage[]))]
[JsonSerializable(typeof(PipelineContinuationCheckpoint))]
internal partial class PipelineContinuationJsonContext : JsonSerializerContext;
