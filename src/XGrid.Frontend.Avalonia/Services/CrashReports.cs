using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// A crash report written by the native core. The dump itself stays local; the
/// summary and backtrace are safe to include in a text bug report.
/// </summary>
/// <param name="Path">The newest report path.</param>
/// <param name="Summary">One-paragraph crash summary.</param>
/// <param name="StackTrace">Native backtrace or minidump note.</param>
public sealed record CoreCrashDetails(string Path, string Summary, string StackTrace);

/// <summary>
/// Finds the crash reports the core writes when it dies. The core produces the
/// report itself, because only the crashing process can describe its own exit;
/// the shell only names the folder and points the user at the newest file.
/// </summary>
public static class CrashReports
{
    /// <summary>Gets the folder the core writes reports to.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <returns>The report folder path.</returns>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(dataDirectory, "xemu", "dumps");
    }

    /// <summary>
    /// Finds the newest dump or backtrace, optionally after a moment. The
    /// readable summary (JSON, then text) outranks a raw dump.
    /// </summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="since">Ignore reports written before this moment.</param>
    /// <returns>The report path, or null when nothing matches.</returns>
    public static string? Newest(string dataDirectory, DateTimeOffset? since = null)
    {
        string directory = Directory(dataDirectory);
        if (!System.IO.Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            string? newestBase = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string path in System.IO.Directory.EnumerateFiles(directory))
            {
                string extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is not (".json" or ".txt" or ".dmp"))
                {
                    continue;
                }

                DateTime written = File.GetLastWriteTimeUtc(path);
                if (since is { } threshold && written < threshold.UtcDateTime)
                {
                    continue;
                }

                if (newestBase is null || written > newestTime)
                {
                    newestTime = written;
                    newestBase = Path.Combine(
                        directory,
                        Path.GetFileNameWithoutExtension(path));
                }
            }

            if (newestBase is null)
            {
                return null;
            }

            foreach (string extension in new[] { ".json", ".txt", ".dmp" })
            {
                string candidate = newestBase + extension;
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the crash report folder");
            return null;
        }
    }

    /// <summary>
    /// Reads the newest core crash report and turns it into text the bug-report
    /// service can carry. A minidump is referenced by path only; its binary
    /// contents are never uploaded.
    /// </summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="since">Ignore reports written before this moment.</param>
    /// <returns>The parsed report, or null when none matches.</returns>
    public static CoreCrashDetails? ReadNewest(string dataDirectory, DateTimeOffset? since = null)
    {
        string? newest = Newest(dataDirectory, since);
        if (newest is null)
        {
            return null;
        }

        // The JSON and text summaries sit beside the minidump and are written
        // after it; prefer them for a readable report.
        string textPath = newest;
        if (newest.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase))
        {
            string? directory = Path.GetDirectoryName(newest);
            string basePath = Path.Combine(
                directory ?? string.Empty,
                Path.GetFileNameWithoutExtension(newest));
            if (File.Exists(basePath + ".json"))
            {
                textPath = basePath + ".json";
            }
            else if (File.Exists(basePath + ".txt"))
            {
                textPath = basePath + ".txt";
            }
        }

        if (textPath.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase))
        {
            // A dump with no readable companion stays local. Never decode the
            // binary minidump as text or forward it to the report service.
            return new CoreCrashDetails(
                newest,
                "Core crash report: " + newest,
                "A minidump was written; its contents stay on this machine.");
        }

        try
        {
            if (textPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return ReadJson(newest, textPath);
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or JsonException
                                                      or NotSupportedException)
                {
                    // The crash handler writes the text summary before the JSON.
                    // A truncated JSON must not hide the readable companion.
                    string companion = Path.ChangeExtension(textPath, ".txt");
                    if (File.Exists(companion))
                    {
                        try
                        {
                            return ReadText(newest, companion);
                        }
                        catch (Exception fallback) when (fallback is IOException
                                                             or UnauthorizedAccessException
                                                             or NotSupportedException)
                        {
                            Log.Debug(fallback, "Could not read the text companion of the crash report");
                        }
                    }

                    throw;
                }
            }

            return ReadText(newest, textPath);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the newest core crash report");
            return new CoreCrashDetails(
                newest,
                "Core crash report: " + newest,
                "The report could not be read: " + exception.Message);
        }
    }

    private static CoreCrashDetails ReadJson(string newest, string jsonPath)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        JsonElement root = document.RootElement;
        string message = GetString(root, "message");
        string exception = GetString(root, "exception");
        string address = GetString(root, "address");
        string dump = GetString(root, "dump");
        string signal = GetInteger(root, "signal");
        string pid = GetInteger(root, "pid");

        var summary = new StringBuilder();
        _ = summary.Append("Core crash: ");
        _ = summary.Append(message.Length > 0 ? message : "unexpected exit");
        if (exception.Length > 0)
        {
            _ = summary.Append("; exception ").Append(exception);
        }

        if (address.Length > 0)
        {
            _ = summary.Append(" at ").Append(address);
        }

        if (signal.Length > 0)
        {
            _ = summary.Append("; signal ").Append(signal);
        }

        if (pid.Length > 0)
        {
            _ = summary.Append("; pid ").Append(pid);
        }

        if (dump.Length > 0)
        {
            _ = summary.Append("; dump ").Append(dump).Append(" (local only)");
        }

        _ = summary.Append("; report ").Append(jsonPath);

        string companion = Path.ChangeExtension(jsonPath, ".txt");
        string stack = File.Exists(companion)
            ? File.ReadAllText(companion).Trim()
            : "No native backtrace was written for this report.";
        return new CoreCrashDetails(newest, summary.ToString(), stack);
    }

    private static CoreCrashDetails ReadText(string newest, string textPath)
    {
        string text = File.ReadAllText(textPath).Trim();
        string firstLine = text.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "Core crash";
        return new CoreCrashDetails(
            newest,
            "Core crash report: " + newest + " - " + firstLine,
            text);
    }

    private static string GetString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string GetInteger(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out JsonElement value)
               && value.TryGetInt64(out long number)
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;
    }
}
