using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// Extended snapshot of the running core's frame, cache and audio counters.
/// The layout mirrors <c>XGridCoreStatsEx</c>; <see cref="StructSize"/> is set
/// by the caller before the STATS request and written back by the core.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct ExtendedCoreStatistics
{
    /// <summary>Size of this snapshot in bytes, negotiated with the core.</summary>
    public uint StructSize;

    /// <summary>Snapshot layout version.</summary>
    public uint Version;

    /// <summary>Guest flips since the machine started.</summary>
    public ulong FrameCount;

    /// <summary>Guest flips per second, as measured by the core.</summary>
    public uint FrameRate;

    /// <summary>Duration of the last guest frame in microseconds.</summary>
    public uint FrameTimeMicroseconds;

    /// <summary>Draw calls submitted in the last guest frame.</summary>
    public uint DrawCalls;

    /// <summary>Emulated VRAM size in bytes.</summary>
    public uint VramBytes;

    /// <summary>Running XBE title ID, or zero when it is not known yet.</summary>
    public uint TitleId;

    /// <summary>Audio output mode: 0 none, 1 WASAPI shared, 2 WASAPI exclusive, 3 WASAPI silent, 4 SDL.</summary>
    public uint AudioMode;

    /// <summary>Audio render buffer size in frames.</summary>
    public uint AudioBufferFrames;

    /// <summary>Audio render frequency in Hz.</summary>
    public uint AudioFrequency;

    /// <summary>Frames currently queued in the audio buffer.</summary>
    public uint AudioPaddingFrames;

    /// <summary>Audio underruns since the voice opened.</summary>
    public ulong AudioUnderruns;

    /// <summary>Median guest frame time over the last 300 frames, in microseconds.</summary>
    public uint FrameTimeP50Microseconds;

    /// <summary>95th percentile guest frame time over the last 300 frames, in microseconds.</summary>
    public uint FrameTimeP95Microseconds;

    /// <summary>99th percentile guest frame time over the last 300 frames, in microseconds.</summary>
    public uint FrameTimeP99Microseconds;

    /// <summary>Worst guest frame time over the last 300 frames, in microseconds.</summary>
    public uint FrameTimeMaxMicroseconds;

    /// <summary>p99-derived low frame rate over the last 300 guest frames.</summary>
    public uint OnePercentLowFps;

    /// <summary>Number of presentations that missed their pacing deadline.</summary>
    public uint PresentLateCount;

    /// <summary>Worst presentation lateness, in microseconds.</summary>
    public uint PresentLateMaxMicroseconds;

    /// <summary>Texture uploads in the last completed guest frame.</summary>
    public uint TextureUploads;

    /// <summary>Surface downloads in the last completed guest frame.</summary>
    public uint SurfaceDownloads;

    /// <summary>Surface uploads in the last completed guest frame.</summary>
    public uint SurfaceUploads;

    /// <summary>Surface-to-texture fast-path uses in the last completed guest frame.</summary>
    public uint SurfaceToTexture;

    /// <summary>Surface-to-texture CPU fallbacks in the last completed guest frame.</summary>
    public uint SurfaceToTextureFallbacks;

    /// <summary>Shader generations in the last completed guest frame.</summary>
    public uint ShaderGenerations;

    /// <summary>Pipeline binds in the last completed guest frame.</summary>
    public uint PipelineBinds;

    /// <summary>Inline vertex draws in the last completed guest frame.</summary>
    public uint InlineDraws;

    /// <summary>Last capture path total in microseconds.</summary>
    public uint CaptureMicroseconds;

    /// <summary>Last GPU-to-CPU readback in microseconds.</summary>
    public uint ReadbackMicroseconds;

    /// <summary>Last encoder call in microseconds.</summary>
    public uint EncodeMicroseconds;

    /// <summary>Reserved for a later revision; always zero.</summary>
    public uint Reserved;

    /// <summary>Last GL shader/program compile in microseconds.</summary>
    public uint ShaderCompileMicroseconds;

    /// <summary>Last Vulkan pipeline creation in microseconds.</summary>
    public uint PipelineCompileMicroseconds;

    /// <summary>Frames waiting for the recording encode worker.</summary>
    public uint RecordQueueDepth;

    /// <summary>Frames dropped because the recording queue was full.</summary>
    public uint RecordDroppedFrames;

    /// <summary>Negotiated WASAPI shared-mode engine period in frames (0 when not negotiated).</summary>
    public uint AudioPeriodFrames;

    /// <summary>Current monitor refresh rate in Hz, or zero when the platform does not report one.</summary>
    public uint DisplayHz;

    /// <summary>Reserved for a later revision; always zero.</summary>
    public uint Reserved2;

    /// <summary>Resolved Vulkan presentation mode: 1 vsync, 2 mailbox, 3 immediate, 4 VRR.</summary>
    public uint PresentMode;

    /// <summary>Active HDR mode: 0 SDR, 1 HDR10, 2 scRGB.</summary>
    public uint HdrMode;

    /// <summary>Shader binding cache hits.</summary>
    public uint ShaderCacheHits;

    /// <summary>Shader binding cache misses (compiled shader programs).</summary>
    public uint ShaderCacheMisses;

    /// <summary>Shader binding cache LRU evictions.</summary>
    public uint ShaderCacheEvictions;

    /// <summary>Vulkan pipeline cache hits.</summary>
    public uint PipelineCacheHits;

    /// <summary>Vulkan pipeline cache misses (created pipelines).</summary>
    public uint PipelineCacheMisses;

    /// <summary>Vulkan pipeline cache LRU evictions.</summary>
    public uint PipelineCacheEvictions;

    /// <summary>Configured presentation limit: -1 Auto, 0 unlimited, 1..1000.</summary>
    public int FrameRateLimit;

    /// <summary>Resolved presentation limit in frames per second; 0 is unlimited.</summary>
    public uint EffectiveFrameRateLimit;

    /// <summary>Presented frames counted since the core started.</summary>
    public ulong PresentedFrames;

    /// <summary>Intervals in the rolling presented-frame cadence window.</summary>
    public uint PresentedSamples;

    /// <summary>Median presented-frame interval in microseconds.</summary>
    public uint PresentedP50Microseconds;

    /// <summary>95th percentile presented-frame interval in microseconds.</summary>
    public uint PresentedP95Microseconds;

    /// <summary>99th percentile presented-frame interval in microseconds.</summary>
    public uint PresentedP99Microseconds;

    /// <summary>Longest presented-frame interval in the rolling window, in microseconds.</summary>
    public uint PresentedMaxMicroseconds;

    /// <summary>Mean presented-frame interval in microseconds.</summary>
    public uint PresentedMeanMicroseconds;

    /// <summary>Samples in the rolling shell-to-controller input delivery window.</summary>
    public uint InputLatencySamples;

    /// <summary>Median input delivery latency in microseconds.</summary>
    public uint InputLatencyP50Microseconds;

    /// <summary>95th percentile input delivery latency in microseconds.</summary>
    public uint InputLatencyP95Microseconds;

    /// <summary>99th percentile input delivery latency in microseconds.</summary>
    public uint InputLatencyP99Microseconds;

    /// <summary>Worst input delivery latency in the window, in microseconds.</summary>
    public uint InputLatencyMaxMicroseconds;

    /// <summary>Most recent input delivery latency in microseconds.</summary>
    public uint InputLatencyLastMicroseconds;

    /// <summary>Gets the title ID as eight uppercase hex digits, or <c>--------</c>.</summary>
    public readonly string TitleIdText => TitleId == 0
        ? "--------"
        : TitleId.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>Gets the audio mode label, or an empty string for no audio.</summary>
    public readonly string AudioModeText => AudioMode switch
    {
        1 => "shared",
        2 => "exclusive",
        3 => "silent",
        4 => "sdl",
        _ => string.Empty,
    };

    /// <summary>Gets the Vulkan presentation mode label, or an empty string when presentation is not Vulkan.</summary>
    public readonly string PresentModeText => PresentMode switch
    {
        1 => "vsync",
        2 => "mailbox",
        3 => "immediate",
        4 => "vrr",
        _ => string.Empty,
    };

    /// <summary>Gets the active HDR mode label.</summary>
    public readonly string HdrModeText => HdrMode switch
    {
        1 => "HDR10",
        2 => "scRGB",
        _ => "SDR",
    };

    /// <summary>Gets the emulated VRAM size in MiB.</summary>
    public readonly uint VramMegabytes => VramBytes / (1024u * 1024u);

    /// <summary>Gets the median guest frame time in milliseconds.</summary>
    public readonly double FrameTimeP50Milliseconds => FrameTimeP50Microseconds / 1000.0;

    /// <summary>Gets the p95 guest frame time in milliseconds.</summary>
    public readonly double FrameTimeP95Milliseconds => FrameTimeP95Microseconds / 1000.0;

    /// <summary>Gets the p99 guest frame time in milliseconds.</summary>
    public readonly double FrameTimeP99Milliseconds => FrameTimeP99Microseconds / 1000.0;

    /// <summary>Gets the worst guest frame time in milliseconds.</summary>
    public readonly double FrameTimeMaxMilliseconds => FrameTimeMaxMicroseconds / 1000.0;

    /// <summary>Gets the worst presentation lateness in milliseconds.</summary>
    public readonly double PresentLateMaxMilliseconds => PresentLateMaxMicroseconds / 1000.0;

    /// <summary>Gets the last GL shader/program compile in milliseconds.</summary>
    public readonly double ShaderCompileMilliseconds => ShaderCompileMicroseconds / 1000.0;

    /// <summary>Gets the last Vulkan pipeline creation in milliseconds.</summary>
    public readonly double PipelineCompileMilliseconds => PipelineCompileMicroseconds / 1000.0;

    /// <summary>Gets the median presented-frame interval in milliseconds.</summary>
    public readonly double PresentedP50Milliseconds => PresentedP50Microseconds / 1000.0;

    /// <summary>Gets the p95 presented-frame interval in milliseconds.</summary>
    public readonly double PresentedP95Milliseconds => PresentedP95Microseconds / 1000.0;

    /// <summary>Gets the p99 presented-frame interval in milliseconds.</summary>
    public readonly double PresentedP99Milliseconds => PresentedP99Microseconds / 1000.0;

    /// <summary>Gets the mean presented-frame interval in milliseconds.</summary>
    public readonly double PresentedMeanMilliseconds => PresentedMeanMicroseconds / 1000.0;

    /// <summary>Gets the median input delivery latency in milliseconds.</summary>
    public readonly double InputLatencyP50Milliseconds => InputLatencyP50Microseconds / 1000.0;

    /// <summary>Gets the p95 input delivery latency in milliseconds.</summary>
    public readonly double InputLatencyP95Milliseconds => InputLatencyP95Microseconds / 1000.0;

    /// <summary>Gets the p99 input delivery latency in milliseconds.</summary>
    public readonly double InputLatencyP99Milliseconds => InputLatencyP99Microseconds / 1000.0;

    /// <summary>Gets the worst input delivery latency in milliseconds.</summary>
    public readonly double InputLatencyMaxMilliseconds => InputLatencyMaxMicroseconds / 1000.0;

    /// <summary>
    /// Parses a STATS payload, accepting the 208-byte layout produced by cores
    /// before presented-frame cadence and input latency were appended. Missing
    /// trailing fields stay zero.
    /// </summary>
    /// <param name="payload">Decoded binary STATS response.</param>
    /// <param name="stats">Receives the parsed snapshot.</param>
    /// <returns>True when the payload carries a supported snapshot.</returns>
    internal static bool TryParse(byte[] payload, out ExtendedCoreStatistics stats)
    {
        const int minimumStructSize = 208;
        stats = default;
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length < minimumStructSize)
        {
            return false;
        }

        int size = Marshal.SizeOf<ExtendedCoreStatistics>();
        byte[] buffer;
        if (payload.Length >= size)
        {
            buffer = payload;
        }
        else
        {
            buffer = new byte[size];
            Buffer.BlockCopy(payload, 0, buffer, 0, payload.Length);
        }

        ExtendedCoreStatistics parsed = MemoryMarshal.Read<ExtendedCoreStatistics>(buffer);
        if (parsed.Version < 2
            || parsed.StructSize < minimumStructSize
            || parsed.StructSize > (uint)payload.Length)
        {
            return false;
        }

        stats = parsed;
        return true;
    }

    /// <summary>Gets a value indicating whether the configured limit is Auto (-1).</summary>
    public readonly bool FrameRateLimitIsAuto => FrameRateLimit < 0;

    /// <summary>Projects the compatible fields onto the original 56-byte snapshot.</summary>
    public readonly CoreStatistics ToCoreStatistics()
    {
        return new CoreStatistics
        {
            FrameCount = FrameCount,
            FrameRate = FrameRate,
            FrameTimeMicroseconds = FrameTimeMicroseconds,
            DrawCalls = DrawCalls,
            VramBytes = VramBytes,
            TitleId = TitleId,
            AudioMode = AudioMode,
            AudioBufferFrames = AudioBufferFrames,
            AudioFrequency = AudioFrequency,
            AudioPaddingFrames = AudioPaddingFrames,
            AudioUnderruns = AudioUnderruns,
        };
    }
}
