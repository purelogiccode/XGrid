using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace XGrid.XboxFs;

/// <summary>A host file or folder skipped while building Xbox custom soundtracks.</summary>
/// <param name="Soundtrack">Soundtrack folder or loose track name.</param>
/// <param name="File">Host file name, or empty when the soundtrack itself was skipped.</param>
/// <param name="Reason">Why the entry was not imported.</param>
public sealed record XboxSoundtrackSkip(string Soundtrack, string File, string Reason);

/// <summary>The summary of one custom-soundtrack import.</summary>
/// <param name="Soundtracks">Number of soundtracks written to ST.DB.</param>
/// <param name="Songs">Number of songs written to ST.DB and the MUSIC folder.</param>
/// <param name="Converted">Songs encoded to WMA during this import.</param>
/// <param name="Copied">Existing WMA songs copied without re-encoding.</param>
/// <param name="Reused">Unchanged songs reused from the previously imported MUSIC folder.</param>
/// <param name="PreservedConsoleMusic">
/// True when the previous MUSIC folder was a console-created folder and was
/// renamed to MUSIC.console instead of being replaced.
/// </param>
/// <param name="Skipped">Audio files or soundtracks that were not imported.</param>
public sealed record XboxSoundtrackImportResult(
    int Soundtracks,
    int Songs,
    int Converted,
    int Copied,
    int Reused,
    bool PreservedConsoleMusic,
    IReadOnlyList<XboxSoundtrackSkip> Skipped);

internal static class SoundtrackFormat
{
    internal const int BlockSize = 512;
    internal const int MaxSoundtracks = 100;
    internal const int GroupsPerSoundtrack = 84;
    internal const int SongsPerGroup = 6;
    internal const int MaxSongsPerSoundtrack = 500;
    internal const int NameUnits = 32;
    internal const int ManifestMaxBytes = 4 * 1024 * 1024;

    internal const uint HeaderMagic = 1u;
    internal const uint SoundtrackMagic = 0x00021371u;
    internal const uint GroupMagic = 0x00031073u;

    internal const string MusicDirectory = "MUSIC";
    internal const string ConsoleMusicDirectory = "MUSIC.console";
    internal const string ManifestName = "XGRID.TXT";
    internal const string DatabaseName = "ST.DB";

    internal static bool IsSupportedExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".wma", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".flac", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".aac", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".opus", StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class SoundtrackPlanTrack(string name)
{
    internal string Name { get; } = name;

    internal List<SoundtrackPlanSong> Songs { get; } = [];

    internal uint Id { get; set; }
}

internal sealed class SoundtrackPlanSong(
    string name,
    string sourcePath,
    string relativePath,
    long sourceSize,
    long sourceMtimeTicks,
    string extension)
{
    internal string Name { get; } = name;

    internal string SourcePath { get; } = sourcePath;

    internal string RelativePath { get; } = relativePath;

    internal long SourceSize { get; } = sourceSize;

    internal long SourceMtimeTicks { get; } = sourceMtimeTicks;

    internal string Extension { get; } = extension;

    internal uint Id { get; set; }

    internal uint DurationMs { get; set; }

    internal long OutputSize { get; set; }

    internal bool ReuseCandidate { get; set; }

    internal uint ReuseDurationMs { get; set; }

    internal long ReuseWmaSize { get; set; }

    internal bool Reused { get; set; }

    internal bool Converted { get; set; }

    internal bool Copied { get; set; }

    internal bool Succeeded => Reused || Converted || Copied;

    internal string OutputFileName =>
        Id.ToString("x8", CultureInfo.InvariantCulture) + ".WMA";
}

internal static class SoundtrackScanner
{
    internal static List<SoundtrackPlanTrack> Scan(
        string root,
        List<XboxSoundtrackSkip> skipped)
    {
        var directory = new DirectoryInfo(root);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException("The music folder was not found.");
        }

        var tracks = new List<SoundtrackPlanTrack>();
        var looseFiles = new List<FileInfo>();
        string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        if (string.IsNullOrEmpty(rootName))
        {
            rootName = "Custom Soundtrack";
        }

        FileSystemInfo[] entries = directory
            .EnumerateFileSystemInfos()
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToArray();
        foreach (FileSystemInfo entry in entries)
        {
            bool isLink = entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
            if (entry is DirectoryInfo subdirectory)
            {
                if (isLink)
                {
                    skipped.Add(new XboxSoundtrackSkip(
                        subdirectory.Name,
                        string.Empty,
                        "symbolic links and junctions are skipped"));
                    continue;
                }

                if (tracks.Count >= SoundtrackFormat.MaxSoundtracks)
                {
                    skipped.Add(new XboxSoundtrackSkip(
                        subdirectory.Name,
                        string.Empty,
                        $"more than {SoundtrackFormat.MaxSoundtracks} soundtracks"));
                    continue;
                }

                FileSystemInfo[] files;
                try
                {
                    files = subdirectory
                        .EnumerateFileSystemInfos()
                        .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(item => item.Name, StringComparer.Ordinal)
                        .ToArray();
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    skipped.Add(new XboxSoundtrackSkip(
                        subdirectory.Name,
                        string.Empty,
                        "the folder could not be read: " + exception.Message));
                    continue;
                }

                var track = new SoundtrackPlanTrack(subdirectory.Name);
                foreach (FileSystemInfo fileEntry in files)
                {
                    if (fileEntry is not FileInfo file
                        || !SoundtrackFormat.IsSupportedExtension(file.Name))
                    {
                        continue;
                    }

                    if (fileEntry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        skipped.Add(new XboxSoundtrackSkip(
                            track.Name,
                            file.Name,
                            "symbolic links and junctions are skipped"));
                        continue;
                    }

                    if (track.Songs.Count >= SoundtrackFormat.MaxSongsPerSoundtrack)
                    {
                        skipped.Add(new XboxSoundtrackSkip(
                            track.Name,
                            file.Name,
                            $"more than {SoundtrackFormat.MaxSongsPerSoundtrack} songs in one soundtrack"));
                        continue;
                    }

                    SoundtrackPlanSong? song = CreateSong(
                        file,
                        track.Name + "/" + file.Name,
                        track.Name,
                        skipped);
                    if (song is not null)
                    {
                        track.Songs.Add(song);
                    }
                }

                if (track.Songs.Count > 0)
                {
                    tracks.Add(track);
                }
            }
            else if (entry is FileInfo file
                     && SoundtrackFormat.IsSupportedExtension(file.Name))
            {
                if (isLink)
                {
                    skipped.Add(new XboxSoundtrackSkip(
                        rootName,
                        file.Name,
                        "symbolic links and junctions are skipped"));
                    continue;
                }

                looseFiles.Add(file);
            }
        }

        if (looseFiles.Count > 0)
        {
            if (tracks.Count >= SoundtrackFormat.MaxSoundtracks)
            {
                skipped.Add(new XboxSoundtrackSkip(
                    rootName,
                    string.Empty,
                    $"more than {SoundtrackFormat.MaxSoundtracks} soundtracks"));
            }
            else
            {
                var track = new SoundtrackPlanTrack(rootName);
                foreach (FileInfo file in looseFiles)
                {
                    if (track.Songs.Count >= SoundtrackFormat.MaxSongsPerSoundtrack)
                    {
                        skipped.Add(new XboxSoundtrackSkip(
                            track.Name,
                            file.Name,
                            $"more than {SoundtrackFormat.MaxSongsPerSoundtrack} songs in one soundtrack"));
                        continue;
                    }

                    SoundtrackPlanSong? song = CreateSong(
                        file,
                        file.Name,
                        track.Name,
                        skipped);
                    if (song is not null)
                    {
                        track.Songs.Add(song);
                    }
                }

                if (track.Songs.Count > 0)
                {
                    tracks.Add(track);
                }
            }
        }

        return tracks;
    }

    private static SoundtrackPlanSong? CreateSong(
        FileInfo file,
        string relativePath,
        string trackName,
        List<XboxSoundtrackSkip> skipped)
    {
        try
        {
            string name = Path.GetFileNameWithoutExtension(file.Name);
            if (name.Length == 0)
            {
                name = "Untitled";
            }

            return new SoundtrackPlanSong(
                name,
                file.FullName,
                relativePath,
                file.Length,
                file.LastWriteTimeUtc.Ticks,
                Path.GetExtension(file.Name).ToLowerInvariant());
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            skipped.Add(new XboxSoundtrackSkip(
                trackName,
                file.Name,
                "the file could not be read: " + exception.Message));
            return null;
        }
    }
}

internal sealed record ManifestTrack(uint Id, string Name);

internal sealed record ManifestSong(
    uint Id,
    long SourceSize,
    long SourceMtimeTicks,
    uint DurationMs,
    long WmaSize,
    string RelativePath);

internal sealed class SoundtrackManifest
{
    internal List<ManifestTrack> Tracks { get; } = [];

    internal List<ManifestSong> Songs { get; } = [];

    internal static SoundtrackManifest Parse(byte[] data)
    {
        var manifest = new SoundtrackManifest();
        if (data.Length > SoundtrackFormat.ManifestMaxBytes)
        {
            return manifest;
        }

        using var reader = new StringReader(Encoding.UTF8.GetString(data));
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] parts = line.Split('\t');
            if (parts.Length == 3 && string.Equals(parts[0], "S", StringComparison.Ordinal))
            {
                if (uint.TryParse(
                        parts[1],
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture,
                        out uint id)
                    && id > 0
                    && id <= 0xFFFF
                    && manifest.Tracks.Count < SoundtrackFormat.MaxSoundtracks * 2)
                {
                    string name = Unescape(parts[2]);
                    if (name.Length > 0
                        && !manifest.Tracks.Any(track =>
                            track.Id == id
                            || string.Equals(track.Name, name, StringComparison.Ordinal)))
                    {
                        manifest.Tracks.Add(new ManifestTrack(id, name));
                    }
                }

                continue;
            }

            if (parts.Length == 7 && string.Equals(parts[0], "F", StringComparison.Ordinal))
            {
                if (uint.TryParse(
                        parts[1],
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture,
                        out uint songId)
                    && songId != 0
                    && (songId >> 16) > 0
                    && (songId & 0xFFFF) > 0
                    && long.TryParse(
                        parts[2],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out long sourceSize)
                    && sourceSize >= 0
                    && long.TryParse(
                        parts[3],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out long sourceMtimeTicks)
                    && uint.TryParse(
                        parts[4],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out uint durationMs)
                    && long.TryParse(
                        parts[5],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out long wmaSize)
                    && wmaSize >= 0
                    && manifest.Songs.Count
                        < SoundtrackFormat.MaxSoundtracks * SoundtrackFormat.MaxSongsPerSoundtrack)
                {
                    manifest.Songs.Add(new ManifestSong(
                        songId,
                        sourceSize,
                        sourceMtimeTicks,
                        durationMs,
                        wmaSize,
                        Unescape(parts[6])));
                }
            }
        }

        return manifest;
    }

    internal static byte[] Serialize(IReadOnlyList<SoundtrackPlanTrack> tracks)
    {
        var builder = new StringBuilder();
        builder.Append("# XGrid custom soundtracks v1\n");
        foreach (SoundtrackPlanTrack track in tracks)
        {
            builder.Append("S\t")
                .Append(track.Id.ToString("x", CultureInfo.InvariantCulture))
                .Append('\t')
                .Append(Escape(track.Name))
                .Append('\n');
        }

        foreach (SoundtrackPlanTrack track in tracks)
        {
            foreach (SoundtrackPlanSong song in track.Songs)
            {
                if (!song.Succeeded)
                {
                    continue;
                }

                builder.Append("F\t")
                    .Append(song.Id.ToString("x8", CultureInfo.InvariantCulture))
                    .Append('\t')
                    .Append(song.SourceSize.ToString(CultureInfo.InvariantCulture))
                    .Append('\t')
                    .Append(song.SourceMtimeTicks.ToString(CultureInfo.InvariantCulture))
                    .Append('\t')
                    .Append(song.DurationMs.ToString(CultureInfo.InvariantCulture))
                    .Append('\t')
                    .Append(song.OutputSize.ToString(CultureInfo.InvariantCulture))
                    .Append('\t')
                    .Append(Escape(song.RelativePath))
                    .Append('\n');
            }
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString();
    }

    private static string Unescape(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (character != '\\' || index + 1 >= value.Length)
            {
                builder.Append(character);
                continue;
            }

            index++;
            switch (value[index])
            {
                case '\\':
                    builder.Append('\\');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                default:
                    builder.Append(value[index]);
                    break;
            }
        }

        return builder.ToString();
    }
}

internal static class SoundtrackDatabase
{
    internal static byte[] Build(
        IReadOnlyList<SoundtrackPlanTrack> tracks,
        uint nextSoundtrackId,
        uint nextSongId)
    {
        if (tracks.Count > SoundtrackFormat.MaxSoundtracks)
        {
            throw new InvalidOperationException(
                $"An Xbox soundtrack database holds at most {SoundtrackFormat.MaxSoundtracks} soundtracks.");
        }

        int groupCount = 0;
        foreach (SoundtrackPlanTrack track in tracks)
        {
            if (track.Songs.Count > SoundtrackFormat.MaxSongsPerSoundtrack)
            {
                throw new InvalidOperationException(
                    $"A soundtrack holds at most {SoundtrackFormat.MaxSongsPerSoundtrack} songs.");
            }

            groupCount += (track.Songs.Count + SoundtrackFormat.SongsPerGroup - 1)
                          / SoundtrackFormat.SongsPerGroup;
        }

        if (groupCount > SoundtrackFormat.GroupsPerSoundtrack * SoundtrackFormat.MaxSoundtracks)
        {
            throw new InvalidOperationException("The soundtrack database has too many song groups.");
        }

        byte[] database = new byte[
            (1 + SoundtrackFormat.MaxSoundtracks + groupCount) * SoundtrackFormat.BlockSize];
        WriteUInt32(database, 0, SoundtrackFormat.HeaderMagic);
        WriteUInt32(database, 4, (uint)tracks.Count);
        WriteUInt32(database, 8, nextSoundtrackId);
        WriteUInt32(database, 0x19C, nextSongId);

        int groupIndex = 0;
        for (int trackIndex = 0; trackIndex < tracks.Count; trackIndex++)
        {
            SoundtrackPlanTrack track = tracks[trackIndex];
            int trackOffset = (1 + trackIndex) * SoundtrackFormat.BlockSize;
            WriteUInt32(database, trackOffset, SoundtrackFormat.SoundtrackMagic);
            WriteUInt32(database, trackOffset + 4, track.Id);
            WriteUInt32(database, trackOffset + 8, (uint)track.Songs.Count);
            WriteUInt32(database, 0x0C + (4 * trackIndex), track.Id);

            ulong totalMilliseconds = 0;
            for (int songStart = 0;
                 songStart < track.Songs.Count;
                 songStart += SoundtrackFormat.SongsPerGroup)
            {
                WriteUInt32(
                    database,
                    trackOffset + 0x0C + (4 * (songStart / SoundtrackFormat.SongsPerGroup)),
                    (uint)groupIndex);
                int groupOffset =
                    (1 + SoundtrackFormat.MaxSoundtracks + groupIndex) * SoundtrackFormat.BlockSize;
                WriteUInt32(database, groupOffset, SoundtrackFormat.GroupMagic);
                WriteUInt32(database, groupOffset + 4, track.Id);
                WriteUInt32(
                    database,
                    groupOffset + 8,
                    (uint)(songStart / SoundtrackFormat.SongsPerGroup));

                for (int slot = 0;
                     slot < SoundtrackFormat.SongsPerGroup
                     && songStart + slot < track.Songs.Count;
                     slot++)
                {
                    SoundtrackPlanSong song = track.Songs[songStart + slot];
                    WriteUInt32(database, groupOffset + 0x10 + (4 * slot), song.Id);
                    WriteUInt32(database, groupOffset + 0x28 + (4 * slot), song.DurationMs);
                    WriteName(
                        database.AsSpan(groupOffset + 0x40 + (0x40 * slot), 0x40),
                        song.Name);
                    totalMilliseconds += song.DurationMs;
                }

                groupIndex++;
            }

            WriteUInt32(
                database,
                trackOffset + 0x15C,
                totalMilliseconds > uint.MaxValue ? uint.MaxValue : (uint)totalMilliseconds);
            WriteName(database.AsSpan(trackOffset + 0x160, 0x40), track.Name);
        }

        return database;
    }

    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, 4), value);
    }

    private static void WriteName(Span<byte> destination, string value)
    {
        destination.Clear();
        int count = Math.Min(value.Length, SoundtrackFormat.NameUnits - 1);
        if (count > 0 && char.IsHighSurrogate(value[count - 1]))
        {
            count--;
        }

        for (int index = 0; index < count; index++)
        {
            char character = value[index] == '\0' ? '?' : value[index];
            BinaryPrimitives.WriteUInt16LittleEndian(
                destination.Slice(index * 2, 2),
                character);
        }
    }
}

internal static class AsfDuration
{
    private static ReadOnlySpan<byte> HeaderGuid =>
    [
        0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11,
        0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C,
    ];

    private static ReadOnlySpan<byte> FilePropertiesGuid =>
    [
        0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11,
        0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65,
    ];

    internal static uint ReadMilliseconds(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            return ReadMilliseconds(stream);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    internal static uint ReadMilliseconds(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek)
        {
            return 0;
        }

        long length = stream.Length;
        if (length < 30)
        {
            return 0;
        }

        Span<byte> header = stackalloc byte[30];
        stream.Position = 0;
        if (stream.Read(header) != header.Length
            || !header[..16].SequenceEqual(HeaderGuid))
        {
            return 0;
        }

        ulong headerSize = BinaryPrimitives.ReadUInt64LittleEndian(header[16..24]);
        if (headerSize < 30 || headerSize > (ulong)length)
        {
            return 0;
        }

        uint objectCount = BinaryPrimitives.ReadUInt32LittleEndian(header[24..28]);
        long headerEnd = (long)headerSize;
        long position = 30;
        Span<byte> objectHeader = stackalloc byte[24];
        Span<byte> properties = stackalloc byte[80];
        for (uint index = 0; index < objectCount && index < 256; index++)
        {
            if (position + 24 > headerEnd || position + 24 > length)
            {
                return 0;
            }

            stream.Position = position;
            if (stream.Read(objectHeader) != objectHeader.Length)
            {
                return 0;
            }

            ulong objectSize = BinaryPrimitives.ReadUInt64LittleEndian(objectHeader[16..24]);
            if (objectSize < 24
                || objectSize > (ulong)(length - position)
                || objectSize > (ulong)(headerEnd - position))
            {
                return 0;
            }

            if (objectHeader[..16].SequenceEqual(FilePropertiesGuid))
            {
                if (objectSize < 24 + 80)
                {
                    return 0;
                }

                if (stream.Read(properties) != properties.Length)
                {
                    return 0;
                }

                ulong playDuration =
                    BinaryPrimitives.ReadUInt64LittleEndian(properties[40..48]);
                ulong preroll = BinaryPrimitives.ReadUInt64LittleEndian(properties[56..64]);
                ulong milliseconds = playDuration / 10000;
                milliseconds = milliseconds > preroll
                    ? milliseconds - preroll
                    : milliseconds;
                return milliseconds == 0 || milliseconds > uint.MaxValue
                    ? 0
                    : (uint)milliseconds;
            }

            position += (long)objectSize;
        }

        return 0;
    }
}

internal static class SoundtrackEncoder
{
    internal static string? FindFfmpeg(string? requestedPath)
    {
        if (requestedPath is not null)
        {
            if (requestedPath.Length == 0)
            {
                return null;
            }

            if (!File.Exists(requestedPath))
            {
                throw new FileNotFoundException(
                    "The configured ffmpeg executable was not found.",
                    requestedPath);
            }

            return Path.GetFullPath(requestedPath);
        }

        string? environmentPath = Environment.GetEnvironmentVariable("XGRID_FFMPEG");
        if (!string.IsNullOrWhiteSpace(environmentPath))
        {
            if (!File.Exists(environmentPath))
            {
                throw new FileNotFoundException(
                    "The XGRID_FFMPEG executable was not found.",
                    environmentPath);
            }

            return Path.GetFullPath(environmentPath);
        }

        string executable = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        string baseDirectory = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            string beside = Path.Combine(baseDirectory, executable);
            if (File.Exists(beside))
            {
                return beside;
            }

            string tools = Path.Combine(baseDirectory, "tools", executable);
            if (File.Exists(tools))
            {
                return tools;
            }
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string entry in path.Split(
                         Path.PathSeparator,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                string directory = entry.Trim().Trim('"');
                if (directory.Length == 0)
                {
                    continue;
                }

                string candidate = Path.Combine(directory, executable);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    internal static bool Encode(
        string ffmpegPath,
        string sourcePath,
        string destinationPath,
        out string error)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-nostdin");
        startInfo.ArgumentList.Add("-hide_banner");
        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(sourcePath);
        startInfo.ArgumentList.Add("-vn");
        startInfo.ArgumentList.Add("-map_metadata");
        startInfo.ArgumentList.Add("-1");
        startInfo.ArgumentList.Add("-ar");
        startInfo.ArgumentList.Add("44100");
        startInfo.ArgumentList.Add("-ac");
        startInfo.ArgumentList.Add("2");
        startInfo.ArgumentList.Add("-c:a");
        startInfo.ArgumentList.Add("wmav2");
        startInfo.ArgumentList.Add("-b:a");
        startInfo.ArgumentList.Add("128k");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("asf");
        startInfo.ArgumentList.Add(destinationPath);

        using Process process = new();
        process.StartInfo = startInfo;
        try
        {
            if (!process.Start())
            {
                error = "ffmpeg could not be started.";
                return false;
            }
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or IOException)
        {
            error = "ffmpeg could not be started: " + exception.Message;
            return false;
        }

        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(600_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or Win32Exception)
            {
                // The process may already have exited.
            }

            error = "ffmpeg timed out.";
            return false;
        }

        string standardError = errorTask.GetAwaiter().GetResult();
        _ = outputTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            string detail = FirstLine(standardError);
            error = detail.Length > 0
                ? detail
                : "ffmpeg exited with code "
                  + process.ExitCode.ToString(CultureInfo.InvariantCulture)
                  + ".";
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static bool CopyWma(
        string sourcePath,
        string destinationPath,
        out uint durationMs,
        out string error)
    {
        durationMs = 0;
        error = string.Empty;
        try
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
            var output = new FileInfo(destinationPath);
            if (output.Length == 0 || output.Length > uint.MaxValue)
            {
                error = "the WMA file has an unsupported size.";
                TryDeleteFile(destinationPath);
                return false;
            }

            durationMs = AsfDuration.ReadMilliseconds(destinationPath);
            if (durationMs == 0)
            {
                error = "the file is not a readable WMA/ASF song.";
                TryDeleteFile(destinationPath);
                return false;
            }

            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            TryDeleteFile(destinationPath);
            return false;
        }
    }

    internal static bool TryValidateWma(
        string path,
        out uint durationMs,
        out string error)
    {
        durationMs = 0;
        error = string.Empty;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0 || file.Length > uint.MaxValue)
            {
                error = "the encoded file is empty or too large.";
                return false;
            }

            durationMs = AsfDuration.ReadMilliseconds(path);
            if (durationMs == 0)
            {
                error = "the encoded WMA file has no readable duration.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            return false;
        }
    }

    internal static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file must not hide the import error.
        }
    }

    private static string FirstLine(string text)
    {
        foreach (string line in text.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            return trimmed.Length <= 240 ? trimmed : trimmed[..240] + "...";
        }

        return string.Empty;
    }
}
