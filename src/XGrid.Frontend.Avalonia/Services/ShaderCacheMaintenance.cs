using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>The number of files and bytes currently held by the shader cache.</summary>
/// <param name="FileCount">Number of cached files.</param>
/// <param name="Bytes">Total cache size in bytes.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ShaderCacheStats(int FileCount, long Bytes);

/// <summary>Size and last-use time of one title's shader cache.</summary>
/// <param name="FileCount">Number of cached files.</param>
/// <param name="Bytes">Total cache size in bytes.</param>
/// <param name="LastUsedUtc">Newest access or write time, or null when empty.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ShaderCacheTitleStats(int FileCount, long Bytes, DateTime? LastUsedUtc);

/// <summary>
/// Keeps the per-title shader and pipeline caches for both the primary core
/// (<c>shader-cache/</c>) and Core2 (<c>hle/hle_spirv</c>,
/// <c>hle/hle_spirv-vk11</c>, <c>hle/hle_pipeline_cache</c> and
/// <c>hle/hle_pipelines</c>) under one global budget. When the cache grows
/// past the budget, the oldest files are removed until it drops to 80%, so a
/// burst of titles cannot fill the data folder indefinitely. The same store
/// also reports its size and supports explicit and per-title clears from
/// Settings, Library and Game info, leaving unrelated files under <c>hle/</c>
/// untouched.
/// </summary>
internal sealed class ShaderCacheMaintenance
{
    /// <summary>The default total cache budget (2 GiB).</summary>
    internal const long DefaultBudgetBytes = 2L * 1024 * 1024 * 1024;

    private const double TrimTargetFraction = 0.8;

    private static readonly string[] Core2CacheDirectories =
    [
        "hle_spirv",
        "hle_spirv-vk11",
        "hle_pipeline_cache",
        "hle_pipelines",
    ];

    private readonly string _root;
    private readonly string _core2HleRoot;

    /// <summary>Creates maintenance for a core working directory.</summary>
    /// <param name="workingDirectory">The shell's <c>xemu</c> data folder.</param>
    internal ShaderCacheMaintenance(string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        _root = Path.Combine(workingDirectory, "shader-cache");
        _core2HleRoot = Path.Combine(workingDirectory, "hle");
    }

    /// <summary>Returns the current number of files and total size.</summary>
    /// <returns>The cache statistics; zero when no cache exists.</returns>
    internal ShaderCacheStats GetStats()
    {
        List<CacheFile> files = EnumerateCacheFiles();
        long bytes = 0;
        foreach (CacheFile file in files)
        {
            bytes += file.Length;
        }

        return new ShaderCacheStats(files.Count, bytes);
    }

    /// <summary>Deletes every cached shader, pipeline and LRU file.</summary>
    /// <returns>The number of bytes removed.</returns>
    internal long Clear()
    {
        long freed = 0;
        foreach (CacheFile file in EnumerateCacheFiles())
        {
            try
            {
                File.Delete(file.Path);
                freed += file.Length;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not remove a shader cache file");
            }
        }

        RemoveEmptyCacheDirectories();
        return freed;
    }

    /// <summary>
    /// Deletes the cache files that belong to one title. The namespace for the
    /// primary core is the same one <see cref="XemuLaunchPlan.CacheNamespace"/>
    /// writes, including every timestamp/size variant; Core2's title id files
    /// in its HLE cache folders are matched in the same call.
    /// </summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="discPath">Image path used for a title-id-less namespace.</param>
    /// <returns>The number of bytes removed.</returns>
    internal long ClearTitle(uint titleId, string? discPath)
    {
        if (!Directory.Exists(_root) && !Directory.Exists(_core2HleRoot))
        {
            return 0;
        }

        string prefix = XemuLaunchPlan.CacheNamespace(titleId, discPath);
        string titleHex = titleId.ToString("x8", CultureInfo.InvariantCulture);
        long freed = 0;
        if (Directory.Exists(_root))
        {
            try
            {
                List<string> directories = [.. Directory.EnumerateDirectories(_root)];
                foreach (string directory in directories)
                {
                    string name = Path.GetFileName(directory);
                    if (!IsTitleDirectory(name, prefix))
                    {
                        continue;
                    }

                    freed += DeleteDirectory(directory);
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not enumerate a title shader cache folder");
            }
        }

        foreach (CacheFile file in EnumerateCore2CacheFiles())
        {
            if (!IsCore2TitleFile(file.Path, titleHex))
            {
                continue;
            }

            try
            {
                File.Delete(file.Path);
                freed += file.Length;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not remove a Core2 title shader cache file");
            }
        }

        RemoveEmptyCacheDirectories();
        return freed;
    }

    /// <summary>
    /// Returns the size and newest use of the cache files that belong to one
    /// title, covering both the primary core namespace and Core2's HLE cache
    /// folders.
    /// </summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="discPath">Image path used for a title-id-less namespace.</param>
    /// <returns>The title cache statistics; empty when the files are missing.</returns>
    internal ShaderCacheTitleStats GetTitleStats(uint titleId, string? discPath)
    {
        if (!Directory.Exists(_root) && !Directory.Exists(_core2HleRoot))
        {
            return new ShaderCacheTitleStats(0, 0, null);
        }

        string prefix = XemuLaunchPlan.CacheNamespace(titleId, discPath);
        string titleHex = titleId.ToString("x8", CultureInfo.InvariantCulture);
        int files = 0;
        long bytes = 0;
        DateTime? lastUsed = null;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        if (Directory.Exists(_root))
        {
            try
            {
                foreach (string directory in Directory.EnumerateDirectories(_root))
                {
                    if (!IsTitleDirectory(Path.GetFileName(directory), prefix))
                    {
                        continue;
                    }

                    foreach (string path in Directory.EnumerateFiles(directory, "*", options))
                    {
                        if (!TryReadCacheFile(path, out CacheFile file))
                        {
                            continue;
                        }

                        files++;
                        bytes += file.Length;
                        if (lastUsed is null || file.LastUsedUtc > lastUsed.Value)
                        {
                            lastUsed = file.LastUsedUtc;
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not enumerate a title shader cache folder");
            }
        }

        foreach (CacheFile file in EnumerateCore2CacheFiles())
        {
            if (!IsCore2TitleFile(file.Path, titleHex))
            {
                continue;
            }

            files++;
            bytes += file.Length;
            if (lastUsed is null || file.LastUsedUtc > lastUsed.Value)
            {
                lastUsed = file.LastUsedUtc;
            }
        }

        return new ShaderCacheTitleStats(files, bytes, lastUsed);
    }

    /// <summary>Trims the cache to the 80% target when it is over budget.</summary>
    /// <param name="budgetBytes">Total budget in bytes.</param>
    /// <returns>The number of bytes removed.</returns>
    internal long Trim(long budgetBytes = DefaultBudgetBytes)
    {
        if (budgetBytes <= 0)
        {
            return 0;
        }

        List<CacheFile> files = EnumerateCacheFiles();
        long total = 0;
        foreach (CacheFile file in files)
        {
            total += file.Length;
        }

        if (total <= budgetBytes)
        {
            return 0;
        }

        long target = (long)(budgetBytes * TrimTargetFraction);
        long freed = 0;
        foreach (CacheFile file in files.OrderBy(static file => file.LastUsedUtc))
        {
            if (total - freed <= target)
            {
                break;
            }

            try
            {
                File.Delete(file.Path);
                freed += file.Length;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not remove a shader cache file");
            }
        }

        RemoveEmptyCacheDirectories();
        return freed;
    }

    private List<CacheFile> EnumerateCacheFiles()
    {
        var files = new List<CacheFile>();
        AddFilesUnder(_root, recurse: true, files);
        foreach (string directory in Core2ManagedDirectories())
        {
            AddFilesUnder(directory, recurse: false, files);
        }

        if (TryReadCacheFile(Core2LegacyPipelineCache, out CacheFile legacy))
        {
            files.Add(legacy);
        }

        return files;
    }

    private List<CacheFile> EnumerateCore2CacheFiles()
    {
        var files = new List<CacheFile>();
        foreach (string directory in Core2ManagedDirectories())
        {
            AddFilesUnder(directory, recurse: false, files);
        }

        if (TryReadCacheFile(Core2LegacyPipelineCache, out CacheFile legacy))
        {
            files.Add(legacy);
        }

        return files;
    }

    private IEnumerable<string> Core2ManagedDirectories()
    {
        foreach (string name in Core2CacheDirectories)
        {
            yield return Path.Combine(_core2HleRoot, name);
        }
    }

    private string Core2LegacyPipelineCache =>
        Path.Combine(_core2HleRoot, "hle_pipeline_cache.bin");

    private static void AddFilesUnder(string root, bool recurse, List<CacheFile> files)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        try
        {
            foreach (string path in Directory.EnumerateFiles(root, "*", options))
            {
                if (TryReadCacheFile(path, out CacheFile file))
                {
                    files.Add(file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not enumerate shader cache files");
        }
    }

    private static bool TryReadCacheFile(string path, out CacheFile file)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != FileAttributes.None)
            {
                file = default;
                return false;
            }

            DateTime lastUsed = info.LastAccessTimeUtc;
            if (info.LastWriteTimeUtc > lastUsed)
            {
                lastUsed = info.LastWriteTimeUtc;
            }

            file = new CacheFile(path, info.Length, lastUsed);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not inspect a shader cache file");
            file = default;
            return false;
        }
    }

    private static bool IsCore2TitleFile(string path, string titleHex)
    {
        string directory = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        string name = Path.GetFileName(path);
        if (directory.Equals("hle_pipelines", StringComparison.OrdinalIgnoreCase))
        {
            return name.StartsWith(titleHex + "-", StringComparison.OrdinalIgnoreCase);
        }

        if (directory.Equals("hle_spirv", StringComparison.OrdinalIgnoreCase)
            || directory.Equals("hle_spirv-vk11", StringComparison.OrdinalIgnoreCase))
        {
            return name.StartsWith(titleHex + ".pack", StringComparison.OrdinalIgnoreCase);
        }

        if (directory.Equals("hle_pipeline_cache", StringComparison.OrdinalIgnoreCase))
        {
            return name.StartsWith(titleHex + ".bin", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsTitleDirectory(string name, string prefix)
    {
        return name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
               || name.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase);
    }

    private static long DeleteDirectory(string directory)
    {
        long freed = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                if (info.Exists)
                {
                    freed += info.Length;
                }
            }

            Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not remove a title shader cache folder");
        }

        return freed;
    }

    private void RemoveEmptyCacheDirectories()
    {
        RemoveEmptySubdirectories(_root);
        foreach (string directory in Core2ManagedDirectories())
        {
            RemoveEmptySubdirectories(directory);
            RemoveDirectoryIfEmpty(directory);
        }
    }

    private static void RemoveEmptySubdirectories(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        try
        {
            foreach (string directory in Directory
                         .EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(static path => path.Length))
            {
                RemoveDirectoryIfEmpty(directory);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not enumerate shader cache folders");
        }
    }

    private static void RemoveDirectoryIfEmpty(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not remove an empty shader cache folder");
        }
    }

    private readonly record struct CacheFile(string Path, long Length, DateTime LastUsedUtc);
}
