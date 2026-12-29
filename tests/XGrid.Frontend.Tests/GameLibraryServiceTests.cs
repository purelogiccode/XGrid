using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins recursive library discovery, filtering and ordering.</summary>
public sealed class GameLibraryServiceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-library-tests", Guid.NewGuid().ToString("N"));

    public GameLibraryServiceTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Theory]
    [InlineData("game.iso", true)]
    [InlineData("game.ISO", true)]
    [InlineData("game.xiso", true)]
    [InlineData("game.chd", true)]
    [InlineData("game.cci", true)]
    [InlineData("game.1.cci", true)]
    [InlineData("game.2.cci", false)]
    [InlineData("game.12.cci", false)]
    [InlineData("game.01.cci", true)]
    [InlineData("game.zar", true)]
    [InlineData("game.xbe", true)]
    [InlineData("game.m3u", true)]
    [InlineData("game.m3u8", true)]
    [InlineData("game.zip", false)]
    [InlineData("game.txt", false)]
    [InlineData("game", false)]
    public void IsGameCandidate_UsesTheSupportedExtensionList(string name, bool expected)
    {
        Assert.Equal(expected, GameLibraryService.IsGameCandidate(name));
    }

    [Fact]
    public void Scan_FindsSupportedFilesRecursivelyAndPrettifiesTitles()
    {
        string games = Path.Combine(_root, "games");
        Directory.CreateDirectory(Path.Combine(games, "nested"));
        File.WriteAllBytes(Path.Combine(games, "halo_2.iso"), [0]);
        File.WriteAllBytes(Path.Combine(games, "nested", "panzer.drag.oon.chd"), [0]);
        File.WriteAllText(Path.Combine(games, "readme.txt"), "not a game");

        List<GameEntry> entries = GameLibraryService.Scan([games]);

        Assert.Equal(2, entries.Count);
        Assert.Equal(["halo 2", "panzer drag oon"], entries.ConvertAll(entry => entry.Title));
        Assert.Equal(GameFormat.Iso, entries[0].Format);
        Assert.Equal(GameFormat.Chd, entries[1].Format);
    }

    [Fact]
    public void Scan_UsesTheChihiroCoverFolderForBinEntries()
    {
        string games = Path.Combine(_root, "games");
        string xboxCovers = Path.Combine(_root, "xbox-covers");
        string chihiroCovers = Path.Combine(_root, "chihiro-covers");
        _ = Directory.CreateDirectory(games);
        _ = Directory.CreateDirectory(xboxCovers);
        _ = Directory.CreateDirectory(chihiroCovers);
        string xboxGame = Path.Combine(games, "Halo.iso");
        string chihiroGame = Path.Combine(games, "OutRun 2 (World).bin");
        File.WriteAllBytes(xboxGame, [0]);
        File.WriteAllBytes(chihiroGame, [0]);
        string xboxCover = Path.Combine(xboxCovers, "Halo.png");
        string chihiroCover = Path.Combine(chihiroCovers, "OutRun 2 (World).png");
        File.WriteAllBytes(xboxCover, [0]);
        File.WriteAllBytes(chihiroCover, [0]);

        List<GameEntry> entries = GameLibraryService.Scan(
            [games],
            xboxCovers,
            resolveTitleIds: false,
            chihiroCoversDirectory: chihiroCovers);

        GameEntry xbox = Assert.Single(entries, entry => !entry.IsChihiro);
        GameEntry chihiro = Assert.Single(entries, entry => entry.IsChihiro);
        Assert.Equal(xboxCover, xbox.CoverPath);
        Assert.Equal(chihiroCover, chihiro.CoverPath);
    }

    [Fact]
    public void Scan_DeduplicatesTheSameImageReachedThroughOverlappingFolders()
    {
        File.WriteAllBytes(Path.Combine(_root, "game.iso"), [0]);

        List<GameEntry> entries = GameLibraryService.Scan([_root, Path.Combine(_root, ".")]);

        Assert.Single(entries);
    }

    [Fact]
    public void Scan_ListsAnExtractedGameFolderOnceInsteadOfItsDefaultXbe()
    {
        string folder = Path.Combine(_root, "Halo Folder");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "default.xbe"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(folder, "level.bin"), [4, 5]);
        string loose = Path.Combine(folder, "tool.xbe");
        File.WriteAllBytes(loose, [6]);

        List<GameEntry> entries = GameLibraryService.Scan([_root], resolveTitleIds: false);

        GameEntry entry = Assert.Single(entries, candidate => candidate.Format == GameFormat.Folder);
        Assert.Equal(folder, entry.Path);
        Assert.Equal("Halo Folder", entry.Title);
        Assert.True(entry.IsLaunchable);
        Assert.Equal(folder, entry.Folder);
        Assert.Equal(6, entry.SizeBytesValue);

        GameEntry looseEntry = Assert.Single(entries, candidate => candidate.Format == GameFormat.Xbe);
        Assert.Equal(loose, looseEntry.Path);
        Assert.DoesNotContain(
            entries,
            candidate => candidate.Path.EndsWith("default.xbe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Scan_DeduplicatesAGameFolderReachedThroughOverlappingFolders()
    {
        string folder = Path.Combine(_root, "Overlapping Game");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "default.xbe"), [1]);

        List<GameEntry> entries = GameLibraryService.Scan([_root, folder], resolveTitleIds: false);

        Assert.Single(entries, candidate => candidate.Format == GameFormat.Folder);
    }

    [Fact]
    public void IsGameCandidate_RecognizesOnlyGameFoldersWithDefaultXbe()
    {
        string gameFolder = Path.Combine(_root, "Folder Game");
        string plainFolder = Path.Combine(_root, "Plain Folder");
        Directory.CreateDirectory(gameFolder);
        Directory.CreateDirectory(plainFolder);
        File.WriteAllBytes(Path.Combine(gameFolder, "default.xbe"), [1]);

        Assert.True(GameLibraryService.IsGameCandidate(gameFolder));
        Assert.False(GameLibraryService.IsGameCandidate(plainFolder));
    }

    [Fact]
    public void Scan_ListsASplitCciSetOnceUnderItsBaseName()
    {
        File.WriteAllBytes(Path.Combine(_root, "halo.1.cci"), [0]);
        File.WriteAllBytes(Path.Combine(_root, "halo.2.cci"), [0]);

        List<GameEntry> entries = GameLibraryService.Scan([_root]);

        GameEntry entry = Assert.Single(entries);
        Assert.Equal(GameFormat.Cci, entry.Format);
        Assert.Equal("halo", entry.Title);
    }

    [Fact]
    public void Scan_SkipsMissingBlankAndNullFolders()
    {
        List<GameEntry> entries = GameLibraryService.Scan(
            [null!, string.Empty, "   ", Path.Combine(_root, "missing")]);

        Assert.Empty(entries);
    }

    [Fact]
    public void Scan_SortsByTitleIgnoringCase()
    {
        File.WriteAllBytes(Path.Combine(_root, "zeta.iso"), [0]);
        File.WriteAllBytes(Path.Combine(_root, "Alpha.iso"), [0]);
        File.WriteAllBytes(Path.Combine(_root, "beta.iso"), [0]);

        List<GameEntry> entries = GameLibraryService.Scan([_root]);

        Assert.Equal(["Alpha", "beta", "zeta"], entries.ConvertAll(entry => entry.Title));
    }

    [Fact]
    public void Scan_WhenNoFolderExists_ReturnsAnEmptyList()
    {
        Assert.Empty(GameLibraryService.Scan([]));
    }

    [Fact]
    public void Scan_RejectsANullFolderSequence()
    {
        Assert.Throws<ArgumentNullException>(() => GameLibraryService.Scan(null!));
    }

    [Fact]
    public void Scan_ListsAPlaylistOnceAndHidesItsDiscs()
    {
        string disc1 = Path.Combine(_root, "disc one.iso");
        string disc2 = Path.Combine(_root, "disc two.chd");
        File.WriteAllBytes(disc1, [1, 2]);
        File.WriteAllBytes(disc2, [3, 4, 5]);
        string playlist = Path.Combine(_root, "collection.m3u");
        File.WriteAllLines(
            playlist,
            [
                "#EXTM3U",
                "\"disc one.iso\"",
                "missing.iso",
                "disc two.chd",
                "disc one.iso",
            ]);

        List<GameEntry> entries = GameLibraryService.Scan([_root], resolveTitleIds: false);

        GameEntry entry = Assert.Single(entries);
        Assert.Equal(GameFormat.M3u, entry.Format);
        Assert.Equal("collection", entry.Title);
        Assert.Equal(playlist, entry.Path);
        Assert.Equal(2, entry.DiscCount);
        Assert.Equal(disc1, entry.LaunchPath);
        Assert.Equal(5, entry.SizeBytesValue);

        using var covers = new CoverArtCache();
        var item = new GameListItem(entry, static _ => { }, static _ => { }, covers);
        Assert.Contains("2 discs", item.MetadataText, StringComparison.Ordinal);
    }

    [Fact]
    public void Playlist_FromCacheResolvesDiscsLazily()
    {
        string disc1 = Path.Combine(_root, "first.iso");
        string disc2 = Path.Combine(_root, "second.iso");
        File.WriteAllBytes(disc1, [1]);
        File.WriteAllBytes(disc2, [2]);
        string playlist = Path.Combine(_root, "trilogy.m3u8");
        File.WriteAllLines(playlist, ["first.iso", "second.iso"]);

        GameEntry entry = GameEntry.FromCache(
            playlist,
            "Trilogy",
            GameFormat.M3u,
            0,
            null,
            0);

        Assert.Equal(2, entry.DiscCount);
        Assert.Equal(disc1, entry.LaunchPath);
        Assert.True(entry.IsLaunchable);
    }

    [Fact]
    public void Playlist_WithNoReadableDiscsIsNotListed()
    {
        string playlist = Path.Combine(_root, "empty.m3u");
        File.WriteAllLines(playlist, ["#EXTM3U", "missing.iso", "notes.txt"]);
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "not a disc");

        Assert.Null(GameEntry.FromFile(playlist, resolveTitleId: false));
        Assert.Empty(GameLibraryService.Scan([_root], resolveTitleIds: false));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
