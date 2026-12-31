using System.Globalization;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Formats the running core's statistics snapshot for the Activity header and
/// the per-title shader-cache panel. The snapshot carries presentation and
/// cache counters; no frame data or emulator memory is involved.
/// </summary>
internal static class CoreStatisticsText
{
    /// <summary>Formats the title, guest frame, VRAM, display, mode and limit line.</summary>
    /// <param name="stats">Core snapshot.</param>
    /// <returns>One compact Activity line.</returns>
    internal static string FormatPrimary(ExtendedCoreStatistics stats)
    {
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"Title {stats.TitleIdText} · {stats.FrameRate} fps · {stats.FrameTimeMicroseconds / 1000.0:0.0} ms · {stats.FrameCount:N0} frames · {stats.DrawCalls:N0} draws · {stats.VramMegabytes} MB VRAM");
        if (stats.DisplayHz > 0)
        {
            text += string.Create(
                CultureInfo.InvariantCulture,
                $" · display {stats.DisplayHz} Hz");
        }

        text += " · " + FormatFrameLimit(stats);
        if (stats.PresentModeText.Length != 0)
        {
            text += " · present " + stats.PresentModeText
                + " · " + stats.HdrModeText;
        }

        return text;
    }

    /// <summary>Formats the shader/pipeline cache hit, miss, compile and eviction counters.</summary>
    /// <param name="stats">Core snapshot.</param>
    /// <returns>One compact Activity line.</returns>
    internal static string FormatCache(ExtendedCoreStatistics stats)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Cache · shader {stats.ShaderCacheHits} hit / {stats.ShaderCacheMisses} miss / {stats.ShaderCompileMilliseconds:0.0} ms · pipeline {stats.PipelineCacheHits} hit / {stats.PipelineCacheMisses} miss / {stats.PipelineCompileMilliseconds:0.0} ms · evictions {stats.ShaderCacheEvictions} shader, {stats.PipelineCacheEvictions} pipeline");
    }

    /// <summary>Formats the audio buffer, period and underrun counters.</summary>
    /// <param name="stats">Core snapshot.</param>
    /// <returns>One compact Activity line, or an empty string when the core reports no audio statistics.</returns>
    internal static string FormatAudio(ExtendedCoreStatistics stats)
    {
        if (stats.AudioModeText.Length == 0)
        {
            return string.Empty;
        }

        double bufferMs = stats.AudioFrequency > 0
            ? stats.AudioBufferFrames * 1000.0 / stats.AudioFrequency
            : 0;
        string period = stats.AudioPeriodFrames > 0 && stats.AudioFrequency > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" · period {stats.AudioPeriodFrames * 1000.0 / stats.AudioFrequency:0.0} ms")
            : string.Empty;
        string backend = stats.AudioMode == 4
            ? "SDL"
            : "WASAPI " + stats.AudioModeText;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Audio · {backend} · {stats.AudioFrequency / 1000.0:0.#} kHz · {stats.AudioBufferFrames} frames ({bufferMs:0.0} ms){period} · {stats.AudioPaddingFrames}/{stats.AudioBufferFrames} queued · {stats.AudioUnderruns} underruns");
    }

    /// <summary>Formats the shell-to-controller input delivery latency window.</summary>
    /// <param name="stats">Core snapshot.</param>
    /// <returns>One compact Activity line, or an empty string when no input updates were sampled.</returns>
    internal static string FormatInput(ExtendedCoreStatistics stats)
    {
        if (stats.InputLatencySamples == 0)
        {
            return string.Empty;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Input \u2014 delivery p50 {stats.InputLatencyP50Milliseconds:0.0} ms \u2022 p95 {stats.InputLatencyP95Milliseconds:0.0} ms \u2022 p99 {stats.InputLatencyP99Milliseconds:0.0} ms \u2022 max {stats.InputLatencyMaxMilliseconds:0.0} ms ({stats.InputLatencySamples} samples)");
    }

    /// <summary>Formats the configured and resolved presentation limit.</summary>
    /// <param name="stats">Core snapshot.</param>
    /// <returns>The limit label, such as <c>limit auto (60 fps)</c>.</returns>
    internal static string FormatFrameLimit(ExtendedCoreStatistics stats)
    {
        if (stats.FrameRateLimit < 0)
        {
            return stats.EffectiveFrameRateLimit > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"limit auto ({stats.EffectiveFrameRateLimit} fps)")
                : "limit auto (unlimited)";
        }

        return stats.FrameRateLimit == 0
            ? "limit unlimited"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"limit {stats.FrameRateLimit} fps");
    }
}
