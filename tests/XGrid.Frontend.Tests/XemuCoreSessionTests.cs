using System;
using System.Collections.Generic;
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
        Assert.False(XemuCoreFaults.IsStorageConflict(
            "Could not open 'other.iso': No such file or directory",
            "drive file=" + hdd + ",locked=on",
            hdd));
        Assert.False(XemuCoreFaults.IsStorageConflict(
            "Could not open 'other.iso': No such file or directory",
            "sharing violation while closing an unrelated file",
            hdd));
    }

    [Fact]
    public void CoalesceMonitorEvents_KeepsOnlyTheNewestStatsTickInABatch()
    {
        CoreEvent tick1 = MakeCoreEvent(1, CoreEventCode.StatsTick);
        CoreEvent log = MakeCoreEvent(2, CoreEventCode.None);
        CoreEvent tick2 = MakeCoreEvent(3, CoreEventCode.StatsTick);
        CoreEvent tick3 = MakeCoreEvent(4, CoreEventCode.StatsTick);
        CoreEvent config = MakeCoreEvent(5, CoreEventCode.None);

        IReadOnlyList<CoreEvent> delivered = XemuCoreSession.CoalesceMonitorEvents(
            [tick1, log, tick2, tick3, config]);

        Assert.Equal(3, delivered.Count);
        Assert.Same(log, delivered[0]);
        Assert.Same(tick3, delivered[1]);
        Assert.Same(config, delivered[2]);
    }

    [Fact]
    public void CoalesceMonitorEvents_LeavesBatchesWithoutDuplicateTicksUnchanged()
    {
        CoreEvent log = MakeCoreEvent(1, CoreEventCode.None);
        CoreEvent tick = MakeCoreEvent(2, CoreEventCode.StatsTick);
        IReadOnlyList<CoreEvent> withOneTick = [log, tick];
        IReadOnlyList<CoreEvent> logOnly = [log];

        Assert.Same(withOneTick, XemuCoreSession.CoalesceMonitorEvents(withOneTick));
        Assert.Same(logOnly, XemuCoreSession.CoalesceMonitorEvents(logOnly));
    }

    private static CoreEvent MakeCoreEvent(uint sequence, uint code)
    {
        return new CoreEvent(
            1,
            CoreEventType.Log,
            CoreEventLevel.Info,
            sequence,
            sequence * 100,
            0,
            code,
            "stats",
            "test event");
    }
}
