using System.Buffers;
using System.Text.Json;

namespace ForgeMission.Core.Runtime;

/// <summary>Writes runtime field values without reflection-based serialization.</summary>
internal static class RuntimeJson
{
    public static ReadOnlyMemory<byte> WriteObject<T>(IEnumerable<KeyValuePair<string, T>> fields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        foreach (var (name, value) in fields)
        {
            writer.WritePropertyName(name);
            WriteValue(writer, value);
        }
        writer.WriteEndObject();
        writer.Flush();

        return buffer.WrittenMemory;
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.WriteNullValue(); break;
            case string text: writer.WriteStringValue(text); break;
            case bool boolean: writer.WriteBooleanValue(boolean); break;
            case int integer: writer.WriteNumberValue(integer); break;
            case long integer: writer.WriteNumberValue(integer); break;
            case double number: writer.WriteNumberValue(number); break;
            case float number: writer.WriteNumberValue(number); break;
            case JsonElement element: element.WriteTo(writer); break;
            default: throw new InvalidOperationException($"Cannot write JSON value of type '{value.GetType().Name}'.");
        }
    }
}
