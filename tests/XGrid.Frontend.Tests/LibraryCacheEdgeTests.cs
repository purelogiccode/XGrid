using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins cache invalidation, corruption handling and folder normalization.</summary>
public sealed class LibraryCacheEdgeTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-library-cache-edge-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void TryLoad_WhenTheCacheIsMissing_ReturnsFalse()
    {
        var cache = new LibraryCache(_root);

        Assert.False(cache.TryLoad([_root], string.Empty, string.Empty, new CoverMatchOptions(), out var entries));
        Assert.Empty(entries);
    }

    [Fact]
    public void TryLoad_WhenJsonIsCorrupt_ReturnsFalse()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "library-cache.json"), "{ not json");
        var cache = new LibraryCache(_root);

        Assert.False(cache.TryLoad([_root], string.Empty, string.Empty, new CoverMatchOptions(), out _));
    }

    [Fact]
    public void TryLoad_WhenTheFormatVersionIsUnknown_ReturnsFalse()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(
            Path.Combine(_root, "library-cache.json"),
            """{"version":99,"folders":[],"games":[]}""");
        var cache = new LibraryCache(_root);

        Assert.False(cache.TryLoad([_root], string.Empty, string.Empty, new CoverMatchOptions(), out _));
    }

    [Fact]
    public void TryLoad_WhenTheDocumentIsNull_ReturnsFalse()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "library-cache.json"), "null");
        var cache = new LibraryCache(_root);

        Assert.False(cache.TryLoad([_root], string.Empty, string.Empty, new CoverMatchOptions(), out _));
    }

    [Fact]
    public void TryLoad_WhenTheCacheHasNoGames_ReturnsFalse()
    {
        var cache = new LibraryCache(_root);
        cache.Save([_root], string.Empty, string.Empty, new CoverMatchOptions(), []);

        Assert.False(cache.TryLoad([_root], string.Empty, string.Empty, new CoverMatchOptions(), out _));
    }

    [Fact]
    public void Save_CreatesTheCacheDirectory()
    {
        string nested = Path.Combine(_root, "one", "two");
        var cache = new LibraryCache(nested);
        GameEntry entry = CreateEntry();

        cache.Save([_root], string.Empty, string.Empty, new CoverMatchOptions(), [entry]);

        Assert.True(File.Exists(Path.Combine(nested, "library-cache.json")));
    }

    [Fact]
    public void TryLoad_IgnoresBlankAndDuplicateFolders()
    {
        var cache = new LibraryCache(_root);
        GameEntry entry = CreateEntry();
        cache.Save(
            [_root, " ", _root],
            string.Empty,
            string.Empty,
            new CoverMatchOptions(),
            [entry]);

        Assert.True(cache.TryLoad(
            [_root, _root],
            string.Empty,
            string.Empty,
            new CoverMatchOptions(),
            out var loaded));
        Assert.Single(loaded);
    }

    [Fact]
    public void TryLoad_RejectsAChangedThreshold()
    {
        var cache = new LibraryCache(_root);
        GameEntry entry = CreateEntry();
        cache.Save(
            [_root],
            string.Empty,
            string.Empty,
            new CoverMatchOptions { Threshold = 0.8 },
            [entry]);

        Assert.False(cache.TryLoad(
            [_root],
            string.Empty,
            string.Empty,
            new CoverMatchOptions { Threshold = 0.9 },
            out _));
    }

    [Fact]
    public void SaveAndTryLoad_RejectMissingArguments()
    {
        var cache = new LibraryCache(_root);

        Assert.Throws<ArgumentNullException>(() => cache.Save(null!, string.Empty, string.Empty, new CoverMatchOptions(), []));
        Assert.Throws<ArgumentNullException>(() => cache.Save([_root], string.Empty, string.Empty, null!, []));
        Assert.Throws<ArgumentNullException>(() => cache.Save([_root], string.Empty, string.Empty, new CoverMatchOptions(), null!));
        Assert.Throws<ArgumentNullException>(() => cache.TryLoad(null!, string.Empty, string.Empty, new CoverMatchOptions(), out _));
        Assert.Throws<ArgumentNullException>(() => cache.TryLoad([_root], string.Empty, string.Empty, null!, out _));
    }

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

    private GameEntry CreateEntry()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "Halo.iso");
        File.WriteAllBytes(path, [1, 2, 3]);
        return Assert.IsType<GameEntry>(GameEntry.FromFile(path, LocalCoverIndex.Empty, resolveTitleId: false));
    }
}
