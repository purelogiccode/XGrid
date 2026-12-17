using System;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell's crash summary. A native core can abort without a managed
/// exception, so the last log line is often the only clue in a bug report.
/// </summary>
public sealed class XemuCoreSessionTests
{
    [Fact]
    public void ShouldFocusGameWindow_IsFalseForTheCountersOnlySink()
    {
        var launch = new XemuLaunchSettings
        {
            DisplaySinkCountersOnly = true,
        };

        Assert.False(XemuCoreSession.ShouldFocusGameWindow(launch));
    }

    [Fact]
    public void DescribeFault_UsesTheLastNonEmptyCoreLogLine()
    {
        string message = XemuCoreSession.DescribeFault(134, "booting\nassertion failed\n\n");

        Assert.Equal("The emulator exited unexpectedly (code 134). assertion failed", message);
    }

    [Fact]
    public void DescribeFault_KeepsTheGenericMessageWithoutACoreLog()
    {
        Assert.Equal(
            "The emulator exited unexpectedly (code 1).",
            XemuCoreSession.DescribeFault(1, "\r\n"));
    }

    [Fact]
    public void DescribeFault_LimitsALongLogLine()
    {
        string message = XemuCoreSession.DescribeFault(134, new string('x', 500));

        Assert.EndsWith("...", message, StringComparison.Ordinal);
        Assert.True(message.Length < 500);
    }
}
