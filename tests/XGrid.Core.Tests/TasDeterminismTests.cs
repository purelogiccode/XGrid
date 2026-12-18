using System;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins deterministic replay hash comparison and pad state encoding.</summary>
public sealed class TasDeterminismTests
{
    [Fact]
    public void MatchingHashes_ReportDeterministic()
    {
        var frame = new CoreFrameHash(120, 0xAABBCCDDu, 640, 480);
        var first = new TasDeterminismCheck(30, 0x11223344u, frame);
        var second = new TasDeterminismCheck(30, 0x11223344u, frame);

        Assert.Null(first.DescribeMatch(second));
    }

    [Fact]
    public void MemoryMismatch_IsReported()
    {
        var frame = new CoreFrameHash(120, 0xAABBCCDDu, 640, 480);
        var first = new TasDeterminismCheck(30, 0x11223344u, frame);
        var second = new TasDeterminismCheck(30, 0x55667788u, frame);

        string? mismatch = first.DescribeMatch(second);

        Assert.NotNull(mismatch);
        Assert.Contains("RAM", mismatch, StringComparison.Ordinal);
    }

    [Fact]
    public void MonotonicCoreFrameCount_DoesNotFailMatchingHashes()
    {
        var first = new TasDeterminismCheck(30, 0x11223344u, new CoreFrameHash(120, 0xAABBCCDDu, 640, 480));
        var second = new TasDeterminismCheck(30, 0x11223344u, new CoreFrameHash(180, 0xAABBCCDDu, 640, 480));

        Assert.Null(first.DescribeMatch(second));
    }

    [Fact]
    public void FrameMismatch_IsReported()
    {
        var first = new TasDeterminismCheck(30, 0x11223344u, new CoreFrameHash(120, 0xAABBCCDDu, 640, 480));
        var second = new TasDeterminismCheck(30, 0x11223344u, new CoreFrameHash(120, 0x00000001u, 640, 480));

        string? mismatch = first.DescribeMatch(second);

        Assert.NotNull(mismatch);
        Assert.Contains("frame", mismatch, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PadState_RoundTripsAndFormatsFlags()
    {
        var state = new InputPadState(
            InputPadButtons.A | InputPadButtons.Start | InputPadButtons.DPadLeft,
            -1234,
            2345,
            -32768,
            32767,
            123,
            456);
        Span<byte> bytes = stackalloc byte[32];

        state.Write(bytes);
        InputPadState read = InputPadState.Read(bytes);

        Assert.Equal(state, read);
        Assert.Equal("A---L----S-----", InputPadButtons.FormatFlags(state.Buttons));
        Assert.Equal("A, Left, Start", InputPadButtons.Describe(state.Buttons));
    }
}
