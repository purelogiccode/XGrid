using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the per-title save-state sidecar: versioned metadata, atomic writes,
/// corrupt-file recovery and the compatibility checks used before a load.
/// </summary>
public sealed class SaveStateMetadataStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-slot-state-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveThenLoad_RoundTripsEveryField()
    {
        var store = new SaveStateMetadataStore(_directory);
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-4D530002-1",
            TitleId = 0x4D530002,
            XbeVersion = 0x01020304,
            Title = "Halo",
            Slot = 1,
            Label = "Before the bridge",
            StoreFingerprint = "0123456789abcdef",
            StorePath = Path.Combine(_directory, "xbox_hdd.qcow2"),
            CoreVersion = "0.8.139",
            CoreBuild = "abcdef0123456789",
            DiscPath = Path.Combine(_directory, "halo.iso"),
            HddPath = Path.Combine(_directory, "xbox_hdd.qcow2"),
            PreviewPath = Path.Combine(_directory, "preview.png"),
            SavedAtUtc = new DateTimeOffset(2026, 12, 11, 12, 30, 0, TimeSpan.Zero),
            SnapshotBytes = 42 * 1024 * 1024,
        };
        var catalog = new SaveStateCatalog();
        catalog.Items.Add(entry);

        Assert.True(store.Save(catalog));
        Assert.True(store.TryLoad(out SaveStateCatalog loaded, out string problem));
        Assert.Empty(problem);

        SaveStateEntry actual = Assert.Single(loaded.Items);
        Assert.Equal(entry.SnapshotName, actual.SnapshotName);
        Assert.Equal(entry.TitleId, actual.TitleId);
        Assert.Equal(entry.XbeVersion, actual.XbeVersion);
        Assert.Equal(entry.Title, actual.Title);
        Assert.Equal(entry.Slot, actual.Slot);
        Assert.Equal(entry.Label, actual.Label);
        Assert.Equal(entry.DisplayLabel, actual.DisplayLabel);
        Assert.Equal(entry.StoreFingerprint, actual.StoreFingerprint);
        Assert.Equal(entry.StorePath, actual.StorePath);
        Assert.Equal(entry.CoreVersion, actual.CoreVersion);
        Assert.Equal(entry.CoreBuild, actual.CoreBuild);
        Assert.Equal(entry.DiscPath, actual.DiscPath);
        Assert.Equal(entry.HddPath, actual.HddPath);
        Assert.Equal(entry.PreviewPath, actual.PreviewPath);
        Assert.Equal(entry.SavedAtUtc, actual.SavedAtUtc);
        Assert.Equal(entry.SnapshotBytes, actual.SnapshotBytes);
    }

    [Fact]
    public void Save_UsesTheDocumentedPathAndLeavesNoTemporaryFile()
    {
        var store = new SaveStateMetadataStore(_directory);

        Assert.True(store.Save(new SaveStateCatalog()));

        Assert.Equal(Path.Combine(_directory, "xemu", "xgrid-slots.json"), store.FilePath);
        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Load_WhenMissing_IsAnEmptyCatalog()
    {
        var store = new SaveStateMetadataStore(_directory);

        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out string problem));
        Assert.Empty(catalog.Items);
        Assert.Empty(problem);
        Assert.False(store.Exists);
    }

    [Fact]
    public void Load_WhenCorrupt_ReportsAndPreservesTheFile()
    {
        var store = new SaveStateMetadataStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{ this is not json");

        Assert.False(store.TryLoad(out SaveStateCatalog catalog, out string problem));
        Assert.Empty(catalog.Items);
        Assert.NotEmpty(problem);
        Assert.True(File.Exists(Path.Combine(_directory, "xemu", "xgrid-slots.corrupt.json")));
    }

    [Fact]
    public void Load_WhenTheSchemaIsNewer_IsRefused()
    {
        var store = new SaveStateMetadataStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{\"SchemaVersion\":99,\"Entries\":[]}");

        Assert.False(store.TryLoad(out _, out string problem));
        Assert.Contains("newer", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Save_WhenTheTemporaryPathIsBlocked_KeepsThePreviousSidecar()
    {
        var store = new SaveStateMetadataStore(_directory);
        var first = new SaveStateCatalog();
        first.Items.Add(new SaveStateEntry { SnapshotName = "first", Title = "previous" });
        Assert.True(store.Save(first));

        Directory.CreateDirectory(store.FilePath + ".tmp");
        var replacement = new SaveStateCatalog();
        replacement.Items.Add(new SaveStateEntry { SnapshotName = "second", Title = "replacement" });
        Assert.False(store.Save(replacement));

        Assert.True(store.TryLoad(out SaveStateCatalog loaded, out _));
        SaveStateEntry entry = Assert.Single(loaded.Items);
        Assert.Equal("first", entry.SnapshotName);
    }

    [Fact]
    public void Upsert_ReplacesByNameAndKeepsOtherTitles()
    {
        var store = new SaveStateMetadataStore(_directory);
        Assert.True(store.Upsert(new SaveStateEntry { SnapshotName = "a", Title = "one" }));
        Assert.True(store.Upsert(new SaveStateEntry { SnapshotName = "b", Title = "two" }));
        Assert.True(store.Upsert(new SaveStateEntry { SnapshotName = "a", Title = "updated" }));

        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out _));
        Assert.Equal(2, catalog.Items.Count);
        Assert.Equal("updated", catalog.Find("a")!.Title);
    }

    [Fact]
    public void Normalize_KeepsTheNewestDuplicate()
    {
        var store = new SaveStateMetadataStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(
            store.FilePath,
            """
            {
              "SchemaVersion": 1,
              "Entries": [
                { "SnapshotName": "same", "Title": "old", "SavedAtUtc": "2026-01-01T00:00:00+00:00" },
                { "SnapshotName": "same", "Title": "new", "SavedAtUtc": "2026-02-01T00:00:00+00:00" }
              ]
            }
            """);

        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out _));
        SaveStateEntry entry = Assert.Single(catalog.Items);
        Assert.Equal("new", entry.Title);
    }

    [Fact]
    public void Load_WhenEntriesAreNull_IsAnEmptyCatalog()
    {
        var store = new SaveStateMetadataStore(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{\"SchemaVersion\":1,\"Entries\":null}");

        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out _));
        Assert.Empty(catalog.Items);
    }

    [Fact]
    public void Remove_RemovesTheEntryAndCanRunWhenTheFileIsMissing()
    {
        var store = new SaveStateMetadataStore(_directory);
        Assert.True(store.Upsert(new SaveStateEntry { SnapshotName = "a" }));

        Assert.True(store.Remove("a"));
        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out _));
        Assert.Empty(catalog.Items);
        Assert.False(store.Remove("missing"));
    }

    [Fact]
    public void Remove_WhenTheSchemaIsNewer_DoesNotOverwriteTheFile()
    {
        var store = new SaveStateMetadataStore(_directory);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        const string newer = """{"SchemaVersion":99,"Entries":[{"SnapshotName":"a"}]}""";
        File.WriteAllText(store.FilePath, newer);

        Assert.False(store.Remove("a"));
        Assert.Equal(newer, File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void RenamePreviewAndSize_UpdateTheStoredEntry()
    {
        var store = new SaveStateMetadataStore(_directory);
        Assert.True(store.Upsert(new SaveStateEntry { SnapshotName = "a", Label = "old" }));

        Assert.True(store.TryRename("a", "  new label  ", out _));
        Assert.True(store.UpdatePreview("a", @"D:\previews\a.png"));
        Assert.True(store.UpdateSize("a", 12345));

        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out _));
        SaveStateEntry entry = Assert.Single(catalog.Items);
        Assert.Equal("new label", entry.Label);
        Assert.Equal(@"D:\previews\a.png", entry.PreviewPath);
        Assert.Equal(12345, entry.SnapshotBytes);

        Assert.False(store.TryRename("missing", "x", out string problem));
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void DescribeIncompatibility_RejectsAnotherTitleStoreOrCore()
    {
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-4D530002-1",
            TitleId = 0x4D530002,
            Title = "Halo",
            CoreVersion = "0.8.139",
            CoreBuild = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            StoreFingerprint = "1111111111111111",
        };

        Assert.NotNull(entry.DescribeIncompatibility(
            "0.8.140",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            0x4D530002,
            "1111111111111111"));
        Assert.NotNull(entry.DescribeIncompatibility(
            "0.8.139",
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            0x4D530002,
            "1111111111111111"));
        Assert.NotNull(entry.DescribeIncompatibility(
            "0.8.139",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            0x4D530003,
            "1111111111111111"));
        Assert.NotNull(entry.DescribeIncompatibility(
            "0.8.139",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            0x4D530002,
            "2222222222222222"));
        Assert.Null(entry.DescribeIncompatibility(
            "0.8.139",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            0x4D530002,
            "1111111111111111"));
    }

    [Fact]
    public void DescribeIncompatibility_RejectsADashboardStateInAGame()
    {
        var entry = new SaveStateEntry { SnapshotName = "xgrid-slot-1", TitleId = 0 };

        Assert.NotNull(entry.DescribeIncompatibility("", "", 0x4D530002, ""));
        Assert.Null(entry.DescribeIncompatibility("", "", 0, ""));
    }

    [Fact]
    public void DescribeIncompatibility_AllowsLegacyRowsWithoutAFingerprint()
    {
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-1",
            StorePath = Path.Combine(_directory, "one.qcow2"),
        };

        Assert.Null(entry.DescribeIncompatibility(
            string.Empty,
            string.Empty,
            0,
            string.Empty,
            Path.Combine(_directory, "one.qcow2")));
        Assert.NotNull(entry.DescribeIncompatibility(
            string.Empty,
            string.Empty,
            0,
            string.Empty,
            Path.Combine(_directory, "two.qcow2")));
    }

    [Fact]
    public void Load_WhenAnEntryIsNull_SkipsIt()
    {
        var store = new SaveStateMetadataStore(_directory);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, """{"SchemaVersion":1,"Entries":[null]}""");

        Assert.True(store.TryLoad(out SaveStateCatalog catalog, out string problem));

        Assert.Empty(problem);
        Assert.Empty(catalog.Items);
    }

    [Fact]
    public void Upsert_WhenTheSchemaIsNewer_DoesNotOverwriteTheFile()
    {
        var store = new SaveStateMetadataStore(_directory);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        const string newer = """{"SchemaVersion":99,"Entries":[]}""";
        File.WriteAllText(store.FilePath, newer);

        Assert.False(store.TryLoad(out _, out _));
        Assert.False(store.Upsert(new SaveStateEntry { SnapshotName = "xgrid-slot-1" }));
        Assert.Equal(newer, File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void DescribeIncompatibility_RejectsAnotherXbeVersion()
    {
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-4D530002-1",
            TitleId = 0x4D530002,
            XbeVersion = 0x01020304,
        };

        Assert.NotNull(entry.DescribeIncompatibility(
            string.Empty, string.Empty, 0x4D530002, string.Empty, xbeVersion: 0x01020305));
        Assert.Null(entry.DescribeIncompatibility(
            string.Empty, string.Empty, 0x4D530002, string.Empty, xbeVersion: 0x01020304));
        Assert.Null(entry.DescribeIncompatibility(
            string.Empty, string.Empty, 0x4D530002, string.Empty, xbeVersion: 0));
    }

    [Fact]
    public void DisplayLabel_FallsBackToTheSlotName()
    {
        Assert.Equal("Slot 2", new SaveStateEntry { SnapshotName = "xgrid-slot-2" }.DisplayLabel);
        Assert.Equal("xgrid-session", new SaveStateEntry { SnapshotName = "xgrid-session" }.DisplayLabel);
        Assert.Equal(
            "My label",
            new SaveStateEntry { SnapshotName = "xgrid-slot-2", Label = " My label " }.DisplayLabel);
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
