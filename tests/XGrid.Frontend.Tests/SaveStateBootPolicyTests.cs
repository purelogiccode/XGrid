using System;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the pre-launch check for "boot with last save state" and the pure
/// store-fingerprint helper used by the manager and the load validation.
/// </summary>
public sealed class SaveStateBootPolicyTests
{
    [Fact]
    public void DescribeMismatch_AcceptsTheSameTitle()
    {
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-4D530002-1",
            TitleId = 0x4D530002,
        };

        Assert.Null(SaveStateBootPolicy.DescribeMismatch(0x4D530002, entry));
    }

    [Fact]
    public void DescribeMismatch_RejectsAnotherTitle()
    {
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-4D530002-1",
            TitleId = 0x4D530002,
        };

        string? problem = SaveStateBootPolicy.DescribeMismatch(0x4D530003, entry);

        Assert.NotNull(problem);
        Assert.Contains("different title", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeMismatch_RejectsARecordWithoutASnapshot()
    {
        var entry = new SaveStateEntry { TitleId = 0x4D530002 };

        Assert.NotNull(SaveStateBootPolicy.DescribeMismatch(0x4D530002, entry));
    }

    [Fact]
    public void StoreFingerprint_IsStableForTheSamePath()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xgrid-store.qcow2");

        string first = SaveStateStoreFingerprint.Compute(path);
        string second = SaveStateStoreFingerprint.Compute(path);

        Assert.Equal(first, second);
        Assert.Equal(16, first.Length);
        Assert.NotEqual(first, SaveStateStoreFingerprint.Compute(path + ".other"), StringComparer.Ordinal);
    }

    [Fact]
    public void StoreFingerprint_IgnoresCaseOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(
            SaveStateStoreFingerprint.Compute(@"C:\Games\xbox_hdd.qcow2"),
            SaveStateStoreFingerprint.Compute(@"c:\games\XBOX_HDD.qcow2"));
    }

    [Fact]
    public void ResolveStorePath_UsesTheHddForQcow2AndTheDedicatedStoreForRaw()
    {
        var qcow2 = new XemuLaunchSettings
        {
            HddPath = @"D:\Games\xbox_hdd.qcow2",
            HddFormat = "qcow2",
            SnapshotStorePath = @"D:\Data\xbox_snapshots.qcow2",
        };
        var raw = new XemuLaunchSettings
        {
            HddPath = @"D:\Games\xbox_hdd.img",
            HddFormat = "raw",
            SnapshotStorePath = @"D:\Data\xbox_snapshots.qcow2",
        };
        var chihiro = new XemuLaunchSettings
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroSnapshotStorePath = @"D:\Data\chihiro_snapshots.qcow2",
        };
        var core2 = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"D:\Data\xemu",
            HddPath = @"D:\Games\xbox_hdd.qcow2",
            HddFormat = "qcow2",
        };

        Assert.Equal(qcow2.HddPath, SaveStateStoreFingerprint.ResolveStorePath(qcow2));
        Assert.Equal(raw.SnapshotStorePath, SaveStateStoreFingerprint.ResolveStorePath(raw));
        Assert.Equal(
            chihiro.ChihiroSnapshotStorePath,
            SaveStateStoreFingerprint.ResolveStorePath(chihiro));
        Assert.Equal(
            System.IO.Path.Combine(core2.WorkingDirectory, XemuLaunchSettings.Core2StateDirectoryName),
            SaveStateStoreFingerprint.ResolveStorePath(core2));
    }
}
