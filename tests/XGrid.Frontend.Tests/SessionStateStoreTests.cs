using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the automatic session sidecar: it records which core build and title
/// wrote the snapshot so a later launch never loads an incompatible state.
/// </summary>
public sealed class SessionStateStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-session-state-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveThenLoad_RoundTripsTheMetadata()
    {
        var store = new SessionStateStore(_directory);
        var metadata = new SessionStateMetadata
        {
            CoreVersion = "0.8.139",
            CoreBuild = "abc123",
            CorePath = Path.Combine(_directory, "XGridCore.exe"),
            TitleId = 0x4D530004,
            Title = "Halo",
            DiscPath = Path.Combine(_directory, "halo.iso"),
            HddPath = Path.Combine(_directory, "xbox_hdd.qcow2"),
            SnapshotName = SessionSnapshotNames.Backup,
            SavedAtUtc = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
        };

        Assert.True(store.Save(metadata));
        Assert.True(store.TryLoad(out SessionStateMetadata loaded));

        Assert.Equal(metadata.SchemaVersion, loaded.SchemaVersion);
        Assert.Equal(metadata.CoreVersion, loaded.CoreVersion);
        Assert.Equal(metadata.CoreBuild, loaded.CoreBuild);
        Assert.Equal(metadata.CorePath, loaded.CorePath);
        Assert.Equal(metadata.TitleId, loaded.TitleId);
        Assert.Equal(metadata.Title, loaded.Title);
        Assert.Equal(metadata.DiscPath, loaded.DiscPath);
        Assert.Equal(metadata.HddPath, loaded.HddPath);
        Assert.Equal(metadata.SnapshotName, loaded.SnapshotName);
        Assert.Equal(metadata.SavedAtUtc, loaded.SavedAtUtc);
    }

    [Fact]
    public void Save_WhenTheTemporaryPathIsBlocked_ReturnsFalseAndKeepsThePreviousSidecar()
    {
        var store = new SessionStateStore(_directory);
        var previous = new SessionStateMetadata { Title = "previous" };
        Assert.True(store.Save(previous));

        Directory.CreateDirectory(store.FilePath + ".tmp");
        Assert.False(store.Save(new SessionStateMetadata { Title = "replacement" }));

        Assert.True(store.TryLoad(out SessionStateMetadata loaded));
        Assert.Equal("previous", loaded.Title);
    }

    [Fact]
    public void Load_AcceptsAVersionOneSidecarWithoutAGeneration()
    {
        var store = new SessionStateStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(
            store.FilePath,
            """
            {
              "SchemaVersion": 1,
              "CoreVersion": "0.8.139",
              "Title": "Halo"
            }
            """);

        Assert.True(store.TryLoad(out SessionStateMetadata loaded));
        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal(string.Empty, loaded.SnapshotName);
        Assert.Null(loaded.DescribeIncompatibility("0.8.139", 0, string.Empty));
    }

    [Fact]
    public void Save_LeavesNoTemporaryFileBehind()
    {
        var store = new SessionStateStore(_directory);

        store.Save(new SessionStateMetadata());

        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Load_WhenTheSidecarIsMissing_ReturnsFalse()
    {
        Assert.False(new SessionStateStore(_directory).TryLoad(out _));
    }

    [Fact]
    public void Load_WhenTheSidecarIsCorrupt_ReturnsFalse()
    {
        var store = new SessionStateStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{ this is not json");

        Assert.False(store.TryLoad(out _));
    }

    [Fact]
    public void Load_WhenTheSidecarIsTruncated_ReturnsFalse()
    {
        var store = new SessionStateStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{\"SchemaVersion\":2,\"Title\":");

        Assert.False(store.TryLoad(out _));
    }

    [Fact]
    public void Load_WhenTheSchemaIsNewer_ReturnsFalse()
    {
        var store = new SessionStateStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{\"SchemaVersion\":99,\"Title\":\"future\"}");

        Assert.False(store.TryLoad(out _));
    }

    [Fact]
    public void Load_IgnoresAPartialTemporaryWriteAfterPowerLoss()
    {
        var store = new SessionStateStore(_directory);
        Assert.True(store.Save(new SessionStateMetadata { Title = "committed" }));

        // A power loss between writing the inactive sidecar and renaming it
        // leaves a partial .tmp file; the previous sidecar remains the commit
        // point and must still load.
        File.WriteAllText(store.FilePath + ".tmp", "{\"SchemaVersion\":2,\"Title\":\"partial\"");

        Assert.True(store.TryLoad(out SessionStateMetadata loaded));
        Assert.Equal("committed", loaded.Title);

        store.Delete();
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Delete_RemovesTheSidecar()
    {
        var store = new SessionStateStore(_directory);
        store.Save(new SessionStateMetadata());

        store.Delete();

        Assert.False(store.Exists);
    }

    [Fact]
    public void DescribeIncompatibility_RejectsADifferentCoreVersion()
    {
        var metadata = new SessionStateMetadata { CoreVersion = "0.8.139" };

        string? problem = metadata.DescribeIncompatibility("0.8.140", 0, string.Empty);

        Assert.NotNull(problem);
        Assert.Contains("0.8.139", problem, StringComparison.Ordinal);
        Assert.Contains("0.8.140", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeIncompatibility_RejectsADifferentCoreBuild()
    {
        var metadata = new SessionStateMetadata
        {
            CoreVersion = "0.8.139",
            CoreBuild = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        };

        string? problem = metadata.DescribeIncompatibility(
            "0.8.139",
            0,
            string.Empty,
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");

        Assert.NotNull(problem);
        Assert.Contains("aaaaaaaaaaaa", problem, StringComparison.Ordinal);
        Assert.Contains("bbbbbbbbbbbb", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeIncompatibility_AllowsALegacySidecarWithoutABuild()
    {
        var metadata = new SessionStateMetadata
        {
            CoreVersion = "0.8.139",
            CoreBuild = string.Empty,
        };

        Assert.Null(metadata.DescribeIncompatibility(
            "0.8.139",
            0,
            string.Empty,
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"));
    }

    [Fact]
    public void DescribeIncompatibility_RejectsADifferentTitle()
    {
        var metadata = new SessionStateMetadata
        {
            TitleId = 0x4D530004,
            Title = "Halo",
        };

        string? problem = metadata.DescribeIncompatibility("0.8.139", 0x4D530005, string.Empty);

        Assert.NotNull(problem);
        Assert.Contains("Halo", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeIncompatibility_AllowsADashboardLaunchForAGameSnapshot()
    {
        var metadata = new SessionStateMetadata
        {
            CoreVersion = "0.8.139",
            TitleId = 0x4D530004,
            HddPath = Path.Combine(_directory, "xbox_hdd.qcow2"),
        };

        Assert.Null(metadata.DescribeIncompatibility(
            "0.8.139",
            0,
            Path.Combine(_directory, "xbox_hdd.qcow2")));
    }

    [Fact]
    public void DescribeIncompatibility_RejectsAnUnknownSessionGeneration()
    {
        var metadata = new SessionStateMetadata { SnapshotName = "xgrid-session-old" };

        string? problem = metadata.DescribeIncompatibility("0.8.139", 0, string.Empty);

        Assert.NotNull(problem);
        Assert.Contains("unknown snapshot", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeIncompatibility_RejectsADifferentHardDisk()
    {
        var metadata = new SessionStateMetadata
        {
            HddPath = Path.Combine(_directory, "one.qcow2"),
        };

        string? problem = metadata.DescribeIncompatibility(
            "0.8.139",
            0,
            Path.Combine(_directory, "two.qcow2"));

        Assert.NotNull(problem);
        Assert.Contains("hard-disk", problem, StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
