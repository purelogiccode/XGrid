using System;
using System.IO;
using System.Linq;
using XGrid.Frontend.Avalonia.Services.TexturePacks;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins texture pack discovery, metadata, hash-file validation, option
/// persistence and launch selection under texture-packs/&lt;TITLEID&gt;/.
/// </summary>
public sealed class TexturePackTests : IDisposable
{
    private const uint TitleId = 0x4D530004u;
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "xgrid-texture-packs-" + Guid.NewGuid().ToString("N"));

    public TexturePackTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void ScanTitle_ReadsMetadataCountsAndSelection()
    {
        var catalog = new TexturePackCatalog(_directory);
        string titleDir = catalog.TitleDirectory(TitleId);
        string alpha = Path.Combine(titleDir, "alpha-pack");
        string zeta = Path.Combine(titleDir, "zeta");
        Directory.CreateDirectory(Path.Combine(alpha, "nested"));
        Directory.CreateDirectory(zeta);
        File.WriteAllText(
            Path.Combine(alpha, "pack.json"),
            """
            {
              "name": "Halo HD",
              "author": "Jane",
              "version": "1.2",
              "description": "Menu art"
            }
            """);
        File.WriteAllBytes(Path.Combine(alpha, "0123456789ABCDEF.png"), []);
        File.WriteAllBytes(Path.Combine(alpha, "nested", "abcdef0123456789.dds"), []);
        File.WriteAllBytes(Path.Combine(alpha, "not-a-hash.png"), []);
        File.WriteAllText(Path.Combine(alpha, "readme.txt"), "notes");

        Assert.True(catalog.SaveSelections(TitleId, ["alpha-pack"], dumpTextures: true, out string problem), problem);

        TexturePackScanResult scan = catalog.ScanTitle(TitleId);
        Assert.Empty(scan.Problems);
        Assert.True(scan.DumpTextures);
        Assert.Single(scan.EnabledFolders);
        Assert.Contains("alpha-pack", scan.EnabledFolders);
        Assert.Equal(2, scan.Packs.Count);
        TexturePackEntry first = scan.Packs[0];
        Assert.Equal("alpha-pack", first.FolderName);
        Assert.Equal("Halo HD", first.Name);
        Assert.Equal("Jane", first.Author);
        Assert.Equal("1.2", first.Version);
        Assert.Equal("Menu art", first.Description);
        Assert.Equal(2, first.TextureCount);
        Assert.Equal(1, first.IgnoredImageCount);
        Assert.Contains(first.Problems, issue => issue.Contains("not 16 hex-digit", StringComparison.Ordinal));

        TexturePackEntry second = scan.Packs[1];
        Assert.Equal("zeta", second.FolderName);
        Assert.Equal("zeta", second.Name);
        Assert.Equal(0, second.TextureCount);
        Assert.Empty(second.Problems);

        var reopened = new TexturePackCatalog(_directory);
        TexturePackScanResult again = reopened.ScanTitle(TitleId);
        Assert.True(again.DumpTextures);
        Assert.Contains("alpha-pack", again.EnabledFolders);
        Assert.DoesNotContain("zeta", again.EnabledFolders);

        string json = File.ReadAllText(catalog.SelectionFile(TitleId));
        Assert.Contains("\"titleId\": \"4D530004\"", json, StringComparison.Ordinal);
        Assert.Contains("\"dump\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"alpha-pack\"", json, StringComparison.Ordinal);

        Assert.False(catalog.SaveSelections(TitleId, ["../bad"], false, out string badProblem));
        Assert.Contains("invalid", badProblem, StringComparison.OrdinalIgnoreCase);
        string[] tooMany = [.. Enumerable.Range(0, TexturePackCatalog.MaxActivePacks + 1)
            .Select(static index => "pack-" + index)];
        Assert.False(catalog.SaveSelections(TitleId, tooMany, false, out string limitProblem));
        Assert.Contains("At most", limitProblem, StringComparison.Ordinal);

        Assert.True(catalog.SaveSelections(TitleId, [], false, out _));
        Assert.False(File.Exists(catalog.SelectionFile(TitleId)));
    }

    [Fact]
    public void ScanTitle_ReportsDamagedSelectionAndMissingPacks()
    {
        var catalog = new TexturePackCatalog(_directory);
        string titleDir = catalog.TitleDirectory(TitleId);
        string alpha = Path.Combine(titleDir, "alpha-pack");
        Directory.CreateDirectory(alpha);
        File.WriteAllBytes(Path.Combine(alpha, "0123456789abcdef.png"), []);
        File.WriteAllText(
            catalog.SelectionFile(TitleId),
            """{"titleId":"4D539999","packs":["alpha-pack"],"dump":true}""");

        TexturePackScanResult wrongTitle = catalog.ScanTitle(TitleId);
        Assert.Contains(wrongTitle.Problems, issue => issue.Contains("another title id", StringComparison.Ordinal));
        Assert.Empty(wrongTitle.EnabledFolders);
        Assert.False(wrongTitle.DumpTextures);
        Assert.Single(wrongTitle.Packs);

        File.WriteAllText(
            catalog.SelectionFile(TitleId),
            """{"titleId":"4D530004","packs":["alpha-pack","missing"],"dump":true}""");
        TexturePackScanResult missing = catalog.ScanTitle(TitleId);
        Assert.Contains("alpha-pack", missing.EnabledFolders);
        Assert.True(missing.DumpTextures);
        Assert.Contains(missing.Problems, issue => issue.Contains("missing pack 'missing'", StringComparison.Ordinal));

        File.WriteAllText(
            Path.Combine(alpha, "pack.json"),
            """{"name": 7, "author": "Still readable"}""");
        TexturePackScanResult metadata = catalog.ScanTitle(TitleId);
        Assert.Equal("alpha-pack", Assert.Single(metadata.Packs).Name);
        Assert.Equal("Still readable", metadata.Packs[0].Author);

        File.WriteAllText(catalog.SelectionFile(TitleId), "{ not json");
        TexturePackScanResult damaged = catalog.ScanTitle(TitleId);
        Assert.Contains(damaged.Problems, issue => issue.Contains("could not be read", StringComparison.Ordinal));
        Assert.Empty(damaged.EnabledFolders);

        File.WriteAllText(catalog.SelectionFile(TitleId), "[]");
        TexturePackScanResult notObject = catalog.ScanTitle(TitleId);
        Assert.Contains(notObject.Problems, issue => issue.Contains("missing its title id", StringComparison.Ordinal));
    }

    [Fact]
    public void LoadSelectionsForLaunch_ReturnsEnabledDirectoriesAndDumpFolder()
    {
        var catalog = new TexturePackCatalog(_directory);
        string titleDir = catalog.TitleDirectory(TitleId);
        string alpha = Path.Combine(titleDir, "alpha");
        string beta = Path.Combine(titleDir, "beta");
        Directory.CreateDirectory(alpha);
        Directory.CreateDirectory(beta);
        File.WriteAllBytes(Path.Combine(alpha, "0123456789abcdef.png"), []);
        File.WriteAllBytes(Path.Combine(beta, "fedcba9876543210.dds"), []);
        Assert.True(catalog.SaveSelections(TitleId, ["beta", "alpha"], dumpTextures: true, out _));

        TexturePackLaunchSelection selection =
            TexturePackCatalog.LoadSelectionsForLaunch(_directory, TitleId);
        Assert.Equal([alpha, beta], selection.PackDirectories);
        Assert.Equal(catalog.DumpDirectory(TitleId), selection.DumpDirectory);

        Assert.True(catalog.SaveSelections(TitleId, [], dumpTextures: true, out _));
        TexturePackLaunchSelection dumpOnly =
            TexturePackCatalog.LoadSelectionsForLaunch(_directory, TitleId);
        Assert.Empty(dumpOnly.PackDirectories);
        Assert.Equal(catalog.DumpDirectory(TitleId), dumpOnly.DumpDirectory);

        Assert.Empty(TexturePackCatalog.LoadSelectionsForLaunch(_directory, 0).PackDirectories);
        Assert.Equal(string.Empty, TexturePackCatalog.LoadSelectionsForLaunch(_directory, 0).DumpDirectory);
        Assert.False(catalog.SaveSelections(0, ["alpha"], false, out string zeroProblem));
        Assert.Contains("title id", zeroProblem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SaveSelections_RejectsNewlinesAndNonStringPackEntries()
    {
        var catalog = new TexturePackCatalog(_directory);
        string titleDir = catalog.TitleDirectory(TitleId);
        Directory.CreateDirectory(Path.Combine(titleDir, "pack"));
        Assert.False(catalog.SaveSelections(TitleId, ["pack\nname"], false, out _));

        File.WriteAllText(
            catalog.SelectionFile(TitleId),
            """{"titleId":"4D530004","packs":["pack",7],"dump":false}""");
        TexturePackScanResult scan = catalog.ScanTitle(TitleId);
        Assert.Contains(scan.Problems, issue => issue.Contains("non-string pack", StringComparison.Ordinal));
        Assert.Contains("pack", scan.EnabledFolders);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
