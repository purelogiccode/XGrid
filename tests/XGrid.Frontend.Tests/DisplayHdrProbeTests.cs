using System;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the display HDR probe's public contract.</summary>
public sealed class DisplayHdrProbeTests
{
    [Fact]
    public void Probe_ReturnsADefinedState()
    {
        DisplayHdrState state = DisplayHdrProbe.Probe();

        Assert.True(Enum.IsDefined(state));
    }
}
