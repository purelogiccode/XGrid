using System;
using System.Collections.Generic;
using System.Text.Json;

namespace XGrid.Core.Xemu;

/// <summary>
/// Decodes the `EVENTS` control-channel payload. The core writes a JSON array
/// of fixed-field objects; the shell keeps the same order and types.
/// </summary>
internal static class CoreEventJson
{
    /// <summary>Parses one JSON array of events.</summary>
    /// <param name="json">UTF-8 JSON text.</param>
    /// <returns>The events in wire order.</returns>
    /// <exception cref="JsonException">The payload is not an event array.</exception>
    public static IReadOnlyList<CoreEvent> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        using JsonDocument document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The core event payload is not an array.");
        }

        var events = new List<CoreEvent>();
        foreach (JsonElement element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("The core event payload contains a non-object entry.");
            }

            events.Add(new CoreEvent(
                ReadRequiredUInt32(element, "version"),
                ReadRequiredUInt32(element, "type"),
                ReadRequiredUInt32(element, "level"),
                ReadRequiredUInt32(element, "sequence"),
                ReadRequiredUInt64(element, "timestampMs"),
                ReadRequiredInt32(element, "value"),
                element.TryGetProperty("code", out JsonElement code)
                    && code.TryGetUInt32(out uint codeValue)
                    ? codeValue
                    : 0,
                ReadString(element, "subsystem"),
                ReadString(element, "message")));
        }

        return events;
    }

    private static uint ReadRequiredUInt32(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value)
            || !value.TryGetUInt32(out uint number))
        {
            throw new JsonException($"The core event payload has no valid '{name}'.");
        }

        return number;
    }

    private static ulong ReadRequiredUInt64(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value)
            || !value.TryGetUInt64(out ulong number))
        {
            throw new JsonException($"The core event payload has no valid '{name}'.");
        }

        return number;
    }

    private static int ReadRequiredInt32(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value)
            || !value.TryGetInt32(out int number))
        {
            throw new JsonException($"The core event payload has no valid '{name}'.");
        }

        return number;
    }

    private static string ReadString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }
}
