using System;
using System.Collections.Generic;
using System.IO;
using Serilog;
using XGrid.Storage;
using XGrid.Xbe;

namespace XGrid.XboxFs;

/// <summary>
/// The identity fields read from a disc's root executable: the certificate
/// title id, title name, region mask and version, plus the XBE header timestamp
/// and image size used to invalidate per-title caches when the executable
/// changes.
/// </summary>
/// <param name="TitleId">XBE certificate title id, or 0 when unknown.</param>
/// <param name="TitleName">XBE certificate title name, or an empty string.</param>
/// <param name="GameRegion">XBE certificate game-region mask.</param>
/// <param name="Version">XBE certificate version.</param>
/// <param name="ImageTimestamp">XBE header timestamp.</param>
/// <param name="ImageSize">XBE header image size.</param>
public readonly record struct DiscIdentity(
    uint TitleId,
    string TitleName,
    uint GameRegion,
    uint Version,
    uint ImageTimestamp,
    uint ImageSize)
{
    /// <summary>Gets a value indicating whether a usable certificate title id was read.</summary>
    public bool HasTitleId => TitleId != 0;
}

/// <summary>
/// Resolves the XBE certificate title id of a disc image or a loose
/// executable: the identity a per-title configuration wants, because it
/// follows the title across paths and containers instead of the file name.
/// </summary>
/// <remarks>
/// A plain XDVDFS ISO is read through <see cref="XdvdfsFileSystem"/> (its root
/// <c>default.xbe</c>), a loose <c>.xbe</c> is read directly, a CHD is read
/// through <see cref="XdvdfsSectorReader"/>, which walks the same volume layout
/// over the compressed image's sector stream (<see cref="XdvdfsFileSystem"/>
/// itself only opens ISO/CSO paths), and an extracted game folder or its
/// <c>default.xbe</c> is read directly.
/// </remarks>
public static class DiscTitleId
{
    /// <summary>Largest executable the resolver will read out of an image.</summary>
    private const long MaxExecutableBytes = 256L * 1024 * 1024;

    /// <summary>The root executable name on every Xbox disc.</summary>
    private const string RootExecutableName = "default.xbe";

    /// <summary>
    /// Tries to read the title id (and certificate title name) of an image.
    /// </summary>
    /// <param name="imagePath">ISO/XISO, CHD, loose XBE or extracted game folder path.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success (may be empty).</param>
    /// <returns>True when a title id was read; false for any unsupported or unreadable image.</returns>
    public static bool TryRead(string? imagePath, out uint titleId, out string titleName)
    {
        _ = TryReadIdentity(imagePath, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to read the title id, certificate title name and game-region mask
    /// of an image.
    /// </summary>
    /// <param name="imagePath">ISO/XISO, CHD, loose XBE or extracted game folder path.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success (may be empty).</param>
    /// <param name="gameRegion">XBE certificate game-region mask on success.</param>
    /// <returns>True when a title id was read; false for any unsupported or unreadable image.</returns>
    public static bool TryRead(
        string? imagePath,
        out uint titleId,
        out string titleName,
        out uint gameRegion)
    {
        _ = TryReadIdentity(imagePath, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        gameRegion = identity.GameRegion;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to read the title id, certificate title name, game-region mask and
    /// certificate version of an image.
    /// </summary>
    /// <param name="imagePath">ISO/XISO, CHD, loose XBE or extracted game folder path.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success (may be empty).</param>
    /// <param name="gameRegion">XBE certificate game-region mask on success.</param>
    /// <param name="version">XBE certificate version on success.</param>
    /// <returns>True when a title id was read; false for any unsupported or unreadable image.</returns>
    public static bool TryRead(
        string? imagePath,
        out uint titleId,
        out string titleName,
        out uint gameRegion,
        out uint version)
    {
        _ = TryReadIdentity(imagePath, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        gameRegion = identity.GameRegion;
        version = identity.Version;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to read the complete identity of an image, including the XBE
    /// header timestamp and image size that key its shader cache.
    /// </summary>
    /// <param name="imagePath">ISO/XISO, CHD, loose XBE or extracted game folder path.</param>
    /// <param name="identity">Identity fields when the image could be read.</param>
    /// <returns>True when the image's root executable was read, even without a title id.</returns>
    public static bool TryReadIdentity(string? imagePath, out DiscIdentity identity)
    {
        identity = default;
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return false;
        }

        if (XboxGameFolder.TryResolve(imagePath, out _, out string folderExecutable))
        {
            imagePath = folderExecutable;
        }

        string extension = Path.GetExtension(imagePath);
        try
        {
            if (extension.Equals(".xbe", StringComparison.OrdinalIgnoreCase))
            {
                var info = new FileInfo(imagePath);
                if (info.Length <= 0 || info.Length > MaxExecutableBytes)
                {
                    return false;
                }

                return TryReadIdentity(File.ReadAllBytes(imagePath), out identity);
            }

            if (extension.Equals(".iso", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".xiso", StringComparison.OrdinalIgnoreCase))
            {
                using XdvdfsFileSystem disc = XdvdfsFileSystem.Open(imagePath);
                byte[]? executable = ReadRootExecutable(disc);
                return executable is not null
                       && TryReadIdentity(executable, out identity);
            }

            if (extension.Equals(".chd", StringComparison.OrdinalIgnoreCase))
            {
                using IDvdImage image = ChdDvdImage.Open(imagePath);
                return TryReadIdentity(image, out identity);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or NotSupportedException
                                              or ArgumentException
                                              or InvalidOperationException)
        {
            // An unreadable image simply has no title id; the caller keys by path.
            Log.Debug(exception, "The disc title id could not be read: {Path}", imagePath);
        }

        return false;
    }

    /// <summary>
    /// Tries to read the title id out of an already-open disc image (any
    /// <see cref="IDvdImage"/>, e.g. a compressed CHD).
    /// </summary>
    /// <param name="image">Sector source of the disc image.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success (may be empty).</param>
    /// <returns>True when the root executable was found and its certificate read.</returns>
    public static bool TryReadImage(IDvdImage image, out uint titleId, out string titleName)
    {
        _ = TryReadIdentity(image, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to read the title id, title name and game-region mask out of an
    /// already-open disc image.
    /// </summary>
    /// <param name="image">Sector source of the disc image.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success (may be empty).</param>
    /// <param name="gameRegion">XBE certificate game-region mask on success.</param>
    /// <returns>True when the root executable was found and its certificate read.</returns>
    public static bool TryReadImage(
        IDvdImage image,
        out uint titleId,
        out string titleName,
        out uint gameRegion)
    {
        _ = TryReadIdentity(image, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        gameRegion = identity.GameRegion;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to read the title id, title name, game-region mask and certificate
    /// version out of an already-open disc image.
    /// </summary>
    /// <param name="image">Sector source of the disc image.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success (may be empty).</param>
    /// <param name="gameRegion">XBE certificate game-region mask on success.</param>
    /// <param name="version">XBE certificate version on success.</param>
    /// <returns>True when the root executable was found and its certificate read.</returns>
    public static bool TryReadImage(
        IDvdImage image,
        out uint titleId,
        out string titleName,
        out uint gameRegion,
        out uint version)
    {
        _ = TryReadIdentity(image, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        gameRegion = identity.GameRegion;
        version = identity.Version;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to read the complete identity out of an already-open disc image.
    /// </summary>
    /// <param name="image">Sector source of the disc image.</param>
    /// <param name="identity">Identity fields when the root executable was read.</param>
    /// <returns>True when the root executable was found and its certificate read.</returns>
    public static bool TryReadIdentity(IDvdImage image, out DiscIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(image);
        identity = default;
        try
        {
            return XdvdfsSectorReader.TryReadRootFile(
                       image,
                       RootExecutableName,
                       MaxExecutableBytes,
                       out byte[] xbe)
                   && TryReadIdentity(xbe, out identity);
        }
        catch (Exception exception) when (exception is IOException
                                              or InvalidDataException
                                              or NotSupportedException
                                              or ArgumentException
                                              or InvalidOperationException)
        {
            Log.Debug(exception, "The disc image has no readable title executable");
        }

        return false;
    }

    /// <summary>Tries to parse a title id out of an in-memory XBE image.</summary>
    /// <param name="image">Complete XBE file bytes.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success.</param>
    public static bool TryReadExecutable(ReadOnlySpan<byte> image, out uint titleId, out string titleName)
    {
        _ = TryReadIdentity(image, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        return identity.HasTitleId;
    }

    /// <summary>Tries to parse a title id and region mask out of an in-memory XBE image.</summary>
    /// <param name="image">Complete XBE file bytes.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success.</param>
    /// <param name="gameRegion">XBE certificate game-region mask on success.</param>
    /// <returns>True when a title id was read.</returns>
    public static bool TryReadExecutable(
        ReadOnlySpan<byte> image,
        out uint titleId,
        out string titleName,
        out uint gameRegion)
    {
        _ = TryReadIdentity(image, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        gameRegion = identity.GameRegion;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to parse a title id, region mask and certificate version out of an
    /// in-memory XBE image.
    /// </summary>
    /// <param name="image">Complete XBE file bytes.</param>
    /// <param name="titleId">XBE certificate title id on success.</param>
    /// <param name="titleName">Certificate title name on success.</param>
    /// <param name="gameRegion">XBE certificate game-region mask on success.</param>
    /// <param name="version">XBE certificate version on success.</param>
    /// <returns>True when a title id was read.</returns>
    public static bool TryReadExecutable(
        ReadOnlySpan<byte> image,
        out uint titleId,
        out string titleName,
        out uint gameRegion,
        out uint version)
    {
        _ = TryReadIdentity(image, out DiscIdentity identity);
        titleId = identity.TitleId;
        titleName = identity.TitleName ?? string.Empty;
        gameRegion = identity.GameRegion;
        version = identity.Version;
        return identity.HasTitleId;
    }

    /// <summary>
    /// Tries to parse the complete identity out of an in-memory XBE image.
    /// </summary>
    /// <param name="image">Complete XBE file bytes.</param>
    /// <param name="identity">Identity fields when the XBE could be parsed.</param>
    /// <returns>
    /// True when the XBE parsed; <see cref="DiscIdentity.HasTitleId"/> still
    /// reports whether it carried a usable certificate title id.
    /// </returns>
    public static bool TryReadIdentity(ReadOnlySpan<byte> image, out DiscIdentity identity)
    {
        identity = default;
        try
        {
            XbeImage parsed = XbeImage.Load(image);
            identity = new DiscIdentity(
                parsed.TitleId,
                parsed.TitleName.Trim(),
                parsed.GameRegion,
                parsed.Version,
                parsed.TimeDate,
                parsed.ImageSize);
            return true;
        }
        catch (InvalidDataException exception)
        {
            Log.Debug(exception, "The XBE certificate is not readable");
            return false;
        }
    }

    /// <summary>Reads the disc's root <c>default.xbe</c>, or null when absent or too large to inspect.</summary>
    private static byte[]? ReadRootExecutable(XdvdfsFileSystem disc)
    {
        IReadOnlyList<XdvdfsFileSystem.Entry> root = disc.ListDirectory("/");
        foreach (XdvdfsFileSystem.Entry entry in root)
        {
            if (entry.IsDirectory ||
                !string.Equals(entry.Name, RootExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return entry.Size <= 0 || entry.Size > MaxExecutableBytes ? null : disc.ReadFile(entry);
        }

        return null;
    }
}
