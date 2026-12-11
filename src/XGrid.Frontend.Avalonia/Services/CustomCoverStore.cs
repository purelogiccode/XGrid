using System;
using System.Globalization;
using System.IO;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Imports and removes user-chosen cover art. Imported files are copied into a
/// documented <c>xgrid-custom</c> namespace inside the covers folder; the game
/// image is never opened for writing, renamed or moved. A title-id cover is
/// named <c>&lt;titleId&gt;.&lt;ext&gt;</c>; a title with no XBE id uses a
/// stable <c>xgrid-&lt;hash&gt;.&lt;ext&gt;</c> name.
/// </summary>
public static class CustomCoverStore
{
    /// <summary>The subfolder that holds imported covers inside the covers folder.</summary>
    public const string FolderName = "xgrid-custom";

    /// <summary>The largest accepted source image.</summary>
    public const long MaxCoverBytes = 32L * 1024 * 1024;

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    /// <summary>Returns the managed cover folder under a covers root.</summary>
    /// <param name="coversDirectory">Configured local covers folder.</param>
    /// <returns>The folder imported covers are stored in.</returns>
    public static string ResolveDirectory(string coversDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(coversDirectory);
        return Path.Combine(coversDirectory, FolderName);
    }

    /// <summary>
    /// Copies a chosen image into the managed cover folder and returns the new
    /// path. The source file is only read.
    /// </summary>
    /// <param name="sourcePath">Image chosen by the user.</param>
    /// <param name="coversDirectory">Configured local covers folder.</param>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="libraryKey">Stable library key used for the fallback name.</param>
    /// <returns>The imported cover path.</returns>
    /// <exception cref="ArgumentException">A path is blank or the extension is unsupported.</exception>
    /// <exception cref="FileNotFoundException">The source image does not exist.</exception>
    /// <exception cref="InvalidDataException">The source is too large.</exception>
    public static string Import(
        string sourcePath,
        string coversDirectory,
        uint titleId,
        string libraryKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(coversDirectory);
        ArgumentNullException.ThrowIfNull(libraryKey);

        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (Array.IndexOf(Extensions, extension) < 0)
        {
            throw new ArgumentException(
                "Choose a PNG, JPEG, WebP or BMP image.",
                nameof(sourcePath));
        }

        var source = new FileInfo(sourcePath);
        if (!source.Exists)
        {
            throw new FileNotFoundException("The chosen cover image was not found.", sourcePath);
        }

        if (source.Length > MaxCoverBytes)
        {
            throw new InvalidDataException("The chosen cover image is larger than 32 MB.");
        }

        string directory = ResolveDirectory(coversDirectory);
        string name = BuildFileName(titleId, libraryKey, extension);
        string target = Path.Combine(directory, name);
        string temporary = target + ".tmp";
        try
        {
            _ = Directory.CreateDirectory(directory);
            File.Copy(sourcePath, temporary, overwrite: true);
            File.Move(temporary, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>
    /// Deletes an imported cover. Only files inside the managed namespace are
    /// removed; a cover chosen from somewhere else is left untouched.
    /// </summary>
    /// <param name="coverPath">Custom cover path stored in library state.</param>
    /// <param name="coversDirectory">Configured local covers folder.</param>
    /// <returns>True when a managed file was deleted.</returns>
    public static bool Remove(string? coverPath, string coversDirectory)
    {
        if (string.IsNullOrWhiteSpace(coverPath) || string.IsNullOrWhiteSpace(coversDirectory))
        {
            return false;
        }

        string directory;
        string candidate;
        try
        {
            directory = Path.GetFullPath(ResolveDirectory(coversDirectory))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            candidate = Path.GetFullPath(coverPath);
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            Log.Debug(exception, "The custom cover path is not valid: {Path}", coverPath);
            return false;
        }

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(directory + Path.DirectorySeparatorChar, comparison)
            || !IsManagedFileName(Path.GetFileName(candidate)))
        {
            return false;
        }

        try
        {
            if (!File.Exists(candidate))
            {
                return false;
            }

            File.Delete(candidate);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Warning(exception, "Could not remove the custom cover: {Path}", candidate);
            return false;
        }
    }

    /// <summary>Returns whether a file name belongs to the managed namespace.</summary>
    /// <param name="fileName">File name to check.</param>
    /// <returns>True for a title-id or hashed custom cover name.</returns>
    internal static bool IsManagedFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (Array.IndexOf(Extensions, extension) < 0)
        {
            return false;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.StartsWith("xgrid-", StringComparison.OrdinalIgnoreCase))
        {
            return stem.Length is > 6 and <= 64
                   && IsHex(stem.AsSpan(6));
        }

        return stem.Length == 8 && IsHex(stem);
    }

    /// <summary>Builds the managed file name for a cover.</summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="libraryKey">Stable library key used for the fallback hash.</param>
    /// <param name="extension">Source extension, including the dot.</param>
    /// <returns>The file name.</returns>
    internal static string BuildFileName(uint titleId, string libraryKey, string extension)
    {
        string normalizedExtension = extension.ToLowerInvariant();
        if (titleId != 0)
        {
            return titleId.ToString("X8", CultureInfo.InvariantCulture) + normalizedExtension;
        }

        ulong hash = StableHash(libraryKey);
        return "xgrid-" + hash.ToString("x16", CultureInfo.InvariantCulture) + normalizedExtension;
    }

    private static ulong StableHash(string value)
    {
        // FNV-1a keeps the name stable across processes and runtimes. Uppercase
        // makes the hash case-insensitive for Windows paths.
        ulong hash = 14695981039346656037UL;
        foreach (char character in value.ToUpperInvariant())
        {
            hash ^= character;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    private static bool IsHex(ReadOnlySpan<char> value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not remove the temporary cover file");
        }
    }
}
