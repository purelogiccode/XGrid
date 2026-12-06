using System;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the display HDR probe helpers and the non-Windows fallback.</summary>
public sealed class DisplayHdrProbeTests
{
    [Theory]
    [InlineData(1000u, 80)]
    [InlineData(2500u, 200)]
    [InlineData(1250u, 100)]
    [InlineData(5000u, 400)]
    public void SdrWhiteLevelToNits_ConvertsTheWindowsFixedPointValue(
        uint value,
        int expected)
    {
        Assert.Equal(expected, DisplayHdrProbe.SdrWhiteLevelToNits(value));
    }

    [Fact]
    public void SdrWhiteLevelToNits_ReturnsNullForAMissingValue()
    {
        Assert.Null(DisplayHdrProbe.SdrWhiteLevelToNits(0));
    }

    [Fact]
    public void ProbeInfo_OnNonWindows_ReturnsUnknownWithoutANitsValue()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        DisplayHdrInfo info = DisplayHdrProbe.ProbeInfo();

        Assert.Equal(DisplayHdrState.Unknown, info.State);
        Assert.Null(info.SdrWhiteLevelNits);
    }
}
