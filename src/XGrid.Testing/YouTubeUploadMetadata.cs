using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>Upload-ready metadata generated beside the proof recordings.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class YouTubeUploadManifest
{
    /// <summary>Gets or sets the channel URL printed in every description.</summary>
    public string ChannelUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the playlist that receives the proof videos.</summary>
    public string PlaylistTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the playlist description.</summary>
    public string PlaylistDescription { get; set; } = string.Empty;

    /// <summary>Gets or sets the XGrid product version that produced the run.</summary>
    public string XGridVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the recorded videos in report order.</summary>
    public List<YouTubeUploadVideo> Videos { get; set; } = [];
}

/// <summary>One YouTube upload candidate with its generated title and description.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class YouTubeUploadVideo
{
    public string Slug { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Video { get; set; } = string.Empty;

    public string TitleName { get; set; } = string.Empty;

    public string Disc { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public uint TitleId { get; set; }

    public string Status { get; set; } = string.Empty;

    public bool Playable { get; set; }

    public string Core { get; set; } = string.Empty;

    public string CoreName { get; set; } = string.Empty;

    public string CoreExecutable { get; set; } = string.Empty;

    public string? CoreVersion { get; set; }

    public double Fps { get; set; }

    public double PresentedFps { get; set; }

    public string XGridVersion { get; set; } = string.Empty;

    public string Renderer { get; set; } = string.Empty;

    public string Resolution { get; set; } = string.Empty;

    [JsonPropertyName("youtubeUrl")]
    public string? YouTubeUrl { get; set; }
}

/// <summary>
/// Builds the YouTube channel playlist metadata and per-video descriptions from
/// the proof report: core, measured FPS, XGrid version, renderer and resolution.
/// </summary>
internal static class YouTubeUploadMetadata
{
    /// <summary>File name of the upload manifest written beside the proof table.</summary>
    public const string FileName = "youtube-metadata.json";

    /// <summary>Folder holding one plain-text description per recorded title.</summary>
    public const string DescriptionsDirectoryName = "youtube-descriptions";

    /// <summary>Channel URL included in video descriptions.</summary>
    public const string ChannelUrl = "https://www.youtube.com/@purelogiccode";

    /// <summary>Playlist name for the recorded proof videos.</summary>
    public const string PlaylistTitle = "XGrid";

    /// <summary>Playlist description.</summary>
    public const string PlaylistDescription =
        "Gameplay proof recordings of Xbox games running in XGrid, captured by the emulator core.";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Writes the upload manifest and per-video description text files.</summary>
    /// <param name="outputDirectory">Proof output folder.</param>
    /// <param name="report">Generated batch report.</param>
    public static void Write(string outputDirectory, TestBatchReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(report);
        YouTubeUploadManifest manifest = Build(report);
        TestReportStore.WriteAtomic(
            Path.Combine(outputDirectory, FileName),
            JsonSerializer.Serialize(manifest, WriteOptions) + Environment.NewLine);
        string descriptions = Path.Combine(outputDirectory, DescriptionsDirectoryName);
        _ = Directory.CreateDirectory(descriptions);
        foreach (YouTubeUploadVideo video in manifest.Videos)
        {
            TestReportStore.WriteAtomic(
                Path.Combine(descriptions, video.Slug + ".txt"),
                video.Description + Environment.NewLine);
        }
    }

    /// <summary>Builds the upload manifest from a batch report.</summary>
    /// <param name="report">Generated batch report.</param>
    /// <returns>The manifest.</returns>
    public static YouTubeUploadManifest Build(TestBatchReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string xgridVersion = !string.IsNullOrWhiteSpace(report.XGridVersion)
            ? report.XGridVersion.Trim()
            : typeof(YouTubeUploadMetadata).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        var manifest = new YouTubeUploadManifest
        {
            ChannelUrl = ChannelUrl,
            PlaylistTitle = PlaylistTitle,
            PlaylistDescription = PlaylistDescription,
            XGridVersion = xgridVersion,
        };
        foreach (TitleTestReport title in report.Titles)
        {
            (TestAttemptReport attempt, TestRecordingReport recording)? found = BestRecordedAttempt(title);
            if (found is null)
            {
                continue;
            }

            TestAttemptReport recordedAttempt = found.Value.attempt;
            TestRecordingReport recordingReport = found.Value.recording;
            string coreName = FormatCoreName(recordingReport);
            string coreLabel = FormatCoreLabel(recordingReport, coreName);
            string renderer = string.IsNullOrWhiteSpace(title.Renderer)
                ? report.ScenarioSettings.Renderer
                : title.Renderer;
            string render = FormatRender(title, renderer);
            string resolution = FormatResolution(recordedAttempt);
            string gameTitle = string.IsNullOrWhiteSpace(title.TitleName)
                ? Path.GetFileNameWithoutExtension(title.FileName)
                : title.TitleName.Trim();
            string uploadTitle = $"{gameTitle} - XGrid Gameplay Proof ({coreName})";
            if (uploadTitle.Length > 100)
            {
                uploadTitle = uploadTitle[..100].TrimEnd();
            }

            bool playable = title.Passed
                            && string.Equals(title.Status, "rendered", StringComparison.Ordinal)
                            && recordingReport.Verified
                            && recordingReport.Error is null;
            double measuredFps = recordingReport.MeasuredFps;
            string description = BuildDescription(
                xgridVersion,
                title,
                recordingReport,
                coreLabel,
                render,
                resolution,
                measuredFps,
                playable);
            manifest.Videos.Add(new YouTubeUploadVideo
            {
                Slug = title.Slug,
                Title = uploadTitle,
                Description = description,
                Video = recordingReport.Path,
                TitleName = gameTitle,
                Disc = title.Disc,
                FileName = title.FileName,
                TitleId = title.TitleId,
                Status = title.Status,
                Playable = playable,
                Core = coreLabel,
                CoreName = coreName,
                CoreExecutable = string.IsNullOrWhiteSpace(recordingReport.Core)
                    ? Path.GetFileName(recordingReport.CorePath)
                    : recordingReport.Core,
                CoreVersion = recordingReport.CoreVersion,
                Fps = measuredFps,
                PresentedFps = recordedAttempt.Fps,
                XGridVersion = xgridVersion,
                Renderer = renderer,
                Resolution = resolution,
                YouTubeUrl = string.IsNullOrWhiteSpace(title.YouTubeUrl) ? null : title.YouTubeUrl.Trim(),
            });
        }

        return manifest;
    }

    /// <summary>Formats the core slot name (<c>Core 1</c> or <c>Core 2</c>).</summary>
    /// <param name="recording">Recording metadata.</param>
    /// <returns>The core name.</returns>
    public static string FormatCoreName(TestRecordingReport recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return string.Equals(
            recording.CoreFlavor,
            XemuLaunchSettings.CoreFlavorXBased,
            StringComparison.OrdinalIgnoreCase)
            ? "Core 2"
            : "Core 1";
    }

    private static (TestAttemptReport Attempt, TestRecordingReport Recording)? BestRecordedAttempt(
        TitleTestReport title)
    {
        TestAttemptReport? verifiedAttempt = null;
        TestRecordingReport? verifiedRecording = null;
        TestAttemptReport? anyAttempt = null;
        TestRecordingReport? anyRecording = null;
        foreach (TestAttemptReport attempt in title.Attempts)
        {
            if (attempt.Recording is not { } recording)
            {
                continue;
            }

            anyAttempt = attempt;
            anyRecording = recording;
            if (recording.Verified && recording.Error is null)
            {
                verifiedAttempt = attempt;
                verifiedRecording = recording;
            }
        }

        return verifiedRecording is not null && verifiedAttempt is not null
            ? (verifiedAttempt, verifiedRecording)
            : anyRecording is not null && anyAttempt is not null
                ? (anyAttempt, anyRecording)
                : null;
    }

    private static string FormatCoreLabel(TestRecordingReport recording, string coreName)
    {
        string executable = string.IsNullOrWhiteSpace(recording.Core)
            ? Path.GetFileName(recording.CorePath)
            : recording.Core.Trim();
        string details = executable;
        if (!string.IsNullOrWhiteSpace(recording.CoreVersion))
        {
            bool core2 = string.Equals(
                coreName,
                "Core 2",
                StringComparison.Ordinal);
            details += $"{(details.Length > 0 ? ", " : string.Empty)}"
                       + (core2 ? "xbased " : "xemu ")
                       + recording.CoreVersion.Trim();
        }

        return details.Length == 0 ? coreName : $"{coreName} ({details})";
    }

    private static string FormatRender(TitleTestReport title, string renderer)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(renderer))
        {
            parts.Add(renderer.Trim());
        }

        if (title.SurfaceScale > 0)
        {
            parts.Add(title.SurfaceScale.ToString(CultureInfo.InvariantCulture) + "x scale");
        }

        if (!string.IsNullOrWhiteSpace(title.Filtering))
        {
            parts.Add(title.Filtering.Trim() + " filtering");
        }

        if (!string.IsNullOrWhiteSpace(title.PresentationFilter))
        {
            parts.Add(title.PresentationFilter.Trim() + " presentation");
        }

        return parts.Count == 0 ? "unknown" : string.Join(", ", parts);
    }

    private static string FormatResolution(TestAttemptReport attempt)
    {
        TestCaptureReport? capture = attempt.Captures.FirstOrDefault(static item =>
                                        string.Equals(item.Status, "rendered", StringComparison.Ordinal)
                                        && item.Width > 0
                                        && item.Height > 0)
                                    ?? attempt.Captures.FirstOrDefault(static item =>
                                        item.Width > 0 && item.Height > 0);
        return capture is null
            ? "unknown"
            : capture.Width!.Value.ToString(CultureInfo.InvariantCulture)
              + "x"
              + capture.Height!.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildDescription(
        string xgridVersion,
        TitleTestReport title,
        TestRecordingReport recording,
        string coreLabel,
        string render,
        string resolution,
        double measuredFps,
        bool playable)
    {
        string gameTitle = string.IsNullOrWhiteSpace(title.TitleName)
            ? Path.GetFileNameWithoutExtension(title.FileName)
            : title.TitleName.Trim();
        var builder = new StringBuilder();
        builder.AppendLine(gameTitle + " - XGrid Xbox gameplay proof.");
        builder.AppendLine();
        builder.AppendLine("Used core: " + coreLabel);
        builder.AppendLine(
            "Measured FPS: " + measuredFps.ToString("0.0", CultureInfo.InvariantCulture) + " fps");
        builder.AppendLine("XGrid version: " + xgridVersion);
        builder.AppendLine("Video render: " + render);
        builder.AppendLine("Resolution: " + resolution);
        builder.AppendLine();
        builder.AppendLine("Disc: " + title.FileName);
        builder.AppendLine(
            "Title ID: "
            + (title.TitleId == 0
                ? "-"
                : "0x" + TestReportStore.FormatTitleId(title.TitleId)));
        builder.AppendLine(
            "Recording: " + recording.DurationSeconds.ToString("0.0", CultureInfo.InvariantCulture)
            + " s, " + recording.Fps.ToString(CultureInfo.InvariantCulture)
            + " fps target, " + recording.Encoder);
        builder.AppendLine("Result: " + (playable ? "Playable" : title.Status));
        builder.AppendLine();
        builder.AppendLine("XGrid channel: " + ChannelUrl);
        return builder.ToString().TrimEnd();
    }
}
