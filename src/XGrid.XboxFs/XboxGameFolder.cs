using System;
using System.IO;
using Serilog;

namespace XGrid.XboxFs;

/// <summary>
/// Recognizes an extracted Xbox game folder: a directory holding
/// <c>default.xbe</c> beside the game files. The core mounts the folder as a
/// synthesized XDVDFS disc, so the folder path or its root executable is a
/// launchable game.
/// </summary>
public static class XboxGameFolder
{
    /// <summary>The root executable every Xbox disc and extracted game folder carries.</summary>
    public const string DefaultExecutableName = "default.xbe";

    /// <summary>
    /// Resolves a game folder or its <c>default.xbe</c> to the folder and
    /// executable paths.
    /// </summary>
    /// <param name="path">Folder path or root executable path.</param>
    /// <param name="folderPath">Receives the folder path when recognized.</param>
    /// <param name="executablePath">Receives the default.xbe path when recognized.</param>
    /// <returns>True when the path is a game folder or its default.xbe.</returns>
    public static bool TryResolve(
        string? path,
        out string folderPath,
        out string executablePath)
    {
        folderPath = string.Empty;
        executablePath = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            Log.Debug(exception, "The game folder path is not valid: {Path}", path);
            return false;
        }

        try
        {
            if (Directory.Exists(fullPath))
            {
                string? executable = FindDefaultExecutable(fullPath);
                if (executable is null)
                {
                    return false;
                }

                folderPath = Path.TrimEndingDirectorySeparator(fullPath);
                executablePath = executable;
                return true;
            }

            if (File.Exists(fullPath)
                && string.Equals(
                    Path.GetFileName(fullPath),
                    DefaultExecutableName,
                    StringComparison.OrdinalIgnoreCase))
            {
                string? directory = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrEmpty(directory))
                {
                    return false;
                }

                folderPath = Path.TrimEndingDirectorySeparator(directory);
                executablePath = fullPath;
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not inspect the game folder path: {Path}", path);
        }

        return false;
    }

    /// <summary>
    /// Finds the direct <c>default.xbe</c> child of a folder, matching the name
    /// case-insensitively so dumps from case-sensitive file systems still work.
    /// </summary>
    /// <param name="folderPath">Folder to inspect.</param>
    /// <returns>The full executable path, or null when the folder has none.</returns>
    public static string? FindDefaultExecutable(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return null;
        }

        try
        {
            string direct = Path.Combine(folderPath, DefaultExecutableName);
            if (File.Exists(direct))
            {
                return direct;
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (string candidate in Directory.EnumerateFiles(folderPath, "*", options))
            {
                if (string.Equals(
                        Path.GetFileName(candidate),
                        DefaultExecutableName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not look for default.xbe in {Folder}", folderPath);
        }

        return null;
    }
}
