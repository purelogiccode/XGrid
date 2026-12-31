using System;
using System.Runtime.InteropServices;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the managed mirror of the extended core statistics ABI.</summary>
public sealed class ExtendedCoreStatisticsTests
{
    [Fact]
    public void LayoutMatchesTheNativeSnapshot()
    {
        Assert.Equal(264, Marshal.SizeOf<ExtendedCoreStatistics>());
        Assert.Equal(0, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.StructSize)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.FrameCount)).ToInt32());
        Assert.Equal(56, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.AudioUnderruns)).ToInt32());
        Assert.Equal(64, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.FrameTimeP50Microseconds)).ToInt32());
        Assert.Equal(120, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InlineDraws)).ToInt32());
        Assert.Equal(124, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.CaptureMicroseconds)).ToInt32());
        Assert.Equal(132, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.EncodeMicroseconds)).ToInt32());
        Assert.Equal(136, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.Reserved)).ToInt32());
        Assert.Equal(140, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.ShaderCompileMicroseconds)).ToInt32());
        Assert.Equal(144, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PipelineCompileMicroseconds)).ToInt32());
        Assert.Equal(148, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.RecordQueueDepth)).ToInt32());
        Assert.Equal(152, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.RecordDroppedFrames)).ToInt32());
        Assert.Equal(156, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.AudioPeriodFrames)).ToInt32());
        Assert.Equal(160, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.DisplayHz)).ToInt32());
        Assert.Equal(164, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.Reserved2)).ToInt32());
        Assert.Equal(168, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentMode)).ToInt32());
        Assert.Equal(172, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.HdrMode)).ToInt32());
        Assert.Equal(176, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.ShaderCacheHits)).ToInt32());
        Assert.Equal(180, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.ShaderCacheMisses)).ToInt32());
        Assert.Equal(184, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.ShaderCacheEvictions)).ToInt32());
        Assert.Equal(188, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PipelineCacheHits)).ToInt32());
        Assert.Equal(192, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PipelineCacheMisses)).ToInt32());
        Assert.Equal(196, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PipelineCacheEvictions)).ToInt32());
        Assert.Equal(200, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.FrameRateLimit)).ToInt32());
        Assert.Equal(204, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.EffectiveFrameRateLimit)).ToInt32());
        Assert.Equal(208, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedFrames)).ToInt32());
        Assert.Equal(216, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedSamples)).ToInt32());
        Assert.Equal(220, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedP50Microseconds)).ToInt32());
        Assert.Equal(224, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedP95Microseconds)).ToInt32());
        Assert.Equal(228, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedP99Microseconds)).ToInt32());
        Assert.Equal(232, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedMaxMicroseconds)).ToInt32());
        Assert.Equal(236, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.PresentedMeanMicroseconds)).ToInt32());
        Assert.Equal(240, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InputLatencySamples)).ToInt32());
        Assert.Equal(244, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InputLatencyP50Microseconds)).ToInt32());
        Assert.Equal(248, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InputLatencyP95Microseconds)).ToInt32());
        Assert.Equal(252, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InputLatencyP99Microseconds)).ToInt32());
        Assert.Equal(256, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InputLatencyMaxMicroseconds)).ToInt32());
        Assert.Equal(260, Marshal.OffsetOf<ExtendedCoreStatistics>(nameof(ExtendedCoreStatistics.InputLatencyLastMicroseconds)).ToInt32());
    }

    [Fact]
    public void TryParse_AcceptsTheLegacy208ByteLayout()
    {
        byte[] payload = new byte[208];
        BitConverter.GetBytes(208u).CopyTo(payload, 0);
        BitConverter.GetBytes(9u).CopyTo(payload, 4);
        BitConverter.GetBytes(60u).CopyTo(payload, 16);
        BitConverter.GetBytes(60u).CopyTo(payload, 204);

        Assert.True(ExtendedCoreStatistics.TryParse(payload, out ExtendedCoreStatistics stats));
        Assert.Equal(9u, stats.Version);
        Assert.Equal(208u, stats.StructSize);
        Assert.Equal(60u, stats.FrameRate);
        Assert.Equal(60u, stats.EffectiveFrameRateLimit);
        Assert.Equal(0UL, stats.PresentedFrames);
        Assert.Equal(0u, stats.PresentedP50Microseconds);
    }

    [Fact]
    public void TryParse_RejectsShortOrInconsistentPayloads()
    {
        byte[] legacy = new byte[208];
        BitConverter.GetBytes(208u).CopyTo(legacy, 0);
        BitConverter.GetBytes(9u).CopyTo(legacy, 4);

        Assert.False(ExtendedCoreStatistics.TryParse(new byte[207], out _));
        byte[] oversized = (byte[])legacy.Clone();
        BitConverter.GetBytes(240u).CopyTo(oversized, 0);
        Assert.False(ExtendedCoreStatistics.TryParse(oversized, out _));
        byte[] oldVersion = (byte[])legacy.Clone();
        BitConverter.GetBytes(1u).CopyTo(oldVersion, 4);
        Assert.False(ExtendedCoreStatistics.TryParse(oldVersion, out _));
    }

    [Fact]
    public void PresentedCadenceHelpersConvertMicroseconds()
    {
        var stats = new ExtendedCoreStatistics
        {
            PresentedP50Microseconds = 4166,
            PresentedP95Microseconds = 4335,
            PresentedP99Microseconds = 5113,
            PresentedMeanMicroseconds = 4167,
        };

        Assert.Equal(4.166, stats.PresentedP50Milliseconds, 3);
        Assert.Equal(4.335, stats.PresentedP95Milliseconds, 3);
        Assert.Equal(5.113, stats.PresentedP99Milliseconds, 3);
        Assert.Equal(4.167, stats.PresentedMeanMilliseconds, 3);
    }

    [Fact]
    public void TryParse_ReadsTheInputLatencyWindow()
    {
        byte[] payload = new byte[264];
        BitConverter.GetBytes(264u).CopyTo(payload, 0);
        BitConverter.GetBytes(11u).CopyTo(payload, 4);
        BitConverter.GetBytes(12u).CopyTo(payload, 240);
        BitConverter.GetBytes(250u).CopyTo(payload, 244);
        BitConverter.GetBytes(600u).CopyTo(payload, 248);
        BitConverter.GetBytes(900u).CopyTo(payload, 252);
        BitConverter.GetBytes(1000u).CopyTo(payload, 256);
        BitConverter.GetBytes(320u).CopyTo(payload, 260);

        Assert.True(ExtendedCoreStatistics.TryParse(payload, out ExtendedCoreStatistics stats));
        Assert.Equal(11u, stats.Version);
        Assert.Equal(12u, stats.InputLatencySamples);
        Assert.Equal(250u, stats.InputLatencyP50Microseconds);
        Assert.Equal(600u, stats.InputLatencyP95Microseconds);
        Assert.Equal(900u, stats.InputLatencyP99Microseconds);
        Assert.Equal(1000u, stats.InputLatencyMaxMicroseconds);
        Assert.Equal(320u, stats.InputLatencyLastMicroseconds);
        Assert.Equal(0.25, stats.InputLatencyP50Milliseconds, 3);
        Assert.Equal(0.6, stats.InputLatencyP95Milliseconds, 3);
        Assert.Equal(0.9, stats.InputLatencyP99Milliseconds, 3);
        Assert.Equal(1.0, stats.InputLatencyMaxMilliseconds, 3);
    }

    [Fact]
    public void FrameRateLimit_AutoAndOverflowHelpersUseInvariantSemantics()
    {
        var auto = new ExtendedCoreStatistics
        {
            FrameRateLimit = -1,
            EffectiveFrameRateLimit = 120,
            ShaderCompileMicroseconds = uint.MaxValue,
        };

        Assert.True(auto.FrameRateLimitIsAuto);
        Assert.Equal(4294967.295, auto.ShaderCompileMilliseconds, 3);
        Assert.False(new ExtendedCoreStatistics { FrameRateLimit = 0 }.FrameRateLimitIsAuto);
    }

    [Fact]
    public void PresentationModeLabelsCoverTheWireValues()
    {
        Assert.Equal("vsync", new ExtendedCoreStatistics { PresentMode = 1 }.PresentModeText);
        Assert.Equal("mailbox", new ExtendedCoreStatistics { PresentMode = 2 }.PresentModeText);
        Assert.Equal("immediate", new ExtendedCoreStatistics { PresentMode = 3 }.PresentModeText);
        Assert.Equal("vrr", new ExtendedCoreStatistics { PresentMode = 4 }.PresentModeText);
        Assert.Equal(string.Empty, new ExtendedCoreStatistics().PresentModeText);
        Assert.Equal("sdl", new ExtendedCoreStatistics { AudioMode = 4 }.AudioModeText);
        Assert.Equal("sdl", new CoreStatistics { AudioMode = 4 }.AudioModeText);
        Assert.Equal("SDR", new ExtendedCoreStatistics().HdrModeText);
        Assert.Equal("HDR10", new ExtendedCoreStatistics { HdrMode = 1 }.HdrModeText);
        Assert.Equal("scRGB", new ExtendedCoreStatistics { HdrMode = 2 }.HdrModeText);
    }

    [Fact]
    public void ToCoreStatisticsKeepsTheCompatibleFields()
    {
        var extended = new ExtendedCoreStatistics
        {
            FrameCount = 42,
            FrameRate = 30,
            FrameTimeMicroseconds = 33333,
            DrawCalls = 17,
            VramBytes = 64 * 1024 * 1024,
            TitleId = 0x54540001,
            AudioMode = 1,
            AudioBufferFrames = 970,
            AudioFrequency = 44100,
            AudioPaddingFrames = 500,
            AudioUnderruns = 3,
        };

        CoreStatistics basic = extended.ToCoreStatistics();

        Assert.Equal(42UL, basic.FrameCount);
        Assert.Equal(30U, basic.FrameRate);
        Assert.Equal(33333U, basic.FrameTimeMicroseconds);
        Assert.Equal(17U, basic.DrawCalls);
        Assert.Equal(64U, basic.VramMegabytes);
        Assert.Equal("54540001", basic.TitleIdText);
        Assert.Equal("shared", basic.AudioModeText);
        Assert.Equal(3UL, basic.AudioUnderruns);
    }
}
