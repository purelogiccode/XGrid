using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>
/// Writes the gameplay-proof title table and manages the optional YouTube link
/// mapping stored beside the report.
/// </summary>
internal static class ProofTable
{
    /// <summary>File name of the generated Markdown title table.</summary>
    public const string FileName = "proofs.md";

    /// <summary>File name of the optional slug/title-id to YouTube URL mapping.</summary>
    public const string YouTubeFileName = "youtube.json";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Returns whether a title has a finalized, verified video recording.</summary>
    public static bool HasVerifiedRecording(TitleTestReport title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return title.Attempts.Any(static attempt =>
            attempt.Recording is { Verified: true, Error: null });
    }

    private enum YouTubeMappingState
    {
        Missing,
        Loaded,
        Unreadable,
    }

    /// <summary>Loads the optional YouTube link mapping from the output folder.</summary>
    public static Dictionary<string, string> LoadYouTubeLinks(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        YouTubeMappingState state = TryLoadYouTubeLinks(outputDirectory, out Dictionary<string, string> links);
        if (state == YouTubeMappingState.Unreadable)
        {
            Log.Warning(
                "The YouTube link mapping could not be read: {Path}",
                Path.Combine(outputDirectory, YouTubeFileName));
        }

        return links;
    }

    /// <summary>
    /// Adds empty entries for newly recorded titles without overwriting links
    /// the user has already filled in.
    /// </summary>
    public static void UpdateYouTubeTemplate(string outputDirectory, IReadOnlyList<TitleTestReport> titles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(titles);
        string path = Path.Combine(outputDirectory, YouTubeFileName);
        YouTubeMappingState state = TryLoadYouTubeLinks(outputDirectory, out Dictionary<string, string> links);
        if (state == YouTubeMappingState.Unreadable)
        {
            Log.Warning("The YouTube link template was left unchanged because the existing mapping could not be read: {Path}", path);
            return;
        }

        bool changed = false;
        foreach (TitleTestReport title in titles)
        {
            if (!HasVerifiedRecording(title))
            {
                continue;
            }

            if (!links.ContainsKey(title.Slug))
            {
                links[title.Slug] = string.Empty;
                changed = true;
            }
        }

        if (!changed && state == YouTubeMappingState.Loaded)
        {
            return;
        }

        if (links.Count == 0)
        {
            return;
        }

        try
        {
            var ordered = new SortedDictionary<string, string>(links, StringComparer.OrdinalIgnoreCase);
            TestReportStore.WriteAtomic(
                path,
                JsonSerializer.Serialize(ordered, WriteOptions) + Environment.NewLine);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Warning(exception, "The YouTube link template could not be written: {Path}", path);
        }
    }

    /// <summary>Applies non-empty YouTube links from the mapping to report titles.</summary>
    public static void ApplyYouTubeLinks(TestBatchReport report, IReadOnlyDictionary<string, string> links)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(links);

        foreach (TitleTestReport title in report.Titles)
        {
            bool linked = TryFindLink(links, title, out string? link)
                          && !string.IsNullOrWhiteSpace(link);
            title.YouTubeUrl = linked ? link!.Trim() : null;
        }
    }

    /// <summary>Writes <c>proofs.md</c> into the output folder.</summary>
    public static void WriteMarkdown(string outputDirectory, TestBatchReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(report);
        TestReportStore.WriteAtomic(Path.Combine(outputDirectory, FileName), BuildMarkdown(report));
    }

    /// <summary>Builds the Markdown title table and its short legend.</summary>
    public static string BuildMarkdown(TestBatchReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var builder = new StringBuilder();
        builder.AppendLine("# Gameplay proof recordings");
        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture,
            $"Generated {report.GeneratedUtc} by `XGrid.Cli record` from `report.json`.");
        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture,
            $"**{report.Totals.Total} titles: {report.Totals.Passed} playable, "
            + $"{report.Totals.Failed} not playable, {report.Totals.Recorded} recorded.**");
        builder.AppendLine();
        builder.AppendLine(
            "`Playable` means the headless core session produced a verified recording and at least one "
            + "core screenshot showed the title rendered (not the boot animation, the dashboard or a black frame). "
            + "Watch the linked proof video before uploading; a logo, menu or FMV also counts as rendered.");
        builder.AppendLine();
        builder.AppendLine("| # | Title | Disc | Title ID | Result | Proof video | Duration | Encoder | Core | YouTube |");
        builder.AppendLine("|---:|---|---|---|---|---|---:|---|---|---|");
        int number = 0;
        foreach (TitleTestReport title in report.Titles)
        {
            number++;
            TestRecordingReport? recording = BestRecording(title);
            bool verified = recording is { Verified: true, Error: null };
            string displayName = string.IsNullOrWhiteSpace(title.TitleName) ? title.FileName : title.TitleName;
            string result = title.Passed && string.Equals(title.Status, "rendered", StringComparison.Ordinal)
                ? "Playable"
                : title.Status;
            string video = verified
                ? $"[{EscapeCell(Path.GetFileName(recording!.Path))}]({EscapeLink(recording.Path)})"
                : "-";
            string duration = verified
                ? recording!.DurationSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
                : "-";
            string encoder = verified ? EscapeCell(recording!.Encoder) : "-";
            string core = recording is null ? "-" : EscapeCell(FormatCore(recording));
            string youtube = string.IsNullOrWhiteSpace(title.YouTubeUrl)
                ? "-"
                : $"[Watch]({EscapeLink(title.YouTubeUrl)})";
            builder.Append("| ").Append(number.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(EscapeCell(displayName))
                .Append(" | ").Append(EscapeCell(title.FileName))
                .Append(" | ").Append(title.TitleId == 0 ? "-" : "0x" + TestReportStore.FormatTitleId(title.TitleId))
                .Append(" | ").Append(EscapeCell(result))
                .Append(" | ").Append(video)
                .Append(" | ").Append(duration)
                .Append(" | ").Append(encoder)
                .Append(" | ").Append(core)
                .Append(" | ").Append(youtube)
                .AppendLine(" |");
        }

        builder.AppendLine();
        builder.AppendLine(
            "Put uploaded YouTube URLs in `youtube.json` in the output folder (keyed by title slug, "
            + "title ID or disc file name) and run the same command again with `--resume` to refresh this table "
            + "without re-recording.");
        return builder.ToString();
    }

    private static YouTubeMappingState TryLoadYouTubeLinks(
        string outputDirectory,
        out Dictionary<string, string> links)
    {
        string path = Path.Combine(outputDirectory, YouTubeFileName);
        links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return YouTubeMappingState.Missing;
        }

        try
        {
            Dictionary<string, string>? loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(path),
                ReadOptions);
            if (loaded is null)
            {
                return YouTubeMappingState.Unreadable;
            }

            foreach ((string key, string? value) in loaded)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    links[key.Trim()] = value?.Trim() ?? string.Empty;
                }
            }

            return YouTubeMappingState.Loaded;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            return YouTubeMappingState.Unreadable;
        }
    }

    private static string FormatCore(TestRecordingReport recording)
    {
        string flavor = string.Equals(
            recording.CoreFlavor,
            XemuLaunchSettings.CoreFlavorXBased,
            StringComparison.OrdinalIgnoreCase)
            ? "Core2"
            : "Primary";
        string executable = string.IsNullOrWhiteSpace(recording.Core)
            ? Path.GetFileName(recording.CorePath)
            : recording.Core;
        return string.IsNullOrWhiteSpace(executable)
            ? flavor
            : flavor + " (" + executable + ")";
    }

    private static TestRecordingReport? BestRecording(TitleTestReport title)
    {
        TestRecordingReport? verified = null;
        TestRecordingReport? any = null;
        foreach (TestAttemptReport attempt in title.Attempts)
        {
            if (attempt.Recording is not { } recording)
            {
                continue;
            }

            any = recording;
            if (recording.Verified && recording.Error is null)
            {
                verified = recording;
            }
        }

        return verified ?? any;
    }

    private static bool TryFindLink(
        IReadOnlyDictionary<string, string> links,
        TitleTestReport title,
        out string? link)
    {
        if (links.TryGetValue(title.Slug, out link))
        {
            return true;
        }

        if (title.TitleId != 0)
        {
            string id = TestReportStore.FormatTitleId(title.TitleId);
            if (links.TryGetValue(id, out link) || links.TryGetValue("0x" + id, out link))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(title.FileName) && links.TryGetValue(title.FileName, out link))
        {
            return true;
        }

        link = null;
        return false;
    }

    private static string EscapeCell(string? text)
    {
        string value = (text ?? string.Empty).Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);
        return value.Trim();
    }

    private static string EscapeLink(string? text)
    {
        return (text ?? string.Empty)
            .Replace(" ", "%20", StringComparison.Ordinal)
            .Replace("(", "%28", StringComparison.Ordinal)
            .Replace(")", "%29", StringComparison.Ordinal);
    }
}
