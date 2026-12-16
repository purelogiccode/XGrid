using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the global shader-cache budget: the oldest files go first, the cache
/// stops at 80% of the budget and empty title folders are removed.
/// </summary>
public sealed class ShaderCacheMaintenanceTests : IDisposable
{
    private readonly string _working =
        Path.Combine(Path.GetTempPath(), "xgrid-shader-cache-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Trim_WhenOverBudget_RemovesTheOldestFilesToEightyPercent()
    {
        string root = Path.Combine(_working, "shader-cache", "title-a");
        string old = Write(root, "old.bin", 500, -3);
        string middle = Write(root, "middle.bin", 400, -2);
        string newest = Write(root, "new.bin", 300, -1);

        long freed = new ShaderCacheMaintenance(_working).Trim(1000);

        Assert.Equal(500, freed);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public void Trim_WhenUnderBudget_DeletesNothing()
    {
        string root = Path.Combine(_working, "shader-cache", "title-a");
        string first = Write(root, "first.bin", 100, -2);
        string second = Write(root, "second.bin", 200, -1);

        long freed = new ShaderCacheMaintenance(_working).Trim(1000);

        Assert.Equal(0, freed);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void Trim_WhenTheCacheFolderIsMissing_ReturnsZero()
    {
        Assert.Equal(0, new ShaderCacheMaintenance(_working).Trim(1000));
    }

    [Fact]
    public void Trim_RemovesAnEmptyTitleFolder()
    {
        string oldRoot = Path.Combine(_working, "shader-cache", "title-old");
        string newRoot = Path.Combine(_working, "shader-cache", "title-new");
        _ = Write(oldRoot, "old.bin", 100, -2);
        _ = Write(newRoot, "new.bin", 100, -1);

        long freed = new ShaderCacheMaintenance(_working).Trim(150);

        Assert.Equal(100, freed);
        Assert.False(Directory.Exists(oldRoot));
        Assert.True(Directory.Exists(newRoot));
    }

    [Fact]
    public void GetStats_CountsFilesAndBytesAcrossTitles()
    {
        _ = Write(Path.Combine(_working, "shader-cache", "title-a"), "a.bin", 300, -2);
        _ = Write(Path.Combine(_working, "shader-cache", "title-b"), "b.bin", 700, -1);

        ShaderCacheStats stats = new ShaderCacheMaintenance(_working).GetStats();

        Assert.Equal(new ShaderCacheStats(2, 1000), stats);
    }

    [Fact]
    public void GetStats_WhenTheCacheFolderIsMissing_ReturnsEmpty()
    {
        Assert.Equal(
            new ShaderCacheStats(0, 0),
            new ShaderCacheMaintenance(_working).GetStats());
    }

    [Fact]
    public void Clear_RemovesEveryFileAndTitleFolder()
    {
        string firstRoot = Path.Combine(_working, "shader-cache", "title-a");
        string secondRoot = Path.Combine(_working, "shader-cache", "title-b");
        _ = Write(firstRoot, "a.bin", 300, -2);
        _ = Write(secondRoot, "b.bin", 700, -1);

        long freed = new ShaderCacheMaintenance(_working).Clear();

        Assert.Equal(1000, freed);
        Assert.False(Directory.Exists(firstRoot));
        Assert.False(Directory.Exists(secondRoot));
        Assert.Equal(new ShaderCacheStats(0, 0), new ShaderCacheMaintenance(_working).GetStats());
    }

    [Fact]
    public void Clear_WhenTheCacheFolderIsMissing_ReturnsZero()
    {
        Assert.Equal(0, new ShaderCacheMaintenance(_working).Clear());
    }

    [Fact]
    public void GetTitleStats_CountsOnlyTheMatchingNamespace()
    {
        string titleRoot = Path.Combine(_working, "shader-cache", "title-4D530002");
        string variantRoot = Path.Combine(_working, "shader-cache", "title-4D530002-11223344-00200000");
        string otherRoot = Path.Combine(_working, "shader-cache", "title-4D530004");
        _ = Write(titleRoot, "a.bin", 300, -3);
        string newest = Write(variantRoot, "b.bin", 700, -1);
        _ = Write(otherRoot, "c.bin", 900, -1);

        ShaderCacheTitleStats stats =
            new ShaderCacheMaintenance(_working).GetTitleStats(0x4D530002, null);

        Assert.Equal(2, stats.FileCount);
        Assert.Equal(1000, stats.Bytes);
        Assert.NotNull(stats.LastUsedUtc);
        Assert.Equal(File.GetLastWriteTimeUtc(newest), stats.LastUsedUtc);
    }

    [Fact]
    public void GetAndClearTitle_MatchTitleIdLessNamespaceVariants()
    {
        string game = Path.Combine(_working, "media", "game.iso");
        string baseName = XemuLaunchPlan.CacheNamespace(0, game);
        string variantName = XemuLaunchPlan.CacheNamespace(0, game, 0x11223344, 0x00200000);
        string baseRoot = Path.Combine(_working, "shader-cache", baseName);
        string variantRoot = Path.Combine(_working, "shader-cache", variantName);
        string otherRoot = Path.Combine(_working, "shader-cache", "other-0000000000000000");
        _ = Write(baseRoot, "a.bin", 300, -2);
        _ = Write(variantRoot, "b.bin", 700, -1);
        string other = Write(otherRoot, "c.bin", 900, -1);

        ShaderCacheTitleStats stats = new ShaderCacheMaintenance(_working).GetTitleStats(0, game);
        Assert.Equal(2, stats.FileCount);
        Assert.Equal(1000, stats.Bytes);

        long freed = new ShaderCacheMaintenance(_working).ClearTitle(0, game);
        Assert.Equal(1000, freed);
        Assert.False(Directory.Exists(baseRoot));
        Assert.False(Directory.Exists(variantRoot));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void GetTitleStats_WhenTheTitleHasNoCache_ReturnsEmpty()
    {
        _ = Write(Path.Combine(_working, "shader-cache", "title-4D530004"), "a.bin", 300, -1);

        ShaderCacheTitleStats stats =
            new ShaderCacheMaintenance(_working).GetTitleStats(0x4D530002, null);

        Assert.Equal(0, stats.FileCount);
        Assert.Equal(0, stats.Bytes);
        Assert.Null(stats.LastUsedUtc);
    }

    [Fact]
    public void ClearTitle_RemovesOnlyTheMatchingNamespace()
    {
        string titleRoot = Path.Combine(_working, "shader-cache", "title-4D530002");
        string variantRoot = Path.Combine(_working, "shader-cache", "title-4D530002-11223344-00200000");
        string otherRoot = Path.Combine(_working, "shader-cache", "title-4D530004");
        _ = Write(titleRoot, "a.bin", 300, -2);
        _ = Write(variantRoot, "b.bin", 700, -1);
        string other = Write(otherRoot, "c.bin", 900, -1);

        long freed = new ShaderCacheMaintenance(_working).ClearTitle(0x4D530002, null);

        Assert.Equal(1000, freed);
        Assert.False(Directory.Exists(titleRoot));
        Assert.False(Directory.Exists(variantRoot));
        Assert.True(File.Exists(other));
        Assert.Equal(new ShaderCacheTitleStats(0, 0, null),
            new ShaderCacheMaintenance(_working).GetTitleStats(0x4D530002, null));
    }

    private static string Write(string directory, string name, int size, int daysOld)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[size]);
        DateTime timestamp = DateTime.UtcNow.AddDays(daysOld);
        File.SetLastAccessTimeUtc(path, timestamp);
        File.SetLastWriteTimeUtc(path, timestamp);
        return path;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_working))
        {
            Directory.Delete(_working, recursive: true);
        }
    }
}
