using System.Text.Json;
using Microsoft.Extensions.AI;

namespace ForgeMission.Core.Runtime;

/// <summary>
/// Converts a provider-SDK FunctionCallContent to the closed PipelineToolCall shape — no
/// provider SDK object crosses into the trace. A small Utf8JsonWriter conversion keeps it
/// reflection-free for Native AOT.
/// </summary>
internal static class PipelineToolCallConversion
{
    public static PipelineToolCall From(FunctionCallContent call)
        => new(call.CallId, call.Name, ToolArgumentsToJsonElement(call.Arguments));

    private static JsonElement ToolArgumentsToJsonElement(IDictionary<string, object?>? arguments)
    {
        using var document = JsonDocument.Parse(RuntimeJson.WriteObject(arguments ?? new Dictionary<string, object?>()));
        return document.RootElement.Clone();
    }
}
