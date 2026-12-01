using System;
using System.Globalization;
using System.IO;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Names recording and replay files so they sort chronologically and never
/// overwrite an earlier file written in the same second.
/// </summary>
public static class RecordingNaming
{
    /// <summary>Folder name the videos and input recordings are written to, inside the shell's data folder.</summary>
    public const string FolderName = "recordings";

    /// <summary>The input-recording file extension, without a dot.</summary>
    public const string InputExtension = "xgin";

    /// <summary>Builds the video folder for a shell data folder.</summary>
    /// <param name="dataDirectory">The shell's per-user data folder.</param>
    /// <returns>The <c>recordings</c> folder inside <paramref name="dataDirectory"/>.</returns>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(dataDirectory, FolderName);
    }

    /// <summary>Builds the first free path for a live recording.</summary>
    /// <param name="directory">Folder that receives the video.</param>
    /// <param name="timestamp">Recording start time.</param>
    /// <param name="extension">Container extension the core writes, without a dot.</param>
    /// <returns>An absolute or relative path ending in <c>.<paramref name="extension"/></c>.</returns>
    public static string NextRecordingPath(string directory, DateTimeOffset timestamp, string extension)
    {
        return NextPath(directory, "recording-", timestamp, extension);
    }

    /// <summary>Builds the first free path for a saved instant replay.</summary>
    /// <param name="directory">Folder that receives the video.</param>
    /// <param name="timestamp">Save time.</param>
    /// <param name="extension">Container extension the core writes, without a dot.</param>
    /// <returns>An absolute or relative path ending in <c>.<paramref name="extension"/></c>.</returns>
    public static string NextReplayPath(string directory, DateTimeOffset timestamp, string extension)
    {
        return NextPath(directory, "replay-", timestamp, extension);
    }

    /// <summary>Builds the first free path for an input recording.</summary>
    /// <param name="directory">Folder that receives the recording.</param>
    /// <param name="timestamp">Recording start time.</param>
    /// <returns>An absolute or relative path ending in <c>.xgin</c>.</returns>
    public static string NextInputPath(string directory, DateTimeOffset timestamp)
    {
        return NextPath(directory, "input-", timestamp, InputExtension);
    }

    private static string NextPath(
        string directory,
        string prefix,
        DateTimeOffset timestamp,
        string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        string suffix = "." + extension.Trim().TrimStart('.');
        if (suffix.Length == 1)
        {
            throw new ArgumentException("The recording extension is empty.", nameof(extension));
        }

        string stem = prefix + timestamp.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string path = Path.Combine(directory, stem + suffix);
        for (int index = 1; File.Exists(path); index++)
        {
            path = Path.Combine(
                directory,
                stem + "-" + index.ToString(CultureInfo.InvariantCulture) + suffix);
        }

        return path;
    }
}
