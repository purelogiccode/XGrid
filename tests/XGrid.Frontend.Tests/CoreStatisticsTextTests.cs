using System;
using System.Globalization;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the Activity and per-title cache/audio text, including Auto frame-limit
/// resolution and counter values at the 32-bit and 64-bit limits.
/// </summary>
public sealed class CoreStatisticsTextTests
{
    [Fact]
    public void FormatPrimary_DescribesAutoFixedAndUnlimitedLimits()
    {
        var stats = new ExtendedCoreStatistics
        {
            TitleId = 0x4D530004,
            FrameRate = 60,
            FrameTimeMicroseconds = 16667,
            DrawCalls = 42,
            VramBytes = 64 * 1024 * 1024,
            DisplayHz = 60,
            FrameRateLimit = GraphicsSettings.FrameRateLimitAuto,
            EffectiveFrameRateLimit = 60,
        };

        string auto = CoreStatisticsText.FormatPrimary(stats);

        Assert.Contains("Title 4D530004", auto, StringComparison.Ordinal);
        Assert.Contains("display 60 Hz", auto, StringComparison.Ordinal);
        Assert.Contains("limit auto (60 fps)", auto, StringComparison.Ordinal);

        stats.EffectiveFrameRateLimit = 0;
        Assert.Contains(
            "limit auto (unlimited)",
            CoreStatisticsText.FormatPrimary(stats),
            StringComparison.Ordinal);

        stats.FrameRateLimit = 0;
        Assert.Contains("limit unlimited", CoreStatisticsText.FormatPrimary(stats), StringComparison.Ordinal);

        stats.FrameRateLimit = 120;
        Assert.Contains("limit 120 fps", CoreStatisticsText.FormatPrimary(stats), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatCache_ShowsHitsMissesCompileMillisecondsEvictionsAndSaturatesDisplay()
    {
        var stats = new ExtendedCoreStatistics
        {
            ShaderCacheHits = uint.MaxValue,
            ShaderCacheMisses = 12,
            ShaderCacheEvictions = 2,
            ShaderCompileMicroseconds = uint.MaxValue,
            PipelineCacheHits = 5,
            PipelineCacheMisses = 3,
            PipelineCacheEvictions = 4,
            PipelineCompileMicroseconds = 12500,
        };

        string text = CoreStatisticsText.FormatCache(stats);
        string shaderMs = (uint.MaxValue / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);

        Assert.Contains("shader 4294967295 hit / 12 miss / " + shaderMs + " ms", text, StringComparison.Ordinal);
        Assert.Contains("pipeline 5 hit / 3 miss / 12.5 ms", text, StringComparison.Ordinal);
        Assert.Contains("evictions 2 shader, 4 pipeline", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatAudio_ShowsBufferPeriodQueuedAndFullUnderrunCounter()
    {
        var stats = new ExtendedCoreStatistics
        {
            AudioMode = 1,
            AudioFrequency = 48000,
            AudioBufferFrames = 2400,
            AudioPaddingFrames = 1200,
            AudioPeriodFrames = 480,
            AudioUnderruns = ulong.MaxValue,
        };

        string text = CoreStatisticsText.FormatAudio(stats);

        Assert.Contains("WASAPI shared", text, StringComparison.Ordinal);
        Assert.Contains("48 kHz", text, StringComparison.Ordinal);
        Assert.Contains("2400 frames (50.0 ms)", text, StringComparison.Ordinal);
        Assert.Contains("period 10.0 ms", text, StringComparison.Ordinal);
        Assert.Contains("1200/2400 queued", text, StringComparison.Ordinal);
        Assert.Contains(
            "18446744073709551615 underruns",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FormatAudio_ShowsSdlBackendForCore2()
    {
        var stats = new ExtendedCoreStatistics
        {
            AudioMode = 4,
            AudioFrequency = 48000,
            AudioBufferFrames = 12288,
            AudioPaddingFrames = 1024,
            AudioPeriodFrames = 512,
            AudioUnderruns = 3,
        };

        string text = CoreStatisticsText.FormatAudio(stats);

        Assert.Contains("Audio · SDL · 48 kHz", text, StringComparison.Ordinal);
        Assert.DoesNotContain("WASAPI", text, StringComparison.Ordinal);
        Assert.Contains("12288 frames (256.0 ms)", text, StringComparison.Ordinal);
        Assert.Contains("period 10.7 ms", text, StringComparison.Ordinal);
        Assert.Contains("1024/12288 queued", text, StringComparison.Ordinal);
        Assert.Contains("3 underruns", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatInput_ShowsDeliveryPercentilesWhenSamplesExist()
    {
        Assert.Equal(string.Empty, CoreStatisticsText.FormatInput(new ExtendedCoreStatistics()));

        var stats = new ExtendedCoreStatistics
        {
            InputLatencySamples = 12,
            InputLatencyP50Microseconds = 250,
            InputLatencyP95Microseconds = 600,
            InputLatencyP99Microseconds = 900,
            InputLatencyMaxMicroseconds = 1000,
            InputLatencyLastMicroseconds = 320,
        };
        string text = CoreStatisticsText.FormatInput(stats);

        Assert.Contains("delivery p50 0.3 ms", text, StringComparison.Ordinal);
        Assert.Contains("p95 0.6 ms", text, StringComparison.Ordinal);
        Assert.Contains("p99 0.9 ms", text, StringComparison.Ordinal);
        Assert.Contains("max 1.0 ms", text, StringComparison.Ordinal);
        Assert.Contains("12 samples", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatAudio_HandlesSilentOrUnknownModeWithoutOverflow()
    {
        Assert.Equal(string.Empty, CoreStatisticsText.FormatAudio(new ExtendedCoreStatistics()));

        var stats = new ExtendedCoreStatistics
        {
            AudioMode = 3,
            AudioFrequency = 0,
            AudioBufferFrames = uint.MaxValue,
            AudioPaddingFrames = uint.MaxValue,
        };
        string text = CoreStatisticsText.FormatAudio(stats);

        Assert.Contains("WASAPI silent", text, StringComparison.Ordinal);
        Assert.Contains("0.0 ms", text, StringComparison.Ordinal);
        Assert.Contains("4294967295/4294967295 queued", text, StringComparison.Ordinal);
    }
}
