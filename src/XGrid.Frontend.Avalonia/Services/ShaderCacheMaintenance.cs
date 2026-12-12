using System;
using System.Collections.Generic;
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
/// Keeps the per-title shader cache under one global budget. When the cache
/// grows past the budget, the oldest files are removed until it drops to 80%,
/// so a burst of titles cannot fill the data folder indefinitely. The same
/// store also reports its size and supports an explicit clear from Settings.
/// </summary>
internal sealed class ShaderCacheMaintenance
{
    /// <summary>The default total cache budget (2 GiB).</summary>
    internal const long DefaultBudgetBytes = 2L * 1024 * 1024 * 1024;

    private const double TrimTargetFraction = 0.8;

    private readonly string _root;

    /// <summary>Creates maintenance for a core working directory.</summary>
    /// <param name="workingDirectory">The shell's <c>xemu</c> data folder.</param>
    internal ShaderCacheMaintenance(string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        _root = Path.Combine(workingDirectory, "shader-cache");
    }

    /// <summary>Returns the current number of files and total size.</summary>
    /// <returns>The cache statistics; zero when the folder does not exist.</returns>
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

        RemoveEmptyDirectories();
        return freed;
    }

    /// <summary>
    /// Deletes the cache folders that belong to one title. The namespace is the
    /// same one <see cref="XemuLaunchPlan.CacheNamespace"/> writes, including
    /// every timestamp/size variant.
    /// </summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="discPath">Image path used for a title-id-less namespace.</param>
    /// <returns>The number of bytes removed.</returns>
    internal long ClearTitle(uint titleId, string? discPath)
    {
        if (!Directory.Exists(_root))
        {
            return 0;
        }

        string prefix = XemuLaunchPlan.CacheNamespace(titleId, discPath);
        long freed = 0;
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

        RemoveEmptyDirectories();
        return freed;
    }

    /// <summary>
    /// Returns the size and newest use of the cache folders that belong to one
    /// title. The namespace is the same one <see cref="ClearTitle"/> deletes,
    /// including every timestamp/size variant.
    /// </summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="discPath">Image path used for a title-id-less namespace.</param>
    /// <returns>The title cache statistics; empty when the folders are missing.</returns>
    internal ShaderCacheTitleStats GetTitleStats(uint titleId, string? discPath)
    {
        if (!Directory.Exists(_root))
        {
            return new ShaderCacheTitleStats(0, 0, null);
        }

        string prefix = XemuLaunchPlan.CacheNamespace(titleId, discPath);
        int files = 0;
        long bytes = 0;
        DateTime? lastUsed = null;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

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
                    try
                    {
                        var info = new FileInfo(path);
                        if (!info.Exists)
                        {
                            continue;
                        }

                        files++;
                        bytes += info.Length;
                        DateTime used = info.LastAccessTimeUtc;
                        if (info.LastWriteTimeUtc > used)
                        {
                            used = info.LastWriteTimeUtc;
                        }

                        if (lastUsed is null || used > lastUsed)
                        {
                            lastUsed = used;
                        }
                    }
                    catch (Exception exception) when (exception is IOException
                                                          or UnauthorizedAccessException
                                                          or NotSupportedException)
                    {
                        Log.Debug(exception, "Could not inspect a title shader cache file");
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

        RemoveEmptyDirectories();
        return freed;
    }

    private List<CacheFile> EnumerateCacheFiles()
    {
        var files = new List<CacheFile>();
        if (!Directory.Exists(_root))
        {
            return files;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        foreach (string path in Directory.EnumerateFiles(_root, "*", options))
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    continue;
                }

                DateTime lastUsed = info.LastAccessTimeUtc;
                if (info.LastWriteTimeUtc > lastUsed)
                {
                    lastUsed = info.LastWriteTimeUtc;
                }

                files.Add(new CacheFile(path, info.Length, lastUsed));
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not inspect a shader cache file");
            }
        }

        return files;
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

    private void RemoveEmptyDirectories()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        try
        {
            foreach (string directory in Directory
                         .EnumerateDirectories(_root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(static path => path.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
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
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not enumerate shader cache folders");
        }
    }

    private readonly record struct CacheFile(string Path, long Length, DateTime LastUsedUtc);
}
