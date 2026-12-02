using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Keeps the per-title shader cache under one global budget. When the cache
/// grows past the budget, the oldest files are removed until it drops to 80%,
/// so a burst of titles cannot fill the data folder indefinitely.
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

    /// <summary>Trims the cache to the 80% target when it is over budget.</summary>
    /// <param name="budgetBytes">Total budget in bytes.</param>
    /// <returns>The number of bytes removed.</returns>
    internal long Trim(long budgetBytes = DefaultBudgetBytes)
    {
        if (budgetBytes <= 0 || !Directory.Exists(_root))
        {
            return 0;
        }

        var files = new List<CacheFile>();
        long total = 0;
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
                total += info.Length;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not inspect a shader cache file");
            }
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

    private void RemoveEmptyDirectories()
    {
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
