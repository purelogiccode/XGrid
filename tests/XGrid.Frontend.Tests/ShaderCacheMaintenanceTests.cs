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

    [Fact]
    public void GetStats_IncludesCore2HleCachesWithoutOtherHleFiles()
    {
        _ = Write(Path.Combine(_working, "shader-cache", "title-a"), "a.bin", 100, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_spirv"), "4d530002.pack", 200, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_spirv-vk11"), "4d530004.pack", 300, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_pipeline_cache"), "4d530002.bin", 400, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_pipelines"), "4d530002-11223344.bin", 500, -2);
        _ = Write(Path.Combine(_working, "hle"), "hle_pipeline_cache.bin", 600, -2);
        _ = Write(Path.Combine(_working, "hle"), "shapes.txt", 900, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_shadow"), "rt.raw", 700, -2);

        ShaderCacheStats stats = new ShaderCacheMaintenance(_working).GetStats();

        Assert.Equal(new ShaderCacheStats(6, 2100), stats);
    }

    [Fact]
    public void Clear_RemovesCore2HleCachesAndKeepsOtherHleFiles()
    {
        string oldRoot = Path.Combine(_working, "shader-cache", "title-a");
        _ = Write(oldRoot, "a.bin", 100, -2);
        string spirv = Path.Combine(_working, "hle", "hle_spirv");
        string spirvVk11 = Path.Combine(_working, "hle", "hle_spirv-vk11");
        string pipelineCache = Path.Combine(_working, "hle", "hle_pipeline_cache");
        string pipelines = Path.Combine(_working, "hle", "hle_pipelines");
        _ = Write(spirv, "4d530002.pack", 200, -2);
        _ = Write(spirvVk11, "4d530004.pack", 300, -2);
        _ = Write(pipelineCache, "4d530002.bin", 400, -2);
        _ = Write(pipelines, "4d530002-11223344.bin", 500, -2);
        string legacy = Write(Path.Combine(_working, "hle"), "hle_pipeline_cache.bin", 600, -2);
        string shapes = Write(Path.Combine(_working, "hle"), "shapes.txt", 900, -2);
        string shadow = Write(Path.Combine(_working, "hle", "hle_shadow"), "rt.raw", 700, -2);

        long freed = new ShaderCacheMaintenance(_working).Clear();

        Assert.Equal(2100, freed);
        Assert.False(Directory.Exists(oldRoot));
        Assert.False(Directory.Exists(spirv));
        Assert.False(Directory.Exists(spirvVk11));
        Assert.False(Directory.Exists(pipelineCache));
        Assert.False(Directory.Exists(pipelines));
        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(shapes));
        Assert.True(File.Exists(shadow));
        Assert.Equal(new ShaderCacheStats(0, 0), new ShaderCacheMaintenance(_working).GetStats());
    }

    [Fact]
    public void GetAndClearTitle_CoverCore2HleCaches()
    {
        string oldTitle = Path.Combine(_working, "shader-cache", "title-4D530002");
        _ = Write(oldTitle, "a.bin", 100, -3);
        string spirvNewest = Write(Path.Combine(_working, "hle", "hle_spirv"), "4d530002.pack", 200, -1);
        _ = Write(Path.Combine(_working, "hle", "hle_spirv-vk11"), "4d530002.pack", 300, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_pipeline_cache"), "4d530002.bin", 400, -2);
        _ = Write(Path.Combine(_working, "hle", "hle_pipelines"), "4d530002-11223344.bin", 500, -2);
        string otherTitle = Write(Path.Combine(_working, "hle", "hle_spirv"), "4d530004.pack", 900, -2);
        string legacy = Write(Path.Combine(_working, "hle", "hle_spirv"), "legacy.pack", 700, -2);
        string shared = Write(Path.Combine(_working, "hle", "hle_pipeline_cache"), "interpreters-1234.bin", 800, -2);

        var cache = new ShaderCacheMaintenance(_working);
        ShaderCacheTitleStats stats = cache.GetTitleStats(0x4D530002, null);

        Assert.Equal(5, stats.FileCount);
        Assert.Equal(1500, stats.Bytes);
        Assert.NotNull(stats.LastUsedUtc);
        Assert.Equal(File.GetLastWriteTimeUtc(spirvNewest), stats.LastUsedUtc);

        long freed = cache.ClearTitle(0x4D530002, null);

        Assert.Equal(1500, freed);
        Assert.False(Directory.Exists(oldTitle));
        Assert.False(File.Exists(spirvNewest));
        Assert.True(File.Exists(otherTitle));
        Assert.True(File.Exists(legacy));
        Assert.True(File.Exists(shared));
        Assert.Equal(new ShaderCacheTitleStats(0, 0, null), cache.GetTitleStats(0x4D530002, null));
    }

    [Fact]
    public void Trim_RemovesTheOldestFilesAcrossPrimaryAndCore2Caches()
    {
        string oldFile = Write(Path.Combine(_working, "shader-cache", "title-a"), "old.bin", 500, -3);
        string middle = Write(Path.Combine(_working, "hle", "hle_spirv"), "4d530002.pack", 400, -2);
        string newest = Write(Path.Combine(_working, "hle", "hle_pipelines"), "4d530002-1.bin", 300, -1);

        long freed = new ShaderCacheMaintenance(_working).Trim(1000);

        Assert.Equal(500, freed);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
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
