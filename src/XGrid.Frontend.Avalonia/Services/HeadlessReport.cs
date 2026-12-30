using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// One headless run's result: what booted, how long it ran, how many frames were
/// presented and why it stopped. The text form goes to the console; the JSON
/// form is written when <c>--summary</c> is given, so automation does not have
/// to parse log lines.
/// </summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed record HeadlessReport
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Gets the emulator binary that was launched.</summary>
    public string Core { get; init; } = string.Empty;

    /// <summary>Gets the inserted disc image, or null for the dashboard.</summary>
    public string? Disc { get; init; }

    /// <summary>Gets the renderer key the core started.</summary>
    public string Renderer { get; init; } = string.Empty;

    /// <summary>Gets the internal surface scale.</summary>
    public int SurfaceScale { get; init; } = 1;

    /// <summary>Gets the core texture filtering key.</summary>
    public string Filtering { get; init; } = string.Empty;

    /// <summary>Gets the presentation filter key.</summary>
    public string PresentationFilter { get; init; } = string.Empty;

    /// <summary>Gets the core window width in physical pixels.</summary>
    public int Width { get; init; }

    /// <summary>Gets the core window height in physical pixels.</summary>
    public int Height { get; init; }

    /// <summary>Gets the audio backend used for the run.</summary>
    public string Audio { get; init; } = string.Empty;

    /// <summary>Gets the number of frames the core published.</summary>
    public long Frames { get; init; }

    /// <summary>Gets the guest flips completed in the run, or null on an older core.</summary>
    public ulong? GuestFrames { get; init; }

    /// <summary>Gets the PNG captured by the core at the end of the run, or null.</summary>
    public string? Screenshot { get; init; }

    /// <summary>Gets the wall-clock run length in seconds.</summary>
    public double Seconds { get; init; }

    /// <summary>Gets the time from process start to the first published frame, in seconds.</summary>
    public double FirstFrameSeconds { get; init; }

    /// <summary>Gets the average presented frames per second between first and last frame.</summary>
    public double Fps { get; init; }

    /// <summary>Gets the average interval between presented frames, in milliseconds.</summary>
    public double FrameTimeMs => Fps > 0 ? 1000.0 / Fps : 0;

    /// <summary>Gets the median guest frame time, or null on an older core.</summary>
    public double? FrameTimeP50Ms { get; init; }

    /// <summary>Gets the p95 guest frame time, or null on an older core.</summary>
    public double? FrameTimeP95Ms { get; init; }

    /// <summary>Gets the p99 guest frame time, or null on an older core.</summary>
    public double? FrameTimeP99Ms { get; init; }

    /// <summary>Gets the average rate of the slowest 1% of guest frames.</summary>
    public uint? OnePercentLowFps { get; init; }

    /// <summary>Gets the number of presentations that missed their deadline.</summary>
    public uint? PresentLateCount { get; init; }

    /// <summary>Gets the worst presentation lateness in milliseconds.</summary>
    public double? PresentLateMaxMs { get; init; }

    /// <summary>Gets the samples in the core's rolling input delivery window, or null when none exist.</summary>
    public uint? InputLatencySamples { get; init; }

    /// <summary>Gets the median shell-to-controller input delivery latency in milliseconds.</summary>
    public double? InputLatencyP50Ms { get; init; }

    /// <summary>Gets the p95 shell-to-controller input delivery latency in milliseconds.</summary>
    public double? InputLatencyP95Ms { get; init; }

    /// <summary>Gets the p99 shell-to-controller input delivery latency in milliseconds.</summary>
    public double? InputLatencyP99Ms { get; init; }

    /// <summary>Gets the worst shell-to-controller input delivery latency in milliseconds.</summary>
    public double? InputLatencyMaxMs { get; init; }

    /// <summary>Gets the last capture path total in milliseconds.</summary>
    public double? CaptureMs { get; init; }

    /// <summary>Gets the last GPU-to-CPU readback in milliseconds.</summary>
    public double? ReadbackMs { get; init; }

    /// <summary>Gets the last encoder call in milliseconds.</summary>
    public double? EncodeMs { get; init; }

    /// <summary>Gets the last GL shader/program compile in milliseconds, or null on an older core.</summary>
    public double? ShaderCompileMs { get; init; }

    /// <summary>Gets the last Vulkan pipeline creation in milliseconds, or null on an older core.</summary>
    public double? PipelineCompileMs { get; init; }

    /// <summary>Gets the frames waiting for the recording encode worker.</summary>
    public uint? RecordQueueDepth { get; init; }

    /// <summary>Gets the frames dropped because the recording queue was full.</summary>
    public uint? RecordDroppedFrames { get; init; }

    /// <summary>Gets the current monitor refresh rate in Hz, or null on an older core.</summary>
    public uint? DisplayHz { get; init; }

    /// <summary>Gets the effective Vulkan presentation mode, or null when presentation is not Vulkan.</summary>
    public string? PresentationMode { get; init; }

    /// <summary>Gets the active HDR mode, or null when presentation is not Vulkan.</summary>
    public string? HdrMode { get; init; }

    /// <summary>Gets texture uploads in the last completed guest frame.</summary>
    public uint? TextureUploads { get; init; }

    /// <summary>Gets surface downloads in the last completed guest frame.</summary>
    public uint? SurfaceDownloads { get; init; }

    /// <summary>Gets surface uploads in the last completed guest frame.</summary>
    public uint? SurfaceUploads { get; init; }

    /// <summary>Gets surface-to-texture CPU fallbacks in the last completed guest frame.</summary>
    public uint? SurfaceToTextureFallbacks { get; init; }

    /// <summary>Gets shader generations in the last completed guest frame.</summary>
    public uint? ShaderGenerations { get; init; }

    /// <summary>Gets why the run stopped: <c>duration</c>, <c>frames</c>, <c>guest-frames</c>, <c>core</c> or <c>cancel</c>.</summary>
    public string Stop { get; init; } = string.Empty;

    /// <summary>Gets the core's exit code.</summary>
    public int ExitCode { get; init; }

    /// <summary>Gets the run's own exit code (0 success, 1 core failure, 2 configuration, 3 no frames).</summary>
    public int Result { get; init; }

    /// <summary>Renders the report as the console lines a headless run prints.</summary>
    /// <returns>One line per field, newline-terminated.</returns>
    public string ToText()
    {
        string size = Width.ToString(CultureInfo.InvariantCulture)
                      + "x"
                      + Height.ToString(CultureInfo.InvariantCulture);
        var lines = new List<string>
        {
            "xgrid: core=" + Core,
            "xgrid: disc=" + (string.IsNullOrEmpty(Disc) ? "(dashboard)" : Disc),
            "xgrid: renderer=" + Renderer
            + " scale=" + SurfaceScale.ToString(CultureInfo.InvariantCulture)
            + " filtering=" + Filtering
            + " filter=" + PresentationFilter
            + " size=" + size,
            "xgrid: audio=" + Audio,
            "xgrid: frames=" + Frames.ToString(CultureInfo.InvariantCulture)
            + " seconds=" + Seconds.ToString("0.00", CultureInfo.InvariantCulture)
            + " firstFrame=" + FirstFrameSeconds.ToString("0.00", CultureInfo.InvariantCulture)
            + " fps=" + Fps.ToString("0.00", CultureInfo.InvariantCulture)
            + " frameTime=" + FrameTimeMs.ToString("0.00", CultureInfo.InvariantCulture) + "ms"
            + " stop=" + Stop
            + " exit=" + ExitCode.ToString(CultureInfo.InvariantCulture),
        };

        if (GuestFrames is { } guestFrames)
        {
            lines.Add("xgrid: guestFrames=" + guestFrames.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(Screenshot))
        {
            lines.Add("xgrid: screenshot=" + Screenshot);
        }

        if (FrameTimeP50Ms is { } p50)
        {
            lines.Add(
                "xgrid: frameTimes p50=" + p50.ToString("0.00", CultureInfo.InvariantCulture)
                + "ms p95=" + (FrameTimeP95Ms ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms p99=" + (FrameTimeP99Ms ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms onePercentLow=" + (OnePercentLowFps ?? 0).ToString(CultureInfo.InvariantCulture)
                + "fps late=" + (PresentLateCount ?? 0).ToString(CultureInfo.InvariantCulture)
                + " maxLate=" + (PresentLateMaxMs ?? 0).ToString("0.00", CultureInfo.InvariantCulture) + "ms");
        }

        if (InputLatencySamples is { } inputSamples && inputSamples > 0)
        {
            lines.Add(
                "xgrid: inputLatency samples=" + inputSamples.ToString(CultureInfo.InvariantCulture)
                + " p50=" + (InputLatencyP50Ms ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms p95=" + (InputLatencyP95Ms ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms p99=" + (InputLatencyP99Ms ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms max=" + (InputLatencyMaxMs ?? 0).ToString("0.00", CultureInfo.InvariantCulture) + "ms");
        }

        if (CaptureMs is { } capture)
        {
            lines.Add(
                "xgrid: capture total=" + capture.ToString("0.00", CultureInfo.InvariantCulture)
                + "ms readback=" + (ReadbackMs ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms encode=" + (EncodeMs ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms");
        }

        if (DisplayHz is { } displayHz)
        {
            lines.Add("xgrid: display=" + displayHz.ToString(CultureInfo.InvariantCulture) + " Hz");
        }

        if (!string.IsNullOrEmpty(PresentationMode))
        {
            lines.Add("xgrid: present=" + PresentationMode + " hdr=" + (HdrMode ?? "SDR"));
        }

        if (ShaderCompileMs is { } shaderCompile)
        {
            lines.Add(
                "xgrid: compile shader=" + shaderCompile.ToString("0.00", CultureInfo.InvariantCulture)
                + "ms pipeline=" + (PipelineCompileMs ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                + "ms");
        }

        if (RecordQueueDepth is { } recordDepth)
        {
            lines.Add(
                "xgrid: record queue=" + recordDepth.ToString(CultureInfo.InvariantCulture)
                + " dropped=" + (RecordDroppedFrames ?? 0).ToString(CultureInfo.InvariantCulture));
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>Serializes the report as indented JSON.</summary>
    /// <returns>The JSON document, newline-terminated.</returns>
    public string ToJson()
    {
        return JsonSerializer.Serialize(this, JsonOptions) + Environment.NewLine;
    }
}
