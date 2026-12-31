using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Serilog;
using XGrid.Xbe;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>The on-disk container of a game entry.</summary>
public enum GameFormat
{
    /// <summary>An XDVDFS ISO/XISO image.</summary>
    Iso,

    /// <summary>A compressed CHD disc image.</summary>
    Chd,

    /// <summary>A CCI (CCIM) compressed Xbox disc image.</summary>
    Cci,

    /// <summary>A ZArchive (.zar) container holding a disc image.</summary>
    Zar,

    /// <summary>A Sega Chihiro netboot (FATX) image.</summary>
    Bin,

    /// <summary>A loose Xbox executable (inspectable, not bootable on its own).</summary>
    Xbe,

    /// <summary>A multi-disc playlist (.m3u or .m3u8).</summary>
    M3u,

    /// <summary>An extracted Xbox game folder with default.xbe.</summary>
    Folder,
}

/// <summary>A game or executable discovered by the library scanner.</summary>
public sealed class GameEntry
{
    private List<string>? _discs;
    private bool _cacheIdentityResolved;

    private GameEntry(
        string path,
        string title,
        GameFormat format,
        long sizeBytes,
        string? coverPath,
        IReadOnlyList<string>? discs = null)
    {
        Path = path;
        Title = title;
        Format = format;
        SizeBytes = sizeBytes;
        CoverPath = coverPath;
        if (discs is not null)
        {
            _discs = [.. discs];
        }
    }

    /// <summary>Gets the full path to the image.</summary>
    public string Path { get; }

    /// <summary>Gets the disc images in a playlist, in play order.</summary>
    public IReadOnlyList<string> Discs
    {
        get
        {
            EnsureDiscs();
            return _discs ?? [];
        }
    }

    /// <summary>Gets the number of disc images in a playlist.</summary>
    public int DiscCount => Discs.Count;

    /// <summary>Gets the image the core should boot: the first disc of a playlist.</summary>
    public string LaunchPath => DiscCount > 0 ? Discs[0] : Path;

    /// <summary>Gets the display title.</summary>
    public string Title { get; }

    /// <summary>Gets the local cover image path, or null when none was found.</summary>
    public string? CoverPath { get; }

    /// <summary>Gets the container format.</summary>
    public GameFormat Format { get; }

    /// <summary>Gets the image size in bytes.</summary>
    private long SizeBytes { get; }

    /// <summary>Gets the image size for the library cache.</summary>
    internal long SizeBytesValue => SizeBytes;

    /// <summary>Gets a value indicating whether the entry can be inserted as a disc.</summary>
    public bool IsLaunchable => Format == GameFormat.M3u
        ? DiscCount > 0
        : Format is GameFormat.Iso or GameFormat.Chd or GameFormat.Cci
            or GameFormat.Zar or GameFormat.Folder or GameFormat.Bin;

    /// <summary>
    /// Gets a value indicating whether this entry was opened explicitly as a
    /// Chihiro GD-ROM source (so its launch forces the Chihiro machine even
    /// when Chihiro is disabled in Settings).
    /// </summary>
    public bool ForceChihiro { get; private set; }

    /// <summary>Gets a value indicating whether this entry is a Chihiro launch.</summary>
    public bool IsChihiro => ForceChihiro || Format == GameFormat.Bin;

    /// <summary>Gets the short format label.</summary>
    public string FormatText => Format switch
    {
        GameFormat.Iso => "ISO",
        GameFormat.Chd => "CHD",
        GameFormat.Cci => "CCI",
        GameFormat.Zar => "ZAR",
        GameFormat.Folder => "Folder",
        GameFormat.Bin => "BIN",
        GameFormat.M3u => "M3U",
        _ => "XBE",
    };

    /// <summary>Gets the formatted size label.</summary>
    public string SizeText => FormatSize(SizeBytes);

    /// <summary>
    /// Gets the XBE certificate title id (the per-title configuration key),
    /// or 0 when the container has none to read.
    /// </summary>
    /// <remarks>
    /// Resolved by the caller's core media probe when one is available, or
    /// through <c>DiscTitleId.TryRead</c> as the fallback - the same resolver
    /// the emulator uses to match a `title:XXXXXXXX` override - so a library
    /// row shows the identity a per-title setting will key on (filed as the
    /// Track P follow-up in the §224 session notes). Every homebrew sample
    /// that never sets a certificate id shares the placeholder below, which is
    /// why the row keeps the file name as the distinguishing text.
    /// </remarks>
    public uint TitleId { get; private set; }

    /// <summary>
    /// Gets the XBE certificate game-region mask (North America 1, Japan 2,
    /// Europe 4, manufacturing 0x80000000), or 0 when the container has none.
    /// </summary>
    public uint GameRegion { get; private set; }

    /// <summary>
    /// Gets the XBE certificate version, or 0 when the container has none to
    /// read. It is the certificate revision, not the file version resource.
    /// </summary>
    public uint XbeVersion { get; private set; }

    /// <summary>
    /// Gets the XBE header timestamp used with the image size to invalidate a
    /// title's shader cache when the executable changes, or 0 when unknown.
    /// </summary>
    public uint XbeTimestamp { get; private set; }

    /// <summary>
    /// Gets the XBE header image size used with the timestamp to invalidate a
    /// title's shader cache when the executable changes, or 0 when unknown.
    /// </summary>
    public uint XbeImageSize { get; private set; }

    /// <summary>Gets the title id as the `title:XXXXXXXX` key fragment, or an empty string when unknown.</summary>
    public string TitleIdText => TitleId == 0
        ? string.Empty
        : "Title " + TitleId.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>Gets a value indicating whether this entry carries a distinct certificate title id.</summary>
    public bool HasDistinctTitleId => TitleId != 0 && TitleId != PlaceholderTitleId;

    /// <summary>
    /// Gets the stable library-state key: the title id when the certificate is
    /// known, otherwise the absolute image path.
    /// </summary>
    public string LibraryKey => HasDistinctTitleId
        ? EmulatorSettings.TitleIdKey(TitleId)
        : EmulatorSettings.NormalizeTitleKey(Path);

    private const uint PlaceholderTitleId = 0xFFFF0002u;

    /// <summary>Gets the game's folder: the folder itself for an extracted game, otherwise its parent.</summary>
    public string Folder => Format == GameFormat.Folder
        ? Path
        : System.IO.Path.GetDirectoryName(Path) ?? string.Empty;

    /// <summary>Creates an entry for a discovered file, parsing direct XBE titles.</summary>
    /// <param name="path">Discovered image or executable.</param>
    /// <param name="covers">Cover index for the scan, or null for sibling covers only.</param>
    /// <param name="resolveTitleId">
    /// True to open the image and read its XBE certificate now. A large library
    /// scan passes false: opening every disc (and decompressing every CHD) is
    /// what made the scan take minutes.
    /// </param>
    /// <param name="coverOptions">Cover matching options, or null for the defaults.</param>
    /// <param name="titleOverride">Display title to use instead of the file name.</param>
    /// <param name="identity">
    /// Identity already supplied by the running core's media probe, or null to
    /// read the certificate through the managed oracle when
    /// <paramref name="resolveTitleId"/> is true.
    /// </param>
    public static GameEntry? FromFile(
        string path,
        LocalCoverIndex? covers = null,
        bool resolveTitleId = true,
        CoverMatchOptions? coverOptions = null,
        string? titleOverride = null,
        GameIdentity? identity = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (XboxGameFolder.TryResolve(path, out string folderPath, out string executablePath))
        {
            return FromFolder(
                folderPath,
                executablePath,
                covers,
                resolveTitleId,
                coverOptions,
                titleOverride,
                identity);
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            GameFormat format = System.IO.Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".iso" => GameFormat.Iso,
                ".chd" => GameFormat.Chd,
                ".cci" => GameFormat.Cci,
                ".zar" => GameFormat.Zar,
                ".bin" => GameFormat.Bin,
                ".xbe" => GameFormat.Xbe,
                ".m3u" or ".m3u8" => GameFormat.M3u,
                _ => GameFormat.Iso,
            };

            if (format == GameFormat.M3u)
            {
                return CreatePlaylistEntry(path, covers, coverOptions, titleOverride);
            }

            string baseName = BaseName(path, format);
            string title = string.IsNullOrWhiteSpace(titleOverride)
                ? Prettify(baseName)
                : titleOverride.Trim();
            if (identity is null && resolveTitleId && format == GameFormat.Xbe)
            {
                title = ReadXbeTitle(path) ?? title;
            }

            // Covers .xbe directly and every launchable image; a container the
            // resolver cannot read (or a homebrew title with no certificate)
            // leaves the id at 0 / the shared placeholder.
            uint resolvedTitleId = 0;
            uint resolvedGameRegion = 0;
            uint resolvedVersion = 0;
            uint resolvedTimestamp = 0;
            uint resolvedImageSize = 0;
            bool identityRead = false;
            if (identity is { } supplied)
            {
                resolvedTitleId = supplied.TitleId;
                resolvedGameRegion = supplied.GameRegion;
                resolvedVersion = supplied.Version;
                resolvedTimestamp = supplied.ImageTimestamp;
                resolvedImageSize = supplied.ImageSize;
                identityRead = true;
            }
            else if (resolveTitleId
                && format != GameFormat.Bin
                && DiscTitleId.TryReadIdentity(path, out DiscIdentity parsed))
            {
                resolvedTitleId = parsed.TitleId;
                resolvedGameRegion = parsed.GameRegion;
                resolvedVersion = parsed.Version;
                resolvedTimestamp = parsed.ImageTimestamp;
                resolvedImageSize = parsed.ImageSize;
                identityRead = true;
            }
            LocalCoverIndex coverIndex = covers ?? LocalCoverIndex.Empty;
            CoverMatch? cover = coverIndex.Find(
                title,
                baseName,
                resolvedTitleId,
                coverOptions);
            return new GameEntry(
                path,
                title,
                format,
                info.Length,
                cover?.Path)
            {
                TitleId = resolvedTitleId,
                GameRegion = resolvedGameRegion,
                XbeVersion = resolvedVersion,
                XbeTimestamp = resolvedTimestamp,
                XbeImageSize = resolvedImageSize,
                _cacheIdentityResolved = identityRead,
            };
        }
        catch (IOException exception)
        {
            Log.Debug(exception, "Could not inspect disc {Path}", path);
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Debug(exception, "Could not read disc {Path}", path);
            return null;
        }
    }

    /// <summary>
    /// Creates a transient entry for a source opened through the Chihiro
    /// GD-ROM picker. The core mounts the original source directly; no image
    /// is converted or cached and the Chihiro machine is forced for the
    /// launch.
    /// </summary>
    /// <param name="path">Cue, CHD, ZIP, XBOXOG ISO or FATX <c>.bin</c> source.</param>
    /// <param name="titleOverride">Display title, or null to use the file name.</param>
    /// <returns>The entry, or null when the source cannot be inspected.</returns>
    public static GameEntry? FromChihiroSource(string path, string? titleOverride = null)
    {
        GameEntry? entry = FromFile(path, resolveTitleId: false, titleOverride: titleOverride);
        if (entry is null)
        {
            return null;
        }

        entry.ForceChihiro = true;
        entry._cacheIdentityResolved = true;
        return entry;
    }

    /// <summary>
    /// Resolves the XBE certificate title id now, when the scan skipped it.
    /// </summary>
    /// <param name="probe">
    /// Optional identity probe (the running core or the media service). When it
    /// returns null, the managed reader is used.
    /// </param>
    /// <returns>The resolved title id, or 0 when the image has none.</returns>
    internal uint ResolveTitleId(Func<string, GameIdentity?>? probe = null)
    {
        if (Format == GameFormat.M3u)
        {
            return 0;
        }

        if (!_cacheIdentityResolved)
        {
            GameIdentity? known = probe?.Invoke(Path);
            if (known is { } supplied)
            {
                ApplyIdentity(supplied);
                _cacheIdentityResolved = true;
            }
            else if (DiscTitleId.TryReadIdentity(Path, out DiscIdentity identity))
            {
                ApplyIdentity(new GameIdentity(
                    identity.TitleId,
                    identity.GameRegion,
                    identity.Version,
                    identity.ImageTimestamp,
                    identity.ImageSize));
                _cacheIdentityResolved = true;
            }
        }

        return TitleId;
    }

    private void ApplyIdentity(GameIdentity identity)
    {
        if (TitleId == 0)
        {
            TitleId = identity.TitleId;
        }

        GameRegion = identity.GameRegion;
        XbeVersion = identity.Version;
        XbeTimestamp = identity.ImageTimestamp;
        XbeImageSize = identity.ImageSize;
    }

    /// <summary>Applies a title id cached from an earlier launch.</summary>
    /// <param name="titleId">Known XBE certificate title id.</param>
    internal void SetTitleId(uint titleId)
    {
        if (TitleId == 0 && titleId != 0)
        {
            TitleId = titleId;
        }
    }

    /// <summary>Rebuilds an entry from the library cache without touching disk.</summary>
    internal static GameEntry FromCache(
        string path,
        string title,
        GameFormat format,
        long sizeBytes,
        string? coverPath,
        uint titleId)
    {
        return new GameEntry(path, title, format, sizeBytes, coverPath)
        {
            TitleId = titleId,
        };
    }

    private static GameEntry? FromFolder(
        string folderPath,
        string executablePath,
        LocalCoverIndex? covers,
        bool resolveTitleId,
        CoverMatchOptions? coverOptions,
        string? titleOverride,
        GameIdentity? identity)
    {
        try
        {
            var directory = new DirectoryInfo(folderPath);
            if (!directory.Exists)
            {
                return null;
            }

            string baseName = BaseName(folderPath, GameFormat.Folder);
            string title = string.IsNullOrWhiteSpace(titleOverride)
                ? Prettify(baseName)
                : titleOverride.Trim();
            if (identity is null && resolveTitleId)
            {
                title = ReadXbeTitle(executablePath) ?? title;
            }

            uint resolvedTitleId = 0;
            uint resolvedGameRegion = 0;
            uint resolvedVersion = 0;
            uint resolvedTimestamp = 0;
            uint resolvedImageSize = 0;
            bool identityRead = false;
            if (identity is { } supplied)
            {
                resolvedTitleId = supplied.TitleId;
                resolvedGameRegion = supplied.GameRegion;
                resolvedVersion = supplied.Version;
                resolvedTimestamp = supplied.ImageTimestamp;
                resolvedImageSize = supplied.ImageSize;
                identityRead = true;
            }
            else if (resolveTitleId
                && DiscTitleId.TryReadIdentity(executablePath, out DiscIdentity parsed))
            {
                resolvedTitleId = parsed.TitleId;
                resolvedGameRegion = parsed.GameRegion;
                resolvedVersion = parsed.Version;
                resolvedTimestamp = parsed.ImageTimestamp;
                resolvedImageSize = parsed.ImageSize;
                identityRead = true;
            }

            LocalCoverIndex coverIndex = covers ?? LocalCoverIndex.Empty;
            CoverMatch? cover = coverIndex.Find(
                title,
                baseName,
                resolvedTitleId,
                coverOptions);
            return new GameEntry(
                folderPath,
                title,
                GameFormat.Folder,
                MeasureFolder(folderPath),
                cover?.Path)
            {
                TitleId = resolvedTitleId,
                GameRegion = resolvedGameRegion,
                XbeVersion = resolvedVersion,
                XbeTimestamp = resolvedTimestamp,
                XbeImageSize = resolvedImageSize,
                _cacheIdentityResolved = identityRead,
            };
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not inspect game folder {Path}", folderPath);
            return null;
        }
    }

    private static long MeasureFolder(string folderPath)
    {
        long total = 0;
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
            };
            foreach (string file in Directory.EnumerateFiles(folderPath, "*", options))
            {
                try
                {
                    long length = new FileInfo(file).Length;
                    total = total > long.MaxValue - length ? long.MaxValue : total + length;
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or ArgumentException
                                                      or NotSupportedException)
                {
                    Log.Debug(exception, "Could not measure folder file {Path}", file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not measure the game folder {Folder}", folderPath);
        }

        return total;
    }

    private static GameEntry? CreatePlaylistEntry(
        string path,
        LocalCoverIndex? covers,
        CoverMatchOptions? coverOptions,
        string? titleOverride)
    {
        List<string> discs = ReadPlaylist(path);
        if (discs.Count == 0)
        {
            Log.Debug("The playlist has no readable disc images: {Path}", path);
            return null;
        }

        string baseName = BaseName(path, GameFormat.M3u);
        string title = string.IsNullOrWhiteSpace(titleOverride)
            ? Prettify(baseName)
            : titleOverride.Trim();

        long size = 0;
        foreach (string disc in discs)
        {
            try
            {
                size += new FileInfo(disc).Length;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not measure playlist disc {Path}", disc);
            }
        }

        LocalCoverIndex coverIndex = covers ?? LocalCoverIndex.Empty;
        CoverMatch? cover = coverIndex.Find(title, baseName, 0, coverOptions);
        return new GameEntry(path, title, GameFormat.M3u, size, cover?.Path, discs);
    }

    private void EnsureDiscs()
    {
        if (_discs is not null || Format != GameFormat.M3u)
        {
            return;
        }

        _discs = ReadPlaylist(Path);
    }

    private static List<string> ReadPlaylist(string path)
    {
        var discs = new List<string>();
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        string directory = System.IO.Path.GetDirectoryName(path) ?? string.Empty;

        try
        {
            foreach (string rawLine in File.ReadLines(path))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (line.Length >= 2
                    && ((line[0] == '"' && line[^1] == '"')
                        || (line[0] == '\'' && line[^1] == '\'')))
                {
                    line = line[1..^1].Trim();
                }

                string candidate;
                try
                {
                    candidate = System.IO.Path.IsPathRooted(line)
                        ? line
                        : System.IO.Path.Combine(directory, line);
                    candidate = System.IO.Path.GetFullPath(candidate);
                }
                catch (Exception exception) when (exception is ArgumentException
                                                      or NotSupportedException
                                                      or PathTooLongException)
                {
                    Log.Debug(exception, "Ignoring playlist entry {Entry}", line);
                    continue;
                }

                if (!IsDiscPath(candidate)
                    || !File.Exists(candidate)
                    || !seen.Add(candidate))
                {
                    continue;
                }

                discs.Add(candidate);
                if (discs.Count >= 64)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read playlist {Path}", path);
        }

        return discs;
    }

    private static bool IsDiscPath(string path)
    {
        string extension = System.IO.Path.GetExtension(path);
        return extension.Equals(".iso", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".xiso", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".chd", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".cci", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".zar", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadXbeTitle(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 64L * 1024 * 1024)
            {
                return null;
            }

            XbeImage image = XbeImage.Load(File.ReadAllBytes(path));
            string title = image.TitleName.Trim();
            return title.Length == 0 ? null : title;
        }
        catch (InvalidDataException exception)
        {
            Log.Debug(exception, "The XBE header is not readable: {Path}", path);
            return null;
        }
        catch (IOException exception)
        {
            Log.Debug(exception, "Could not read the XBE {Path}", path);
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Debug(exception, "Could not access the XBE {Path}", path);
            return null;
        }
    }

    /// <summary>
    /// Returns the display base name, dropping the numeric part suffix of a
    /// split CCI set (<c>game.1.cci</c> becomes <c>game</c>).
    /// </summary>
    internal static string BaseName(string path, GameFormat format)
    {
        if (format == GameFormat.Folder)
        {
            return System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        }

        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        if (format != GameFormat.Cci)
        {
            return name;
        }

        int separator = name.LastIndexOf('.');
        if (separator <= 0 || separator == name.Length - 1)
        {
            return name;
        }

        ReadOnlySpan<char> part = name.AsSpan(separator + 1);
        foreach (char character in part)
        {
            if (!char.IsAsciiDigit(character))
            {
                return name;
            }
        }

        return name[..separator];
    }

    private static string Prettify(string name)
    {
        string cleaned = name.Replace('_', ' ').Replace('.', ' ').Trim();
        return cleaned.Length == 0 ? name : cleaned;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Format(CultureInfo.InvariantCulture, unit == 0 ? "{0:0} {1}" : "{0:0.0} {1}", value, units[unit]);
    }
}
