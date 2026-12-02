using System;
using System.IO;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Finds the crash reports the core writes when it dies. The core produces the
/// report itself, because only the crashing process can describe its own exit;
/// the shell only names the folder and points the user at the newest file.
/// </summary>
public static class CrashReports
{
    /// <summary>Gets the folder the core writes reports to.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <returns>The report folder path.</returns>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(dataDirectory, "xemu", "dumps");
    }

    /// <summary>Finds the newest dump or backtrace, optionally after a moment.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="since">Ignore reports written before this moment.</param>
    /// <returns>The report path, or null when nothing matches.</returns>
    public static string? Newest(string dataDirectory, DateTimeOffset? since = null)
    {
        string directory = Directory(dataDirectory);
        if (!System.IO.Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            string? newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string path in System.IO.Directory.EnumerateFiles(directory))
            {
                string extension = Path.GetExtension(path);
                if (!extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                DateTime written = File.GetLastWriteTimeUtc(path);
                if (since is { } threshold && written < threshold.UtcDateTime)
                {
                    continue;
                }

                if (written > newestTime)
                {
                    newestTime = written;
                    newest = path;
                }
            }

            return newest;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the crash report folder");
            return null;
        }
    }
}
