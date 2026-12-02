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
            events.Add(new CoreEvent(
                element.GetProperty("version").GetUInt32(),
                element.GetProperty("type").GetUInt32(),
                element.GetProperty("level").GetUInt32(),
                element.GetProperty("sequence").GetUInt32(),
                element.GetProperty("timestampMs").GetUInt64(),
                element.GetProperty("value").GetInt32(),
                element.TryGetProperty("code", out JsonElement code)
                    ? code.GetUInt32()
                    : 0,
                element.GetProperty("subsystem").GetString() ?? string.Empty,
                element.GetProperty("message").GetString() ?? string.Empty));
        }

        return events;
    }
}
