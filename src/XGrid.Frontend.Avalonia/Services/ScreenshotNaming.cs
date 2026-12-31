using System;
using System.Globalization;
using System.IO;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Names screenshot files so they sort chronologically and never overwrite an
/// earlier capture taken in the same second.
/// </summary>
public static class ScreenshotNaming
{
    /// <summary>Folder name the captures are written to, inside the shell's data folder.</summary>
    public const string FolderName = "screenshots";

    /// <summary>Search pattern matching every capture written by the shell or a core.</summary>
    public const string FilePattern = "*.png";

    /// <summary>Builds the capture folder for a shell data folder.</summary>
    /// <param name="dataDirectory">The shell's per-user data folder.</param>
    /// <returns>The <c>screenshots</c> folder inside <paramref name="dataDirectory"/>.</returns>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(dataDirectory, FolderName);
    }

    /// <summary>
    /// Reads the file name from the core's <c>Screenshot Saved: name</c>
    /// notice. The core writes into the shared screenshots folder, so only a
    /// bare PNG name is accepted and the shell resolves the folder itself.
    /// </summary>
    /// <param name="notice">Core event message.</param>
    /// <param name="fileName">Receives the bare file name when parsing succeeds.</param>
    /// <returns>True when the notice names one screenshot in the shared folder.</returns>
    public static bool TryParseSavedNotice(string? notice, out string fileName)
    {
        fileName = string.Empty;
        const string prefix = "Screenshot Saved: ";
        if (string.IsNullOrWhiteSpace(notice)
            || !notice.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        string candidate = notice[prefix.Length..].Trim();
        if (candidate.Length == 0
            || candidate.IndexOfAny(['/', '\\']) >= 0
            || !candidate.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fileName = candidate;
        return true;
    }

    /// <summary>Builds the first free path for a capture taken at <paramref name="timestamp"/>.</summary>
    /// <param name="directory">Folder that receives the capture.</param>
    /// <param name="timestamp">Capture time.</param>
    /// <returns>An absolute or relative path ending in <c>.png</c>.</returns>
    public static string NextPath(string directory, DateTimeOffset timestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        string stem = "screenshot-"
                      + timestamp.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string path = Path.Combine(directory, stem + ".png");
        for (int index = 1; File.Exists(path); index++)
        {
            path = Path.Combine(
                directory,
                stem + "-" + index.ToString(CultureInfo.InvariantCulture) + ".png");
        }

        return path;
    }
}
