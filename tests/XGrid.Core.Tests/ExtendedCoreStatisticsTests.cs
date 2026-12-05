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
        Assert.Equal(176, Marshal.SizeOf<ExtendedCoreStatistics>());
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
    }

    [Fact]
    public void PresentationModeLabelsCoverTheWireValues()
    {
        Assert.Equal("vsync", new ExtendedCoreStatistics { PresentMode = 1 }.PresentModeText);
        Assert.Equal("mailbox", new ExtendedCoreStatistics { PresentMode = 2 }.PresentModeText);
        Assert.Equal("immediate", new ExtendedCoreStatistics { PresentMode = 3 }.PresentModeText);
        Assert.Equal("vrr", new ExtendedCoreStatistics { PresentMode = 4 }.PresentModeText);
        Assert.Equal(string.Empty, new ExtendedCoreStatistics().PresentModeText);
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
