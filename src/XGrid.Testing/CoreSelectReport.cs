using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XGrid.Testing;

/// <summary>One screenshot captured during a core-selection measurement.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class CoreSelectCaptureReport
{
    public string Label { get; set; } = string.Empty;

    public double AtSeconds { get; set; }

    /// <summary>Report-relative path with forward slashes when a PNG exists.</summary>
    public string Path { get; set; } = string.Empty;

    public bool Captured { get; set; }

    public string Status { get; set; } = "no-capture";

    public bool Valid { get; set; }

    public double? AverageLuma { get; set; }

    public double? BrightFraction { get; set; }

    public int? MaximumLuma { get; set; }

    public string? Error { get; set; }
}

/// <summary>One core's headless measurement for one title.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class CoreSelectRunReport
{
    /// <summary>Core id: <c>xgrid</c> (primary) or <c>xbased</c> (Core2).</summary>
    public string Core { get; set; } = string.Empty;

    public string CorePath { get; set; } = string.Empty;

    public string? CoreVersion { get; set; }

    public string? CoreBuild { get; set; }

    /// <summary>Gets or sets a value indicating whether this run can be chosen as the winner.</summary>
    public bool Valid { get; set; }

    /// <summary>Outcome key: <c>valid</c> or the failure/render status.</summary>
    public string Status { get; set; } = "pending";

    public bool Completed { get; set; }

    public bool Faulted { get; set; }

    public bool Canceled { get; set; }

    public string Stop { get; set; } = string.Empty;

    public int ExitCode { get; set; }

    public string? Error { get; set; }

    /// <summary>Total wall-clock time for the run in seconds.</summary>
    public double Seconds { get; set; }

    public double FirstFrameSeconds { get; set; }

    /// <summary>Presented frames counted during the measured window.</summary>
    public long PresentedFrames { get; set; }

    /// <summary>Presented frames counted since the core started.</summary>
    public long PresentedFramesTotal { get; set; }

    /// <summary>Guest flips completed during the measured window.</summary>
    public ulong GuestFrames { get; set; }

    /// <summary>Guest flips completed since the core started.</summary>
    public ulong GuestFramesTotal { get; set; }

    public double GuestFps { get; set; }

    public double PresentedFps { get; set; }

    public uint? OnePercentLowFps { get; set; }

    public double? FrameTimeP50Ms { get; set; }

    public double? FrameTimeP95Ms { get; set; }

    public double? FrameTimeP99Ms { get; set; }

    /// <summary>Present-late events counted during the measured window (diagnostic only).</summary>
    public uint? PresentLateCount { get; set; }

    public double? PresentLateMaxMs { get; set; }

    /// <summary>Intervals in the core's rolling presented-frame cadence window.</summary>
    public uint? PresentedSamples { get; set; }

    public double? PresentedP50Ms { get; set; }

    public double? PresentedP95Ms { get; set; }

    public double? PresentedP99Ms { get; set; }

    public double? PresentedMaxMs { get; set; }

    public double? PresentedMeanMs { get; set; }

    /// <summary>Cadence hitch ratio: the p99 presented-frame interval divided by p50 minus one.</summary>
    public double HitchRatio { get; set; }

    /// <summary>Guest FPS divided by one plus the cadence hitch ratio.</summary>
    public double Score { get; set; }

    public bool RenderValid { get; set; }

    public string RenderStatus { get; set; } = "no-capture";

    public List<CoreSelectCaptureReport> Captures { get; set; } = [];
}

/// <summary>One title's comparison and the applied override result.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class CoreSelectTitleReport
{
    public string Slug { get; set; } = string.Empty;

    public string Disc { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public uint TitleId { get; set; }

    public string TitleName { get; set; } = string.Empty;

    public string? ProbeError { get; set; }

    /// <summary>Override key: <c>title:XXXXXXXX</c>, or the absolute image path when no title id is known.</summary>
    public string OverrideKey { get; set; } = string.Empty;

    /// <summary>Winner key: <c>primary</c>, <c>secondary</c> or <c>unresolved</c>.</summary>
    public string Status { get; set; } = "pending";

    /// <summary>Winning core id: <c>xgrid</c> or <c>xbased</c>, or empty when unresolved.</summary>
    public string WinnerCore { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string? Error { get; set; }

    public double Seconds { get; set; }

    public CoreSelectRunReport? Primary { get; set; }

    public CoreSelectRunReport? Secondary { get; set; }

    /// <summary>Apply result: <c>not-requested</c>, <c>applied</c>, <c>unchanged</c>, <c>kept-existing</c>, <c>skipped</c> or <c>error</c>.</summary>
    public string ApplyStatus { get; set; } = "not-requested";

    public string? PreviousCore { get; set; }

    public string? ApplyError { get; set; }
}

/// <summary>Batch counters for one core-selection report.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class CoreSelectTotals
{
    public int Total { get; set; }

    public int PrimaryWins { get; set; }

    public int SecondaryWins { get; set; }

    public int Unresolved { get; set; }

    public int Applied { get; set; }

    public int KeptExisting { get; set; }

    public int ApplyErrors { get; set; }
}

/// <summary>Aggregate JSON report for one core-selection batch.</summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are serialized and deserialized by System.Text.Json.")]
internal sealed class CoreSelectBatchReport
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string GeneratedUtc { get; set; } = string.Empty;

    public string XGridVersion { get; set; } = string.Empty;

    public string Renderer { get; set; } = string.Empty;

    public int SurfaceScale { get; set; }

    public string Filtering { get; set; } = string.Empty;

    public string PresentationFilter { get; set; } = string.Empty;

    public double WarmupSeconds { get; set; }

    public double MeasureSeconds { get; set; }

    public double MinSecondaryGainPercent { get; set; }

    public string PrimaryCore { get; set; } = string.Empty;

    public string? PrimaryCoreVersion { get; set; }

    public string? PrimaryCoreBuild { get; set; }

    public string SecondaryCore { get; set; } = string.Empty;

    public string? SecondaryCoreVersion { get; set; }

    public string? SecondaryCoreBuild { get; set; }

    public string SettingsPath { get; set; } = string.Empty;

    public bool ApplyRequested { get; set; }

    public bool OverwriteExisting { get; set; }

    public bool Canceled { get; set; }

    public CoreSelectTotals Totals { get; set; } = new();

    public List<CoreSelectTitleReport> Titles { get; set; } = [];
}

/// <summary>Reads and writes <see cref="CoreSelectBatchReport"/> files.</summary>
internal static class CoreSelectReportStore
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

    public static CoreSelectBatchReport? TryLoad(string path)
    {
        if (!System.IO.File.Exists(path))
        {
            return null;
        }

        try
        {
            CoreSelectBatchReport? report = JsonSerializer.Deserialize<CoreSelectBatchReport>(
                System.IO.File.ReadAllText(path),
                ReadOptions);
            if (report is null || report.SchemaVersion != CoreSelectBatchReport.CurrentSchemaVersion)
            {
                return null;
            }

            if (IsNull(report.Totals) || IsNull(report.Titles))
            {
                return null;
            }

            foreach (CoreSelectTitleReport title in report.Titles)
            {
                if (IsNull(title) || string.IsNullOrWhiteSpace(title.Slug))
                {
                    return null;
                }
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

    public static void WriteJson(string path, CoreSelectBatchReport report)
    {
        TestReportStore.WriteAtomic(
            path,
            JsonSerializer.Serialize(report, JsonOptions) + Environment.NewLine);
    }

    public static string FormatTitleId(uint titleId)
    {
        return titleId == 0
            ? "--------"
            : titleId.ToString("X8", CultureInfo.InvariantCulture);
    }
}
