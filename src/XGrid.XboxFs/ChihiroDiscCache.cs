using System;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace XGrid.XboxFs;

/// <summary>
/// A Chihiro launch image prepared from a GD-ROM source. <see cref="ImagePath"/>
/// is the FATX netboot image the emulated DIMM boots; it may be the source
/// itself for a <c>.bin</c> image or a cached conversion.
/// </summary>
/// <param name="SourcePath">Original cue, CHD, ZIP, ISO or netboot path.</param>
/// <param name="ImagePath">FATX image the core boots.</param>
/// <param name="Title">Display title derived from the source file name.</param>
/// <param name="FromCache">True when an existing cached image was reused.</param>
/// <param name="KeyPath">MAME key archive used for a GD-ROM, or null.</param>
/// <param name="ImageBytes">Size of the FATX image.</param>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed record ChihiroDiscImage(
    string SourcePath,
    string ImagePath,
    string Title,
    bool FromCache,
    string? KeyPath,
    long ImageBytes);

/// <summary>
/// Turns a Chihiro GD-ROM source into the FATX netboot image the DIMM boots.
/// A cue/bin set, CHD or ZIP holding a Redump GD-ROM is decrypted with its MAME
/// key; an XBOXOG ISO is converted without a key; a raw FATX <c>.bin</c> is
/// returned as-is. Conversions are cached by source and key identity so a
/// second launch does not read the disc again.
/// </summary>
public static class ChihiroDiscCache
{
    private const int MagicLength = 4;
    private static readonly byte[] FatxMagic = "FATX"u8.ToArray();

    /// <summary>Returns true when a path is a Chihiro source this cache accepts.</summary>
    /// <param name="path">Candidate source path.</param>
    /// <returns>True for a plain image, GD-ROM or ZIP source.</returns>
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
    /// Returns true when the source needs a MAME key archive. A ZIP is inspected
    /// for cue/CHD entries; an XBOXOG ISO and a FATX <c>.bin</c> do not need one.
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

    /// <summary>
    /// Prepares the FATX image for a Chihiro source, converting it when no valid
    /// cache entry exists. The source is never modified.
    /// </summary>
    /// <param name="sourcePath">Cue, CHD, ZIP, XBOXOG ISO or FATX <c>.bin</c>.</param>
    /// <param name="keyPath">MAME key archive for a GD-ROM, or null.</param>
    /// <param name="cacheDirectory">Folder for converted images and temporary ZIP extracts.</param>
    /// <param name="progress">Optional 0..1 progress over the conversion.</param>
    /// <param name="cancellationToken">Cancels between read chunks.</param>
    /// <returns>The prepared image and its metadata.</returns>
    /// <exception cref="InvalidDataException">The source or key is not usable.</exception>
    /// <exception cref="InvalidOperationException">A required key archive is missing.</exception>
    public static ChihiroDiscImage Prepare(
        string sourcePath,
        string? keyPath,
        string cacheDirectory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        string source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException($"The Chihiro source was not found: {source}", source);
        }

        string? key = string.IsNullOrWhiteSpace(keyPath) ? null : Path.GetFullPath(keyPath);
        if (key is not null && !File.Exists(key))
        {
            throw new FileNotFoundException($"The MAME key archive was not found: {key}", key);
        }

        string extension = Path.GetExtension(source).ToLowerInvariant();
        string title = Path.GetFileNameWithoutExtension(source);
        if (string.Equals(extension, ".bin", StringComparison.Ordinal))
        {
            EnsureFatx(source);
            return new ChihiroDiscImage(source, source, title, true, null, new FileInfo(source).Length);
        }

        if (RequiresKey(source) && key is null)
        {
            throw new InvalidOperationException(
                "This Chihiro GD-ROM needs its MAME key archive.");
        }

        string cacheRoot = Path.GetFullPath(cacheDirectory);
        _ = Directory.CreateDirectory(cacheRoot);
        string fingerprint = Fingerprint(source, key);
        string cachePath = Path.Combine(
            cacheRoot,
            SanitizeName(Path.GetFileNameWithoutExtension(source)) + "-" +
            fingerprint[..16] + ".bin");

        if (TryReuseCache(cachePath, out long cachedBytes))
        {
            return new ChihiroDiscImage(source, cachePath, title, true, key, cachedBytes);
        }

        string? extractionDirectory = null;
        try
        {
            string conversionSource = source;
            string conversionExtension = extension;
            double progressBase = 0.0;
            double progressScale = 1.0;
            if (string.Equals(extension, ".zip", StringComparison.Ordinal))
            {
                extractionDirectory = Path.Combine(
                    cacheRoot,
                    "extract-" + fingerprint[..16] + "-" + Guid.NewGuid().ToString("N"));
                string extracted = ExtractZip(source, extractionDirectory, cancellationToken);
                conversionSource = extracted;
                conversionExtension = Path.GetExtension(extracted).ToLowerInvariant();
                progressBase = 0.10;
                progressScale = 0.90;
            }

            IProgress<double>? conversionProgress = progress is null
                ? null
                : new Progress<double>(value =>
                    progress.Report(progressBase + (Math.Clamp(value, 0.0, 1.0) * progressScale)));

            try
            {
                switch (conversionExtension)
                {
                    case ".iso":
                    case ".xiso":
                        _ = ChihiroNetbootBuilder.Build(
                            conversionSource,
                            cachePath,
                            conversionProgress,
                            cancellationToken);
                        break;
                    case ".cue":
                    case ".chd":
                        if (key is null)
                        {
                            throw new InvalidOperationException(
                                "This Chihiro GD-ROM needs its MAME key archive.");
                        }

                        _ = ChihiroRedumpConverter.Convert(
                            conversionSource,
                            key,
                            cachePath,
                            conversionProgress,
                            cancellationToken);
                        break;
                    default:
                        throw new InvalidDataException(
                            $"The archive contains no Chihiro cue, CHD or XBOXOG ISO: {source}");
                }
            }
            catch
            {
                TryDelete(cachePath);
                throw;
            }

            try
            {
                EnsureFatx(cachePath);
            }
            catch
            {
                TryDelete(cachePath);
                throw;
            }

            progress?.Report(1.0);
            return new ChihiroDiscImage(
                source,
                cachePath,
                title,
                false,
                key,
                new FileInfo(cachePath).Length);
        }
        finally
        {
            TryDeleteDirectory(extractionDirectory);
        }
    }

    private static bool TryReuseCache(string path, out long bytes)
    {
        bytes = 0;
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[MagicLength];
            if (stream.Read(magic) == MagicLength && magic.SequenceEqual(FatxMagic))
            {
                bytes = stream.Length;
                return true;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        TryDelete(path);
        return false;
    }

    private static void EnsureFatx(string path)
    {
        using FileStream stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[MagicLength];
        if (stream.Read(magic) != MagicLength || !magic.SequenceEqual(FatxMagic))
        {
            throw new InvalidDataException(
                $"The converted image is not FATX: {Path.GetFileName(path)}. " +
                "The key may not match this disc.");
        }
    }

    private static string Fingerprint(string source, string? key)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendFile(hash, source);
        if (Path.GetExtension(source).Equals(".cue", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string track in ReadCueTracks(source))
            {
                AppendFile(hash, track);
            }
        }

        if (key is not null)
        {
            AppendFile(hash, key);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendFile(IncrementalHash hash, string path)
    {
        string fullPath = Path.GetFullPath(path);
        hash.AppendData(Encoding.UTF8.GetBytes(fullPath));
        Span<byte> identity = stackalloc byte[16];
        var info = new FileInfo(fullPath);
        if (info.Exists)
        {
            BinaryPrimitives.WriteInt64LittleEndian(identity, info.Length);
            BinaryPrimitives.WriteInt64LittleEndian(
                identity[8..],
                info.LastWriteTimeUtc.Ticks);
        }
        else
        {
            BinaryPrimitives.WriteInt64LittleEndian(identity, -1);
            BinaryPrimitives.WriteInt64LittleEndian(identity[8..], 0);
        }

        hash.AppendData(identity);
    }

    private static System.Collections.Generic.List<string> ReadCueTracks(string cuePath)
    {
        var tracks = new System.Collections.Generic.List<string>();
        string directory = Path.GetDirectoryName(Path.GetFullPath(cuePath)) ?? ".";
        foreach (string raw in File.ReadLines(cuePath))
        {
            string line = raw.Trim();
            if (!line.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int first = line.IndexOf('"', StringComparison.Ordinal);
            int last = line.LastIndexOf('"');
            string name = first >= 0 && last > first
                ? line[(first + 1)..last]
                : line[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            tracks.Add(ChihiroRedumpConverter.ResolveCueTrackPath(directory, name));
        }

        return tracks;
    }

    private const int MaxZipEntries = 4096;
    private const long MaxExtractedBytes = 8L * 1024 * 1024 * 1024;

    private static string ExtractZip(
        string zipPath,
        string directory,
        CancellationToken cancellationToken)
    {
        TryDeleteDirectory(directory);
        _ = Directory.CreateDirectory(directory);
        string root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        string? cue = null;
        string? chd = null;
        string? iso = null;
        int entryCount = 0;
        long extractedBytes = 0;
        byte[] buffer = new byte[1024 * 1024];

        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entryCount > MaxZipEntries)
                {
                    throw new InvalidDataException(
                        $"The archive contains more than {MaxZipEntries} entries.");
                }

                if (entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                string relative = entry.FullName.Replace('\\', '/');
                string destination = Path.GetFullPath(Path.Combine(directory, relative));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"The archive entry leaves its folder: {entry.FullName}");
                }

                if (entry.Length > MaxExtractedBytes - extractedBytes)
                {
                    throw new InvalidDataException(
                        $"The archive expands beyond the {MaxExtractedBytes / (1024 * 1024)} MiB extraction limit.");
                }

                _ = Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? directory);
                using (Stream input = entry.Open())
                using (var output = new FileStream(
                           destination,
                           FileMode.CreateNew,
                           FileAccess.Write,
                           FileShare.None))
                {
                    long written = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        written += read;
                        if (written > MaxExtractedBytes - extractedBytes)
                        {
                            throw new InvalidDataException(
                                $"The archive expands beyond the {MaxExtractedBytes / (1024 * 1024)} MiB extraction limit.");
                        }

                        output.Write(buffer, 0, read);
                    }

                    extractedBytes += written;
                }

                string extension = Path.GetExtension(destination).ToLowerInvariant();
                if (string.Equals(extension, ".cue", StringComparison.Ordinal))
                {
                    cue ??= destination;
                }
                else if (string.Equals(extension, ".chd", StringComparison.Ordinal))
                {
                    chd ??= destination;
                }
                else if (extension is ".iso" or ".xiso")
                {
                    iso ??= destination;
                }
            }
        }

        return cue ?? chd ?? iso ?? throw new InvalidDataException(
            $"The archive contains no Chihiro cue, CHD or XBOXOG ISO: {Path.GetFileName(zipPath)}");
    }

    private static string SanitizeName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 60));
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            {
                _ = builder.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                _ = builder.Append('_');
            }

            if (builder.Length == 60)
            {
                break;
            }
        }

        return builder.Length == 0 ? "chihiro" : builder.ToString();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
