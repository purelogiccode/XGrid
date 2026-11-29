using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the library cache round-trip and its invalidation keys.</summary>
public sealed class LibraryCacheTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-library-cache-" + Guid.NewGuid().ToString("N"));

    public LibraryCacheTests()
    {
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsEntriesForTheSameFoldersAndOptions()
    {
        string image = Path.Combine(_root, "Halo - Combat Evolved (USA).chd");
        File.WriteAllBytes(image, [1, 2, 3]);
        GameEntry? entry = GameEntry.FromFile(image, LocalCoverIndex.Empty, resolveTitleId: false);
        Assert.NotNull(entry);
        var cache = new LibraryCache(_root);
        string coverDirectory = Path.Combine(_root, "covers");
        string chihiroCoverDirectory = Path.Combine(_root, "chihiro-covers");
        CoverMatchOptions options = new()
        {
            Fuzzy = true,
            StripAnnotations = true,
            Threshold = 0.8,
        };

        cache.Save([_root], coverDirectory, chihiroCoverDirectory, options, [entry]);

        Assert.True(cache.TryLoad(
            [_root],
            coverDirectory,
            chihiroCoverDirectory,
            options,
            out List<GameEntry> loaded));
        GameEntry copy = Assert.Single(loaded);
        Assert.Equal(entry.Path, copy.Path);
        Assert.Equal(entry.Title, copy.Title);
        Assert.Equal(entry.Format, copy.Format);
        Assert.Equal(entry.SizeBytesValue, copy.SizeBytesValue);
        Assert.Equal(entry.CoverPath, copy.CoverPath);
    }

    [Fact]
    public void TryLoad_RejectsADifferentFolderOrCoverOption()
    {
        string image = Path.Combine(_root, "Fable.iso");
        File.WriteAllBytes(image, []);
        GameEntry? entry = GameEntry.FromFile(image, LocalCoverIndex.Empty, resolveTitleId: false);
        Assert.NotNull(entry);
        var cache = new LibraryCache(_root);
        string chihiroCoverDirectory = Path.Combine(_root, "chihiro-covers");
        CoverMatchOptions options = new() { Fuzzy = true, Threshold = 0.8 };
        cache.Save([_root], _root, chihiroCoverDirectory, options, [entry]);

        Assert.False(cache.TryLoad(
            [Path.Combine(_root, "other")],
            _root,
            chihiroCoverDirectory,
            options,
            out _));
        Assert.False(cache.TryLoad(
            [_root],
            _root,
            chihiroCoverDirectory,
            options with { Fuzzy = false },
            out _));
        Assert.False(cache.TryLoad(
            [_root],
            Path.Combine(_root, "covers"),
            chihiroCoverDirectory,
            options,
            out _));
        Assert.False(cache.TryLoad(
            [_root],
            _root,
            Path.Combine(_root, "other-chihiro-covers"),
            options,
            out _));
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
}
