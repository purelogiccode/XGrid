using System;
using System.Collections.Generic;
using System.Text.Json;

namespace XGrid.Core.Xemu;

/// <summary>One recent structured event returned by the core diagnostics command.</summary>
/// <param name="Level">Core event level: 0 info, 1 warning, 2 error.</param>
/// <param name="Code">Stable core event code.</param>
/// <param name="Subsystem">Short subsystem name.</param>
/// <param name="Message">Human-readable message.</param>
public sealed record CoreDiagnosticsEvent(uint Level, uint Code, string Subsystem, string Message);

/// <summary>
/// The core's diagnostic snapshot: build identity, host and renderer details,
/// recent structured events and the newest crash-report path. The shell uses it
/// to enrich bug reports without parsing arbitrary stderr.
/// </summary>
public sealed record CoreDiagnostics(
    string CoreVersion,
    string CoreCommit,
    string CoreDate,
    string Os,
    string Cpu,
    string Renderer,
    string GraphicsBackend,
    string GraphicsVendor,
    string GraphicsDevice,
    string GraphicsVersion,
    string CrashReport,
    IReadOnlyList<CoreDiagnosticsEvent> Events)
{
    /// <summary>Parses the JSON returned by the core's <c>DIAGNOSTICS</c> command.</summary>
    /// <param name="json">Diagnostics JSON.</param>
    /// <returns>The parsed snapshot.</returns>
    /// <exception cref="JsonException">The payload is not a valid diagnostics object.</exception>
    public static CoreDiagnostics Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The core diagnostics payload is not an object.");
        }

        string version = GetString(root, "coreVersion");
        string commit = GetString(root, "coreCommit");
        string date = GetString(root, "coreDate");
        if (version.Length == 0 && commit.Length == 0)
        {
            throw new JsonException("The core diagnostics payload has no build identity.");
        }

        _ = root.TryGetProperty("graphics", out JsonElement graphics);
        var events = new List<CoreDiagnosticsEvent>();
        if (root.TryGetProperty("events", out JsonElement entries) &&
            entries.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                events.Add(new CoreDiagnosticsEvent(
                    GetUInt32(entry, "level"),
                    GetUInt32(entry, "code"),
                    GetString(entry, "subsystem"),
                    GetString(entry, "message")));
            }
        }

        return new CoreDiagnostics(
            version,
            commit,
            date,
            GetString(root, "os"),
            GetString(root, "cpu"),
            GetString(root, "renderer"),
            GetString(graphics, "backend"),
            GetString(graphics, "vendor"),
            GetString(graphics, "device"),
            GetString(graphics, "version"),
            GetString(root, "crashReport"),
            events);
    }

    /// <summary>Formats the identity and graphics lines used in a bug report.</summary>
    /// <returns>A compact multi-line summary.</returns>
    public string ToReportText(bool includeCrashReport = true)
    {
        var lines = new List<string>
        {
            "Core version: " + CoreVersion,
            "Core commit: " + CoreCommit,
            "Core date: " + CoreDate,
            "OS: " + Os,
            "CPU: " + Cpu,
            "Renderer: " + Renderer,
        };
        if (GraphicsBackend.Length > 0)
        {
            lines.Add(
                "Graphics: " + GraphicsBackend
                + (GraphicsDevice.Length > 0 ? " " + GraphicsDevice : string.Empty)
                + (GraphicsVendor.Length > 0 ? " vendor " + GraphicsVendor : string.Empty)
                + (GraphicsVersion.Length > 0 ? " driver " + GraphicsVersion : string.Empty));
        }

        if (includeCrashReport && CrashReport.Length > 0)
        {
            lines.Add("Crash report: " + CrashReport);
        }

        foreach (CoreDiagnosticsEvent entry in Events)
        {
            lines.Add(
                "[" + entry.Level + "] " + entry.Subsystem + ": " + entry.Message);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string GetString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static uint GetUInt32(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out JsonElement value)
               && value.TryGetUInt32(out uint number)
            ? number
            : 0;
    }
}
