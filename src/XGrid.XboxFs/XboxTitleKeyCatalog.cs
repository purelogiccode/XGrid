using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Serilog;
using XGrid.Storage;
using XGrid.Xbe;

namespace XGrid.XboxFs;

/// <summary>
/// Maps XBE certificate title ids to the signature keys games use when they
/// sign their saves, including alternate title ids and keys. Saving the
/// catalog never stores a certificate key or a derived title key.
/// </summary>
public sealed class XboxTitleKeyCatalog
{
    private const string RootExecutableName = "default.xbe";
    private const long MaxExecutableBytes = 256L * 1024 * 1024;

    private readonly Dictionary<uint, byte[]> _primary = [];
    private readonly Dictionary<uint, byte[]> _alternate = [];

    /// <summary>Gets the number of games with a primary signature key.</summary>
    public int Count => _primary.Count;

    /// <summary>
    /// Reads a loose XBE, a disc image (ISO/XISO or CHD) or a folder holding
    /// <c>default.xbe</c> and adds its certificate keys to the catalog.
    /// </summary>
    /// <param name="path">Executable, disc image or game folder path.</param>
    /// <returns>True when a usable certificate signature key was read.</returns>
    public bool AddFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return AddFromFile(path, new HashSet<string>(comparer));
    }

    private bool AddFromFile(string path, HashSet<string> visited)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (!visited.Add(path))
            {
                return false;
            }

            if (Directory.Exists(path))
            {
                string executable = Path.Combine(path, RootExecutableName);
                return File.Exists(executable) && AddFromExecutableFile(executable);
            }

            if (!File.Exists(path))
            {
                return false;
            }

            string extension = Path.GetExtension(path);
            if (extension.Equals(".xbe", StringComparison.OrdinalIgnoreCase))
            {
                return AddFromExecutableFile(path);
            }

            if (extension.Equals(".iso", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".xiso", StringComparison.OrdinalIgnoreCase))
            {
                using XdvdfsFileSystem disc = XdvdfsFileSystem.Open(path);
                byte[]? executable = ReadRootExecutable(disc);
                return executable is not null && AddFromExecutable(executable);
            }

            if (extension.Equals(".chd", StringComparison.OrdinalIgnoreCase))
            {
                using IDvdImage image = ChdDvdImage.Open(path);
                return XdvdfsSectorReader.TryReadRootFile(
                           image,
                           RootExecutableName,
                           MaxExecutableBytes,
                           out byte[] executable)
                       && AddFromExecutable(executable);
            }

            if (extension.Equals(".m3u", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                bool found = false;
                string directory = Path.GetDirectoryName(path) ?? string.Empty;
                foreach (string rawLine in File.ReadLines(path))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith('#'))
                    {
                        continue;
                    }

                    string disc = Path.IsPathRooted(line) ? line : Path.Combine(directory, line);
                    found |= AddFromFile(disc, visited);
                }

                return found;
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or NotSupportedException
                                              or ArgumentException
                                              or InvalidOperationException)
        {
            Log.Debug(exception, "The title signature key could not be read: {Path}", path);
        }

        return false;
    }

    /// <summary>Reads the certificate keys from an in-memory XBE image.</summary>
    /// <param name="image">Complete XBE file bytes.</param>
    /// <returns>True when the certificate carried a title id and signature key.</returns>
    public bool AddFromExecutable(ReadOnlySpan<byte> image)
    {
        if (!XbeImage.TryReadTitleKeys(image, out XbeTitleKeys? keys)
            || keys is null
            || keys.TitleId == 0)
        {
            return false;
        }

        bool added = _primary.TryAdd(keys.TitleId, [.. keys.SignatureKey]);
        for (int i = 0; i < keys.AlternateTitleIds.Count; i++)
        {
            uint alternateId = keys.AlternateTitleIds[i];
            if (alternateId == 0 || i >= keys.AlternateSignatureKeys.Count)
            {
                continue;
            }

            _ = _alternate.TryAdd(alternateId, [.. keys.AlternateSignatureKeys[i]]);
        }

        return added;
    }

    /// <summary>
    /// Looks up the signature key for a title id. A game's own title id is
    /// preferred over an alternate title id from another game.
    /// </summary>
    /// <param name="titleId">Title id to look up.</param>
    /// <param name="signatureKey">16-byte signature key on success.</param>
    /// <returns>True when the title id is in the catalog.</returns>
    public bool TryGetSignatureKey(uint titleId, out byte[] signatureKey)
    {
        if (_primary.TryGetValue(titleId, out byte[]? primary))
        {
            signatureKey = [.. primary];
            return true;
        }

        if (_alternate.TryGetValue(titleId, out byte[]? alternate))
        {
            signatureKey = [.. alternate];
            return true;
        }

        signatureKey = [];
        return false;
    }

    /// <summary>Returns true when a primary or alternate title id is known.</summary>
    /// <param name="titleId">Title id to test.</param>
    public bool Contains(uint titleId)
    {
        return _primary.ContainsKey(titleId) || _alternate.ContainsKey(titleId);
    }

    /// <summary>
    /// Scans library folders recursively for loose XBEs, extracted games and
    /// ISO/XISO/CHD disc images, adding each game's certificate title keys.
    /// </summary>
    /// <param name="libraryFolders">Library root folders.</param>
    /// <param name="extraPaths">Additional game files or folders to inspect.</param>
    /// <param name="maxGames">Maximum number of catalog entries to read.</param>
    /// <returns>The populated catalog.</returns>
    public static XboxTitleKeyCatalog Scan(
        IEnumerable<string> libraryFolders,
        IEnumerable<string>? extraPaths = null,
        int maxGames = 4096)
    {
        ArgumentNullException.ThrowIfNull(libraryFolders);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxGames);

        var catalog = new XboxTitleKeyCatalog();
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
        };

        foreach (string folder in libraryFolders)
        {
            if (catalog.Count >= maxGames)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", options)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    if (catalog.Count >= maxGames)
                    {
                        break;
                    }

                    string extension = Path.GetExtension(file);
                    if (!extension.Equals(".xbe", StringComparison.OrdinalIgnoreCase)
                        && !extension.Equals(".iso", StringComparison.OrdinalIgnoreCase)
                        && !extension.Equals(".xiso", StringComparison.OrdinalIgnoreCase)
                        && !extension.Equals(".chd", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (seen.Add(Path.GetFullPath(file)))
                    {
                        _ = catalog.AddFromFile(file);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Debug(exception, "A library folder could not be scanned for title keys: {Folder}", folder);
            }
        }

        if (extraPaths is not null)
        {
            foreach (string path in extraPaths)
            {
                if (string.IsNullOrWhiteSpace(path) || catalog.Count >= maxGames)
                {
                    continue;
                }

                string full;
                try
                {
                    full = Path.GetFullPath(path);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                {
                    continue;
                }

                if (seen.Add(full))
                {
                    _ = catalog.AddFromFile(full);
                }
            }
        }

        return catalog;
    }

    private bool AddFromExecutableFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 0 || info.Length > MaxExecutableBytes)
        {
            return false;
        }

        return AddFromExecutable(File.ReadAllBytes(path));
    }

    private static byte[]? ReadRootExecutable(XdvdfsFileSystem disc)
    {
        IReadOnlyList<XdvdfsFileSystem.Entry> root = disc.ListDirectory("/");
        foreach (XdvdfsFileSystem.Entry entry in root)
        {
            if (entry.IsDirectory
                || !string.Equals(entry.Name, RootExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return entry.Size <= 0 || entry.Size > MaxExecutableBytes ? null : disc.ReadFile(entry);
        }

        return null;
    }
}
