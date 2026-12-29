using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace XGrid.Diagnostics;

/// <summary>Extracts a verified portable update archive without allowing path traversal.</summary>
internal static class UpdatePackageExtractor
{
    /// <summary>Extracts a zip or tar.gz package into an empty staging folder.</summary>
    /// <param name="packagePath">The verified archive path.</param>
    /// <param name="destination">The staging directory.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    public static void Extract(
        string packagePath,
        string destination,
        CancellationToken cancellationToken)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        _ = Directory.CreateDirectory(root);
        string rootPrefix = root + Path.DirectorySeparatorChar;
        if (packagePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(packagePath, root, rootPrefix, cancellationToken);
        }
        else
        {
            ExtractTarGz(packagePath, root, rootPrefix, cancellationToken);
        }
    }

    private static void ExtractZip(
        string packagePath,
        string root,
        string rootPrefix,
        CancellationToken cancellationToken)
    {
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? relative = NormalizeEntryName(entry.FullName);
            if (relative is null)
            {
                continue;
            }

            string target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(rootPrefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"The update archive entry escapes the install folder: {entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                _ = Directory.CreateDirectory(target);
                continue;
            }

            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                _ = Directory.CreateDirectory(parent);
            }

            using Stream input = entry.Open();
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private static void ExtractTarGz(
        string packagePath,
        string root,
        string rootPrefix,
        CancellationToken cancellationToken)
    {
        using FileStream file = File.OpenRead(packagePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? relative = NormalizeEntryName(entry.Name);
            if (relative is null)
            {
                continue;
            }

            string target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(rootPrefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"The update archive entry escapes the install folder: {entry.Name}");
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                _ = Directory.CreateDirectory(target);
                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                throw new InvalidDataException(
                    $"The update archive contains an unsupported entry: {entry.Name}");
            }

            if (entry.DataStream is null)
            {
                continue;
            }

            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                _ = Directory.CreateDirectory(parent);
            }

            using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                entry.DataStream.CopyTo(output);
            }

            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(target, entry.Mode);
                }
                catch (IOException)
                {
                    // The applier marks the known executables after extraction.
                }
                catch (UnauthorizedAccessException)
                {
                    // The applier marks the known executables after extraction.
                }
            }
        }
    }

    private static string? NormalizeEntryName(string name)
    {
        string normalized = name.Replace('\\', '/').TrimStart('/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 0 || string.Equals(normalized, ".", StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string part in parts)
        {
            if (part is "." or "..")
            {
                throw new InvalidDataException($"The update archive entry escapes the install folder: {name}");
            }
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }
}
