using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services.Patches;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins per-patch toggles, apply order and conflict detection. A conflict is
/// explained and skipped; the manager never guesses which file should win.
/// </summary>
public sealed class TitlePatchManagerTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-patch-manager-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LoadAll_ReadsOptionalMetadataAndKeepsOldFilesCompatible()
    {
        WritePatch(
            "halo.json",
            """
            {
              "titleId": "4D530002",
              "version": "1.2.3.4",
              "name": "Halo fix",
              "author": "Someone",
              "description": "Widescreen",
              "notes": "Use with the NTSC disc",
              "enabled": false,
              "order": 7,
              "writes": [{ "address": "0x1000", "bytes": "01" }]
            }
            """);
        WritePatch(
            "legacy.json",
            """
            {
              "titleId": "4D530003",
              "writes": [{ "address": "0x1000", "bytes": "02" }]
            }
            """);

        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out IReadOnlyList<string> errors);

        Assert.Empty(errors);
        Assert.Equal(2, patches.Count);
        TitlePatch halo = patches.Single(patch =>
            string.Equals(patch.FileName, "halo.json", StringComparison.Ordinal));
        Assert.Equal("Someone", halo.Author);
        Assert.Equal("Widescreen", halo.Description);
        Assert.Equal("Use with the NTSC disc", halo.Notes);
        Assert.False(halo.Enabled);
        Assert.Equal(7, halo.Order);
        Assert.False(manager.IsEnabled(halo));

        TitlePatch legacy = patches.Single(patch =>
            string.Equals(patch.FileName, "legacy.json", StringComparison.Ordinal));
        Assert.True(legacy.Enabled);
        Assert.Equal(0, legacy.Order);
        Assert.True(manager.IsEnabled(legacy));
    }

    [Fact]
    public void Toggle_PersistsByFileNameAndSurvivesEditingThePatch()
    {
        WritePatch(
            "halo.json",
            """
            {
              "titleId": "4D530002",
              "name": "Halo fix",
              "writes": [{ "address": "0x1000", "bytes": "01" }]
            }
            """);
        var manager = new TitlePatchManager(_directory);
        TitlePatch patch = Assert.Single(manager.LoadAll(out _));

        Assert.True(manager.SetEnabled(patch, false, out string problem));
        Assert.Empty(problem);

        // The user edits the patch body but keeps the file name. The toggle is
        // keyed by file, so the file stays disabled.
        WritePatch(
            "halo.json",
            """
            {
              "titleId": "4D530002",
              "name": "Halo fix edited",
              "writes": [{ "address": "0x2000", "bytes": "02" }]
            }
            """);
        var reopened = new TitlePatchManager(_directory);
        TitlePatch edited = Assert.Single(reopened.LoadAll(out _));

        Assert.False(reopened.IsEnabled(edited));
        Assert.True(File.Exists(Path.Combine(_directory, "xemu", "xgrid-patches.json")));
    }

    [Fact]
    public void Toggle_WhenTheSidecarIsCorrupt_FallsBackToTheFileDefault()
    {
        WritePatch(
            "halo.json",
            """
            {
              "titleId": "4D530002",
              "writes": [{ "address": "0x1000", "bytes": "01" }]
            }
            """);
        string sidecar = Path.Combine(_directory, "xemu", "xgrid-patches.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
        File.WriteAllText(sidecar, "{ not json");

        var manager = new TitlePatchManager(_directory);
        TitlePatch patch = Assert.Single(manager.LoadAll(out _));

        Assert.True(manager.IsEnabled(patch));
        Assert.True(manager.SetEnabled(patch, false, out _));
        Assert.False(manager.IsEnabled(patch));
    }

    [Fact]
    public void Applicable_UsesOrderThenFileNameAndSkipsDisabledPatches()
    {
        WritePatch(
            "second.json",
            """
            { "titleId": "4D530002", "order": 2, "writes": [{ "address": "0x2000", "bytes": "02" }] }
            """);
        WritePatch(
            "first.json",
            """
            { "titleId": "4D530002", "order": 1, "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        WritePatch(
            "off.json",
            """
            { "titleId": "4D530002", "order": 0, "enabled": false, "writes": [{ "address": "0x3000", "bytes": "03" }] }
            """);
        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);

        IReadOnlyList<TitlePatch> applicable = manager.Applicable(patches, out IReadOnlyList<TitlePatch> skipped);

        Assert.Equal(
            ["first.json", "second.json"],
            applicable.Select(patch => patch.FileName).ToList());
        Assert.Equal(
            ["off.json"],
            skipped.Select(patch => patch.FileName).ToList());
    }

    [Fact]
    public void Apply_WritesTheEnabledPatchesInOrder()
    {
        WritePatch(
            "second.json",
            """
            { "titleId": "4D530002", "order": 2, "writes": [{ "address": "0x2000", "bytes": "02" }] }
            """);
        WritePatch(
            "first.json",
            """
            { "titleId": "4D530002", "order": 1, "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);
        var memory = new RecordingMemory();

        TitlePatchApplyResult result = manager.Apply(memory, patches);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Applied);
        Assert.Equal([new byte[] { 0x01 }, new byte[] { 0x02 }], memory.Writes.Select(write => write.Bytes));
    }

    [Fact]
    public void LoadAll_DoesNotReportAConflictAfterTheOtherSideIsDisabled()
    {
        WritePatch(
            "a.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        WritePatch(
            "b.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "02" }] }
            """);
        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);
        TitlePatch b = patches.Single(patch =>
            string.Equals(patch.FileName, "b.json", StringComparison.Ordinal));
        Assert.True(manager.SetEnabled(b, false, out _));

        IReadOnlyList<TitlePatch> reloaded = manager.LoadAll(out _);

        Assert.All(reloaded, patch => Assert.False(patch.HasConflicts));
        IReadOnlyList<TitlePatch> applicable = manager.Applicable(reloaded, out _);
        Assert.Equal("a.json", Assert.Single(applicable).FileName);
    }

    [Fact]
    public void SetEnabled_WhenTheToggleSidecarIsNewer_DoesNotOverwriteIt()
    {
        WritePatch(
            "a.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        string sidecar = Path.Combine(_directory, "xemu", "xgrid-patches.json");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
        const string newer = """{"SchemaVersion":99}""";
        File.WriteAllText(sidecar, newer);
        var manager = new TitlePatchManager(_directory);
        TitlePatch patch = manager.LoadAll(out _)[0];

        Assert.False(manager.SetEnabled(patch, false, out string problem));

        Assert.NotEmpty(problem);
        Assert.Equal(newer, File.ReadAllText(sidecar));
    }

    [Fact]
    public void Conflicts_DetectDuplicateNamesIdenticalWritesAndDifferentOverlap()
    {
        WritePatch(
            "a.json",
            """
            {
              "titleId": "4D530002",
              "name": "Same name",
              "writes": [{ "address": "0x1000", "bytes": "01 02 03" }]
            }
            """);
        WritePatch(
            "b.json",
            """
            {
              "titleId": "4D530002",
              "name": "Same name",
              "writes": [{ "address": "0x1000", "bytes": "01 02 03" }]
            }
            """);
        WritePatch(
            "c.json",
            """
            {
              "titleId": "4D530002",
              "name": "Different overlap",
              "writes": [{ "address": "0x1002", "bytes": "FF" }]
            }
            """);
        var manager = new TitlePatchManager(_directory);

        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);

        Assert.All(patches, patch => Assert.True(patch.HasConflicts));
        Assert.Contains(patches, patch => patch.Conflicts.Any(text =>
            text.Contains("defined by both", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(patches, patch => patch.Conflicts.Any(text =>
            text.Contains("identical write sets", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(patches, patch => patch.Conflicts.Any(text =>
            text.Contains("different bytes", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Conflicts_AttachOnlyToTheMatchingPatchInstance()
    {
        TitlePatch conflicting = new()
        {
            FilePath = Path.Combine(_directory, "user", "same.json"),
            Name = "First",
            TitleId = 0x4D530002u,
            Writes = [new TitlePatchWrite { Address = 0x1000, Bytes = [0x01] }],
        };
        TitlePatch other = new()
        {
            FilePath = Path.Combine(_directory, "other", "same.json"),
            Name = "Unrelated",
            TitleId = 0x4D530002u,
            Writes = [new TitlePatchWrite { Address = 0x2000, Bytes = [0x02] }],
        };
        TitlePatch overlapping = new()
        {
            FilePath = Path.Combine(_directory, "catalog", "overlap.json"),
            Name = "Second",
            TitleId = 0x4D530002u,
            Writes = [new TitlePatchWrite { Address = 0x1000, Bytes = [0x03] }],
        };

        TitlePatchConflictReport report =
            TitlePatchConflictAnalyzer.Analyze([conflicting, other, overlapping]);

        Assert.Single(report.Conflicts);
        Assert.True(conflicting.HasConflicts);
        Assert.True(overlapping.HasConflicts);
        Assert.False(other.HasConflicts);
    }

    [Fact]
    public void Conflicts_AllowIdenticalOverlapWhenTheBytesMatch()
    {
        WritePatch(
            "a.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01 02" }] }
            """);
        WritePatch(
            "b.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1001", "bytes": "02 03" }] }
            """);
        var manager = new TitlePatchManager(_directory);

        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);

        Assert.All(patches, patch => Assert.False(patch.HasConflicts));
    }

    [Fact]
    public void Conflicts_OnlyComparePatchesThatCanRunTogether()
    {
        WritePatch(
            "one.json",
            """
            { "titleId": "4D530002", "version": "1.0.0.0", "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        WritePatch(
            "two.json",
            """
            { "titleId": "4D530002", "version": "2.0.0.0", "writes": [{ "address": "0x1000", "bytes": "02" }] }
            """);
        WritePatch(
            "other-title.json",
            """
            { "titleId": "4D530003", "writes": [{ "address": "0x1000", "bytes": "03" }] }
            """);
        var manager = new TitlePatchManager(_directory);

        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);

        Assert.All(patches, patch => Assert.False(patch.HasConflicts));
    }

    [Fact]
    public void Applicable_ResolvesAConflictWhenOneSideIsDisabled()
    {
        WritePatch(
            "a.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        WritePatch(
            "b.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "02" }] }
            """);
        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);
        TitlePatch b = patches.Single(patch =>
            string.Equals(patch.FileName, "b.json", StringComparison.Ordinal));
        Assert.True(manager.SetEnabled(b, false, out _));
        IReadOnlyList<TitlePatch> enabled = manager.LoadAll(out _);

        IReadOnlyList<TitlePatch> applicable = manager.Applicable(enabled, out IReadOnlyList<TitlePatch> skipped);

        TitlePatch only = Assert.Single(applicable);
        Assert.Equal("a.json", only.FileName);
        Assert.Contains(skipped, patch =>
            string.Equals(patch.FileName, "b.json", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_SkipsConflictedPatchesAndReportsTheCount()
    {
        WritePatch(
            "a.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        WritePatch(
            "b.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "02" }] }
            """);
        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);
        var memory = new RecordingMemory();

        TitlePatchApplyResult result = manager.Apply(memory, patches);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Applied);
        Assert.Equal(2, result.Skipped);
        Assert.Empty(memory.Writes);
    }

    [Fact]
    public void Apply_ReportsThePatchAndProblemWhenAWriteFails()
    {
        WritePatch(
            "a.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01" }, { "address": "0x1001", "bytes": "02" }] }
            """);
        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out _);
        var memory = new RecordingMemory { FailWrites = true };

        TitlePatchApplyResult result = manager.Apply(memory, patches);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.Applied);
        Assert.Equal("a", result.Failed);
        Assert.Contains("simulated write failure", result.Problem, StringComparison.Ordinal);
        Assert.Single(memory.Writes);
    }

    [Fact]
    public void LoadAll_SkipsMalformedFilesAndKeepsValidOnes()
    {
        WritePatch(
            "good.json",
            """
            { "titleId": "4D530002", "writes": [{ "address": "0x1000", "bytes": "01" }] }
            """);
        WritePatch("bad.json", "{ \"titleId\": ");

        var manager = new TitlePatchManager(_directory);
        IReadOnlyList<TitlePatch> patches = manager.LoadAll(out IReadOnlyList<string> errors);

        Assert.Single(patches);
        Assert.Single(errors);
    }

    private void WritePatch(string name, string json)
    {
        string directory = TitlePatchStore.Directory(_directory);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), json, new UTF8Encoding(false));
    }

    private sealed class RecordingMemory : ICoreMemory
    {
        public uint RamSize => 64u * 1024 * 1024;

        public List<(uint Address, byte[] Bytes)> Writes { get; } = [];

        public bool FailWrites { get; init; }

        public bool TryRead(uint address, byte[] destination, out string problem)
        {
            throw new NotSupportedException();
        }

        public bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem)
        {
            Writes.Add((address, data.ToArray()));
            if (FailWrites)
            {
                problem = "simulated write failure";
                return false;
            }

            problem = string.Empty;
            return true;
        }

        public bool TryHash(uint address, uint size, out uint hash, out string problem)
        {
            throw new NotSupportedException();
        }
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
