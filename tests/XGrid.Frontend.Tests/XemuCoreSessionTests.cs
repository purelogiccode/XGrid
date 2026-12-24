using System;
using XGrid.Core.Xemu;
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

    [Fact]
    public void IsStorageConflict_RecognizesALockedHardDiskImage()
    {
        const string hdd = @"K:\RetroBat\saves\xbox\xbox_hdd.qcow2";
        string tail =
            "XGridCore.exe: -drive index=0,media=disk,file=" + hdd + ",locked=on,format=qcow2: "
            + "Could not open '" + hdd + "': The process cannot access the file because it is being used by another process.";
        string message = "The emulator exited unexpectedly (code 1). " + tail;

        Assert.True(XemuCoreFaults.IsStorageConflict(message, tail, hdd));
        Assert.True(XemuCoreFaults.IsStorageConflict("Could not open the image: sharing violation", null, hdd));
        Assert.False(XemuCoreFaults.IsStorageConflict(
            "The emulator exited unexpectedly (code 134). assertion failed", "assertion failed", hdd));
    }
}
