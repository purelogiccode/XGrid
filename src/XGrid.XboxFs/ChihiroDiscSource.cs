using System;
using System.IO;
using System.IO.Compression;

namespace XGrid.XboxFs;

/// <summary>
/// Identifies Chihiro game sources and whether they need a MAME key archive.
/// The primary core mounts the original source directly into the DIMM; these
/// checks let the shell prompt for the key before launching.
/// </summary>
public static class ChihiroDiscSource
{
    /// <summary>Returns true when a path is a source the Chihiro picker accepts.</summary>
    /// <param name="path">Candidate source path.</param>
    /// <returns>
    /// True for a cue/bin set, CHD, ZIP, XBOXOG ISO/XISO or FATX netboot
    /// <c>.bin</c>.
    /// </returns>
    public static bool IsSource(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return Path.GetExtension(path).ToLowerInvariant() is
            ".bin" or ".cue" or ".chd" or ".iso" or ".xiso" or ".zip";
    }

    /// <summary>
    /// Returns true when the source needs a MAME key archive. A ZIP is
    /// inspected for cue or CHD entries; an XBOXOG ISO and a FATX <c>.bin</c>
    /// do not need one.
    /// </summary>
    /// <param name="path">Source path.</param>
    /// <returns>True when a key archive is required.</returns>
    public static bool RequiresKey(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".cue" or ".chd")
        {
            return true;
        }

        if (!string.Equals(extension, ".zip", StringComparison.Ordinal))
        {
            return false;
        }

        using ZipArchive archive = ZipFile.OpenRead(path);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string entryExtension = Path.GetExtension(entry.FullName).ToLowerInvariant();
            if (entryExtension is ".cue" or ".chd")
            {
                return true;
            }
        }

        return false;
    }
}
