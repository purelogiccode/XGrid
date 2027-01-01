using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XGrid.Testing;

[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class TestCaptureReport
{
    public int Attempt { get; set; }

    public string Label { get; set; } = string.Empty;

    public double? AtSeconds { get; set; }

    public long? AtGuestFrame { get; set; }

    /// <summary>Report-relative path with forward slashes when a PNG exists.</summary>
    public string Path { get; set; } = string.Empty;

    public bool Captured { get; set; }

    public string? Error { get; set; }

    public string Status { get; set; } = "no-capture";

    public int? Width { get; set; }

    public int? Height { get; set; }

    public double? AverageLuma { get; set; }

    public double? BrightFraction { get; set; }

    public double? GreenFraction { get; set; }

    public int? MaximumLuma { get; set; }

    public string? Hash { get; set; }

    public bool? Boot { get; set; }

    public bool? Dashboard { get; set; }

    public bool? Valid { get; set; }

    [JsonIgnore]
    public ulong HashValue { get; set; }
}

[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class TestRecordingReport
{
    /// <summary>Gets or sets the report-relative video path with forward slashes.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the container extension (<c>mp4</c> or <c>avi</c>).</summary>
    public string Format { get; set; } = string.Empty;

    /// <summary>Gets or sets the encoder preference requested by the scenario.</summary>
    public string EncoderPreference { get; set; } = string.Empty;

    /// <summary>Gets or sets the encoder the core reported as active.</summary>
    public string Encoder { get; set; } = "none";

    /// <summary>Gets or sets the core executable file name that wrote the recording.</summary>
    public string Core { get; set; } = string.Empty;

    /// <summary>Gets or sets the core flavor (<c>xgrid</c> primary or <c>xbased</c> Core2).</summary>
    public string CoreFlavor { get; set; } = string.Empty;

    /// <summary>Gets or sets the full core executable path.</summary>
    public string CorePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the core version from its manifest, or null when unknown.</summary>
    public string? CoreVersion { get; set; }

    public int Fps { get; set; }

    public int Quality { get; set; }

    public bool Started { get; set; }

    public bool Finalized { get; set; }

    public bool Verified { get; set; }

    public double StartedAtSeconds { get; set; }

    public double DurationSeconds { get; set; }

    public ulong MeasuredGuestFrames { get; set; }

    public double MeasuredFps { get; set; }

    public long Bytes { get; set; }

    public string? Error { get; set; }
}

[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class TestAttemptReport
{
    public int Attempt { get; set; }

    public string Kind { get; set; } = "primary";

    public bool Completed { get; set; }

    public bool Faulted { get; set; }

    public bool Canceled { get; set; }

    public string Stop { get; set; } = string.Empty;

    public int ExitCode { get; set; }

    public double Seconds { get; set; }

    public double FirstFrameSeconds { get; set; }

    public long Frames { get; set; }

    public ulong? GuestFrames { get; set; }

    public double Fps { get; set; }

    public uint? TitleId { get; set; }

    public uint? DrawCalls { get; set; }

    public uint? VramMb { get; set; }

    public int CapturesExpected { get; set; }

    public int CapturesCaptured { get; set; }

    public int PressesSent { get; set; }

    public string? Error { get; set; }

    public string? Log { get; set; }

    public TestRecordingReport? Recording { get; set; }

    public List<TestCaptureReport> Captures { get; set; } = [];
}

[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class TitleTestReport
{
    public string Slug { get; set; } = string.Empty;

    public string Disc { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public uint TitleId { get; set; }

    public string TitleName { get; set; } = string.Empty;

    public string? ProbeError { get; set; }

    public string Status { get; set; } = "pending";

    public bool Passed { get; set; }

    public string? Error { get; set; }

    public string Renderer { get; set; } = string.Empty;

    public int SurfaceScale { get; set; }

    public string Filtering { get; set; } = string.Empty;

    public string PresentationFilter { get; set; } = string.Empty;

    [JsonPropertyName("youtubeUrl")]
    public string? YouTubeUrl { get; set; }

    public double Seconds { get; set; }

    public List<TestAttemptReport> Attempts { get; set; } = [];
}

[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class DashboardBaselineCapture
{
    public string Label { get; set; } = string.Empty;

    public double? AtSeconds { get; set; }

    public long? AtGuestFrame { get; set; }

    public string Path { get; set; } = string.Empty;

    public string Hash { get; set; } = string.Empty;

    public int Width { get; set; }

    public int Height { get; set; }

    public double AverageLuma { get; set; }

    public double BrightFraction { get; set; }

    public double GreenFraction { get; set; }

    public int MaximumLuma { get; set; }

    public bool Boot { get; set; }

    public bool Valid { get; set; }

    [JsonIgnore]
    public ulong HashValue { get; set; }
}

internal sealed class DashboardBaselineReport
{
    public string Status { get; set; } = "skipped";

    public string? Error { get; set; }

    public string Signature { get; set; } = string.Empty;

    public string? Log { get; set; }

    public List<DashboardBaselineCapture> Captures { get; set; } = [];
}

internal sealed class BatchTotals
{
    public int Total { get; set; }

    public int Passed { get; set; }

    public int Failed { get; set; }

    public int Rendered { get; set; }

    public int NoRender { get; set; }

    public int Recorded { get; set; }
}

internal sealed class TestBatchReport
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string GeneratedUtc { get; set; } = string.Empty;

    public string XGridVersion { get; set; } = string.Empty;

    public string Core { get; set; } = string.Empty;

    public string? CoreVersion { get; set; }

    public string? CoreBuild { get; set; }

    public string Scenario { get; set; } = string.Empty;

    public string ScenarioDescription { get; set; } = string.Empty;

    public TestScenario ScenarioSettings { get; set; } = new();

    public bool Canceled { get; set; }

    public bool StoppedEarly { get; set; }

    public DashboardBaselineReport Dashboard { get; set; } = new();

    public BatchTotals Totals { get; set; } = new();

    public List<TitleTestReport> Titles { get; set; } = [];
}

internal static class TestReportStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string ToJson(TestBatchReport report)
    {
        return JsonSerializer.Serialize(report, JsonOptions) + Environment.NewLine;
    }

    public static TestBatchReport? TryLoad(string path)
    {
        if (!System.IO.File.Exists(path))
        {
            return null;
        }

        try
        {
            TestBatchReport? report = JsonSerializer.Deserialize<TestBatchReport>(
                System.IO.File.ReadAllText(path),
                ReadOptions);
            if (report is null || report.SchemaVersion != TestBatchReport.CurrentSchemaVersion)
            {
                return null;
            }

            if (IsNull(report.Dashboard)
                || IsNull(report.Dashboard.Captures)
                || IsNull(report.Titles))
            {
                return null;
            }

            foreach (TitleTestReport title in report.Titles)
            {
                if (IsNull(title)
                    || string.IsNullOrWhiteSpace(title.Slug)
                    || IsNull(title.Attempts))
                {
                    return null;
                }

                foreach (TestAttemptReport attempt in title.Attempts)
                {
                    if (IsNull(attempt) || IsNull(attempt.Captures))
                    {
                        return null;
                    }

                    foreach (TestCaptureReport capture in attempt.Captures)
                    {
                        if (IsNull(capture))
                        {
                            return null;
                        }

                        capture.HashValue = ParseHash(capture.Hash);
                    }
                }
            }

            foreach (DashboardBaselineCapture capture in report.Dashboard.Captures)
            {
                if (IsNull(capture))
                {
                    return null;
                }

                capture.HashValue = ParseHash(capture.Hash);
            }

            return report;
        }
        catch (Exception exception) when (exception is System.IO.IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException
                                              or NullReferenceException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsNull<T>(T? value)
        where T : class
    {
        return value is null;
    }

    public static void WriteJson(string path, TestBatchReport report)
    {
        WriteAtomic(path, ToJson(report));
    }

    public static void WriteAtomic(string path, string text)
    {
        string? directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = System.IO.Directory.CreateDirectory(directory);
        }

        string temporary = path + ".tmp";
        System.IO.File.WriteAllText(temporary, text);
        System.IO.File.Move(temporary, path, overwrite: true);
    }

    public static string FormatTitleId(uint titleId)
    {
        return titleId == 0
            ? "--------"
            : titleId.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static ulong ParseHash(string? hash)
    {
        return !string.IsNullOrWhiteSpace(hash)
               && ulong.TryParse(hash, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value)
            ? value
            : 0;
    }
}
