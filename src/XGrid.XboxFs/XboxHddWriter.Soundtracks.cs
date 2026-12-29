using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace XGrid.XboxFs;

public static partial class XboxHddWriter
{
    private const string SoundtrackPartition = "E";
    private const string TdataDirectory = "\\TDATA";
    private const string FffeDirectory = "\\TDATA\\FFFE0000";
    private const string MusicDirectory = "\\TDATA\\FFFE0000\\MUSIC";
    private const string ConsoleMusicDirectory = "\\TDATA\\FFFE0000\\MUSIC.console";

    /// <summary>
    /// Builds the Xbox custom-soundtrack database and WMA files under
    /// <c>E:\TDATA\FFFE0000\MUSIC</c> from a host music folder.
    /// </summary>
    /// <remarks>
    /// Each subfolder of <paramref name="musicFolder"/> becomes one soundtrack
    /// containing its direct audio files; audio files directly in
    /// <paramref name="musicFolder"/> form one soundtrack named after the
    /// folder. WMA, MP3, WAV, FLAC, M4A, AAC, OGG and Opus files are accepted.
    /// When ffmpeg is found, every song is encoded to 44.1 kHz stereo WMA v2 at
    /// 128 kbit/s; existing WMA files are copied unchanged when ffmpeg is not
    /// available or fails. An existing console-created MUSIC folder is kept
    /// aside as MUSIC.console; an earlier XGrid import (marked by XGRID.TXT) is
    /// replaced and its unchanged WMA files are reused.
    /// </remarks>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="musicFolder">Host folder containing the music to import.</param>
    /// <param name="ffmpegPath">
    /// Optional ffmpeg executable path. Null searches beside the application,
    /// on PATH and the <c>XGRID_FFMPEG</c> environment variable; an empty
    /// string disables ffmpeg so only WMA files can be copied.
    /// </param>
    /// <returns>The counts and skipped files from the import.</returns>
    public static XboxSoundtrackImportResult ImportSoundtracks(
        string imagePath,
        string musicFolder,
        string? ffmpegPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(musicFolder);
        string sourceFolder = Path.GetFullPath(musicFolder);
        if (!Directory.Exists(sourceFolder))
        {
            throw new DirectoryNotFoundException("The music folder was not found.");
        }

        EnsureWritableImagePath(imagePath);
        string? ffmpeg = SoundtrackEncoder.FindFfmpeg(ffmpegPath);
        ExistingSoundtrackState existing = InspectExistingSoundtracks(imagePath);
        var skipped = new List<XboxSoundtrackSkip>();
        List<SoundtrackPlanTrack> tracks = SoundtrackScanner.Scan(sourceFolder, skipped);
        if (tracks.Count == 0)
        {
            throw new InvalidOperationException(
                "No supported music files were found in the chosen folder.");
        }

        AssignSoundtrackIds(tracks, existing.Manifest, out uint nextSoundtrackId);

        string staging = Path.Combine(
            Path.GetTempPath(),
            "xgrid-soundtracks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            int reused = 0;
            int converted = 0;
            int copied = 0;
            ExportReusedSongs(imagePath, staging, tracks, ref reused);
            ConvertNewSongs(tracks, staging, ffmpeg, skipped, ref converted, ref copied);

            foreach (SoundtrackPlanTrack track in tracks)
            {
                track.Songs.RemoveAll(song => !song.Succeeded);
            }

            tracks.RemoveAll(track => track.Songs.Count == 0);
            if (tracks.Count == 0)
            {
                string detail = skipped.Count > 0
                    ? DescribeSkip(skipped[0])
                    : "no songs could be imported";
                throw new InvalidOperationException("No songs could be imported: " + detail);
            }

            uint nextSongId = CalculateNextSongId(tracks);
            byte[] database = SoundtrackDatabase.Build(tracks, nextSoundtrackId, nextSongId);
            byte[] manifest = SoundtrackManifest.Serialize(tracks);
            File.WriteAllBytes(
                Path.Combine(staging, SoundtrackFormat.DatabaseName),
                database);
            File.WriteAllBytes(
                Path.Combine(staging, SoundtrackFormat.ManifestName),
                manifest);

            bool preserveConsole = existing.PreserveConsoleMusic;
            Mutate(
                imagePath,
                SoundtrackPartition,
                (image, partition) => WriteSoundtrackVolume(
                    image,
                    partition,
                    staging,
                    tracks,
                    preserveConsole),
                (image, partition) => VerifySoundtrackVolume(
                    image,
                    partition,
                    staging,
                    tracks,
                    preserveConsole));

            int songCount = tracks.Sum(track => track.Songs.Count);
            return new XboxSoundtrackImportResult(
                tracks.Count,
                songCount,
                converted,
                copied,
                reused,
                preserveConsole,
                skipped.ToArray());
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static void AssignSoundtrackIds(
        List<SoundtrackPlanTrack> tracks,
        SoundtrackManifest manifest,
        out uint nextSoundtrackId)
    {
        var trackIdsByName = new Dictionary<string, uint>(StringComparer.Ordinal);
        uint maxTrackId = 0;
        foreach (ManifestTrack track in manifest.Tracks)
        {
            if (track.Id == 0 || track.Id > 0xFFFF)
            {
                continue;
            }

            if (track.Id > maxTrackId)
            {
                maxTrackId = track.Id;
            }

            if (!trackIdsByName.ContainsKey(track.Name))
            {
                trackIdsByName.Add(track.Name, track.Id);
            }
        }

        nextSoundtrackId = maxTrackId + 1;
        var usedTrackIds = new HashSet<uint>();
        foreach (SoundtrackPlanTrack track in tracks)
        {
            uint trackId;
            if (trackIdsByName.TryGetValue(track.Name, out uint existingId)
                && usedTrackIds.Add(existingId))
            {
                trackId = existingId;
            }
            else
            {
                if (nextSoundtrackId > 0xFFFF)
                {
                    throw new InvalidOperationException(
                        "The soundtrack database has no free soundtrack IDs.");
                }

                trackId = nextSoundtrackId++;
                usedTrackIds.Add(trackId);
            }

            track.Id = trackId;
            uint nextLow = 1;
            var songsByPath = new Dictionary<string, ManifestSong>(StringComparer.Ordinal);
            foreach (ManifestSong song in manifest.Songs)
            {
                if ((song.Id >> 16) != trackId)
                {
                    continue;
                }

                uint low = song.Id & 0xFFFF;
                if (low == 0)
                {
                    continue;
                }

                if (low >= nextLow)
                {
                    nextLow = low + 1;
                }

                songsByPath.TryAdd(song.RelativePath, song);
            }

            foreach (SoundtrackPlanSong song in track.Songs)
            {
                if (songsByPath.TryGetValue(song.RelativePath, out ManifestSong? existingSong))
                {
                    uint low = existingSong.Id & 0xFFFF;
                    song.Id = (trackId << 16) | low;
                    if (existingSong.SourceSize == song.SourceSize
                        && existingSong.SourceMtimeTicks == song.SourceMtimeTicks
                        && existingSong.DurationMs > 0
                        && existingSong.WmaSize > 0)
                    {
                        song.ReuseCandidate = true;
                        song.ReuseDurationMs = existingSong.DurationMs;
                        song.ReuseWmaSize = existingSong.WmaSize;
                    }
                }
                else
                {
                    if (nextLow > 0xFFFF)
                    {
                        throw new InvalidOperationException(
                            "The soundtrack holds more songs than the Xbox database can address.");
                    }

                    song.Id = (trackId << 16) | nextLow++;
                }
            }
        }
    }

    private static uint CalculateNextSongId(List<SoundtrackPlanTrack> tracks)
    {
        uint next = 1;
        foreach (SoundtrackPlanTrack track in tracks)
        {
            foreach (SoundtrackPlanSong song in track.Songs)
            {
                uint low = song.Id & 0xFFFF;
                if (low >= next)
                {
                    next = low + 1;
                }
            }
        }

        return next;
    }

    private static void ExportReusedSongs(
        string imagePath,
        string stagingPath,
        List<SoundtrackPlanTrack> tracks,
        ref int reused)
    {
        if (!tracks.Any(track => track.Songs.Any(song => song.ReuseCandidate)))
        {
            return;
        }

        using XboxHddImage image = XboxHddImage.Open(imagePath);
        XboxHddPartition partition = RequirePartition(image, SoundtrackPartition);
        FatxFileSystem volume = image.OpenVolume(partition);
        foreach (SoundtrackPlanTrack track in tracks)
        {
            string trackFolder = track.Id.ToString("x4", CultureInfo.InvariantCulture);
            string trackPath = MusicDirectory + "\\" + trackFolder;
            foreach (SoundtrackPlanSong song in track.Songs)
            {
                if (!song.ReuseCandidate)
                {
                    continue;
                }

                string fatxPath = trackPath + "\\" + song.OutputFileName;
                string destination = Path.Combine(stagingPath, song.OutputFileName);
                if (!TryGetEntry(volume, fatxPath, out FatxFileSystem.Entry entry)
                    || entry.IsDirectory
                    || entry.Size != song.ReuseWmaSize
                    || !TryCopyExistingSong(volume, entry, destination, song.ReuseWmaSize))
                {
                    song.ReuseCandidate = false;
                    SoundtrackEncoder.TryDeleteFile(destination);
                    continue;
                }

                song.Reused = true;
                song.DurationMs = song.ReuseDurationMs;
                song.OutputSize = new FileInfo(destination).Length;
                reused++;
            }
        }
    }

    private static bool TryCopyExistingSong(
        FatxFileSystem volume,
        FatxFileSystem.Entry entry,
        string destination,
        long expectedSize)
    {
        try
        {
            using (var output = new FileStream(
                       destination,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                volume.CopyFileTo(entry, output);
                output.Flush(flushToDisk: true);
            }

            if (new FileInfo(destination).Length == expectedSize)
            {
                return true;
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException)
        {
            // The caller falls back to converting or copying the host song.
        }

        SoundtrackEncoder.TryDeleteFile(destination);
        return false;
    }

    private static void ConvertNewSongs(
        List<SoundtrackPlanTrack> tracks,
        string stagingPath,
        string? ffmpeg,
        List<XboxSoundtrackSkip> skipped,
        ref int converted,
        ref int copied)
    {
        foreach (SoundtrackPlanTrack track in tracks)
        {
            foreach (SoundtrackPlanSong song in track.Songs)
            {
                if (song.Reused)
                {
                    continue;
                }

                if (TryPrepareSong(
                        song,
                        stagingPath,
                        ffmpeg,
                        out uint durationMs,
                        out long outputSize,
                        out bool wasConverted,
                        out string reason))
                {
                    song.DurationMs = durationMs;
                    song.OutputSize = outputSize;
                    if (wasConverted)
                    {
                        song.Converted = true;
                        converted++;
                    }
                    else
                    {
                        song.Copied = true;
                        copied++;
                    }
                }
                else
                {
                    skipped.Add(new XboxSoundtrackSkip(
                        track.Name,
                        Path.GetFileName(song.SourcePath),
                        reason));
                }
            }
        }
    }

    private static bool TryPrepareSong(
        SoundtrackPlanSong song,
        string stagingPath,
        string? ffmpeg,
        out uint durationMs,
        out long outputSize,
        out bool converted,
        out string reason)
    {
        durationMs = 0;
        outputSize = 0;
        converted = false;
        reason = string.Empty;
        string outputPath = Path.Combine(stagingPath, song.OutputFileName);
        SoundtrackEncoder.TryDeleteFile(outputPath);
        try
        {
            if (ffmpeg is not null)
            {
                bool encoded = SoundtrackEncoder.Encode(
                    ffmpeg,
                    song.SourcePath,
                    outputPath,
                    out string encodeError);
                if (encoded
                    && SoundtrackEncoder.TryValidateWma(
                        outputPath,
                        out uint encodedMs,
                        out _))
                {
                    durationMs = encodedMs;
                    outputSize = new FileInfo(outputPath).Length;
                    converted = true;
                    return true;
                }

                SoundtrackEncoder.TryDeleteFile(outputPath);
                reason = encoded
                    ? "the converted WMA file has no readable duration."
                    : encodeError;
                if (string.Equals(song.Extension, ".wma", StringComparison.Ordinal))
                {
                    if (SoundtrackEncoder.CopyWma(
                            song.SourcePath,
                            outputPath,
                            out uint copiedMs,
                            out string copyError))
                    {
                        durationMs = copiedMs;
                        outputSize = new FileInfo(outputPath).Length;
                        return true;
                    }

                    if (reason.Length == 0 && copyError.Length > 0)
                    {
                        reason = copyError;
                    }
                }

                if (reason.Length == 0)
                {
                    reason = "ffmpeg could not convert the song.";
                }

                return false;
            }

            if (string.Equals(song.Extension, ".wma", StringComparison.Ordinal))
            {
                if (SoundtrackEncoder.CopyWma(
                        song.SourcePath,
                        outputPath,
                        out uint copiedMs,
                        out string copyError))
                {
                    durationMs = copiedMs;
                    outputSize = new FileInfo(outputPath).Length;
                    return true;
                }

                reason = copyError.Length > 0
                    ? copyError
                    : "the WMA file could not be read.";
                return false;
            }

            reason = "ffmpeg was not found; install ffmpeg or choose WMA files.";
            return false;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            SoundtrackEncoder.TryDeleteFile(outputPath);
            reason = exception.Message;
            return false;
        }
    }

    private static ExistingSoundtrackState InspectExistingSoundtracks(string imagePath)
    {
        var state = new ExistingSoundtrackState();
        using XboxHddImage image = XboxHddImage.Open(imagePath);
        XboxHddPartition partition = RequirePartition(image, SoundtrackPartition);
        FatxFileSystem volume = image.OpenVolume(partition);
        if (!TryGetEntry(volume, TdataDirectory, out FatxFileSystem.Entry tdata))
        {
            return state;
        }

        if (!tdata.IsDirectory)
        {
            throw new InvalidDataException("E:\\TDATA is not a folder.");
        }

        if (!TryGetEntry(volume, FffeDirectory, out FatxFileSystem.Entry fffe))
        {
            return state;
        }

        if (!fffe.IsDirectory)
        {
            throw new InvalidDataException("E:\\TDATA\\FFFE0000 is not a folder.");
        }

        if (!TryGetEntry(volume, MusicDirectory, out FatxFileSystem.Entry music))
        {
            return state;
        }

        if (!music.IsDirectory)
        {
            throw new InvalidDataException("E:\\TDATA\\FFFE0000\\MUSIC is not a folder.");
        }

        IReadOnlyList<FatxFileSystem.Entry> entries = volume.ListDirectory(MusicDirectory);
        if (entries.Count == 0)
        {
            return state;
        }

        FatxFileSystem.Entry? manifest = null;
        foreach (FatxFileSystem.Entry entry in entries)
        {
            if (!entry.IsDirectory
                && string.Equals(
                    entry.Name,
                    SoundtrackFormat.ManifestName,
                    StringComparison.OrdinalIgnoreCase))
            {
                manifest = entry;
                break;
            }
        }

        if (manifest is { } manifestEntry)
        {
            if (manifestEntry.Size <= SoundtrackFormat.ManifestMaxBytes)
            {
                state.Manifest = SoundtrackManifest.Parse(volume.ReadFile(manifestEntry));
            }

            return state;
        }

        if (TryGetEntry(volume, ConsoleMusicDirectory, out _))
        {
            throw new IOException(
                "E:\\TDATA\\FFFE0000 already contains MUSIC and MUSIC.console; move one aside before importing custom soundtracks.");
        }

        state.PreserveConsoleMusic = true;
        return state;
    }

    private static void WriteSoundtrackVolume(
        XboxHddImage image,
        XboxHddPartition partition,
        string stagingPath,
        IReadOnlyList<SoundtrackPlanTrack> tracks,
        bool preserveConsole)
    {
        FatxFileSystem volume = image.OpenVolume(partition);
        string tdataName = EnsureFatxDirectory(image, volume, "\\", "TDATA");
        string tdataPath = "\\" + tdataName;
        string fffeName = EnsureFatxDirectory(image, volume, tdataPath, "FFFE0000");
        string fffePath = tdataPath + "\\" + fffeName;
        FatxFileSystem.Entry? music = FindEntryInDirectory(
            volume,
            fffePath,
            SoundtrackFormat.MusicDirectory);
        if (preserveConsole)
        {
            if (music is not { IsDirectory: true } consoleMusic)
            {
                throw new InvalidDataException(
                    "The existing console MUSIC folder is no longer present.");
            }

            if (FindEntryInDirectory(
                    volume,
                    fffePath,
                    SoundtrackFormat.ConsoleMusicDirectory) is not null)
            {
                throw new IOException(
                    "E:\\TDATA\\FFFE0000 already contains MUSIC.console.");
            }

            MemoryCardWriter.Rename(
                image.Disk,
                volume,
                fffePath,
                consoleMusic.Name,
                SoundtrackFormat.ConsoleMusicDirectory);
        }
        else if (music is { } existingMusic)
        {
            if (!existingMusic.IsDirectory)
            {
                throw new IOException("E:\\TDATA\\FFFE0000\\MUSIC is not a folder.");
            }

            MemoryCardWriter.Delete(
                image.Disk,
                volume,
                fffePath,
                existingMusic.Name,
                recursive: true);
        }

        MemoryCardWriter.CreateDirectory(
            image.Disk,
            volume,
            fffePath,
            SoundtrackFormat.MusicDirectory);
        string musicPath = fffePath + "\\" + SoundtrackFormat.MusicDirectory;
        foreach (SoundtrackPlanTrack track in tracks)
        {
            string folderName = track.Id.ToString("x4", CultureInfo.InvariantCulture);
            MemoryCardWriter.CreateDirectory(image.Disk, volume, musicPath, folderName);
            string trackPath = musicPath + "\\" + folderName;
            foreach (SoundtrackPlanSong song in track.Songs)
            {
                MemoryCardWriter.Import(
                    image.Disk,
                    volume,
                    trackPath,
                    Path.Combine(stagingPath, song.OutputFileName));
            }
        }

        MemoryCardWriter.Import(
            image.Disk,
            volume,
            musicPath,
            Path.Combine(stagingPath, SoundtrackFormat.DatabaseName));
        MemoryCardWriter.Import(
            image.Disk,
            volume,
            musicPath,
            Path.Combine(stagingPath, SoundtrackFormat.ManifestName));
    }

    private static void VerifySoundtrackVolume(
        XboxHddImage image,
        XboxHddPartition partition,
        string stagingPath,
        List<SoundtrackPlanTrack> tracks,
        bool preserveConsole)
    {
        FatxFileSystem volume = image.OpenVolume(partition);
        if (!TryGetEntry(volume, MusicDirectory, out FatxFileSystem.Entry music)
            || !music.IsDirectory)
        {
            throw new InvalidDataException(
                "The custom soundtrack folder did not verify on the hard disk.");
        }

        string databaseSource = Path.Combine(stagingPath, SoundtrackFormat.DatabaseName);
        VerifyFile(
            image,
            partition,
            MusicDirectory,
            SoundtrackFormat.DatabaseName,
            databaseSource,
            (uint)new FileInfo(databaseSource).Length);
        string manifestSource = Path.Combine(stagingPath, SoundtrackFormat.ManifestName);
        VerifyFile(
            image,
            partition,
            MusicDirectory,
            SoundtrackFormat.ManifestName,
            manifestSource,
            (uint)new FileInfo(manifestSource).Length);
        IReadOnlyList<FatxFileSystem.Entry> rootEntries = volume.ListDirectory(MusicDirectory);
        if (rootEntries.Count != tracks.Count + 2)
        {
            throw new InvalidDataException(
                "The custom soundtrack folder has unexpected entries after import.");
        }

        foreach (SoundtrackPlanTrack track in tracks)
        {
            string folderName = track.Id.ToString("x4", CultureInfo.InvariantCulture);
            string trackPath = MusicDirectory + "\\" + folderName;
            IReadOnlyList<FatxFileSystem.Entry> trackEntries = volume.ListDirectory(trackPath);
            if (trackEntries.Count != track.Songs.Count)
            {
                throw new InvalidDataException(
                    $"The soundtrack folder '{folderName}' did not verify on the hard disk.");
            }

            foreach (SoundtrackPlanSong song in track.Songs)
            {
                string source = Path.Combine(stagingPath, song.OutputFileName);
                VerifyFile(
                    image,
                    partition,
                    trackPath,
                    song.OutputFileName,
                    source,
                    (uint)new FileInfo(source).Length);
            }
        }

        if (preserveConsole
            && (!TryGetEntry(volume, ConsoleMusicDirectory, out FatxFileSystem.Entry console)
                || !console.IsDirectory))
        {
            throw new InvalidDataException(
                "The preserved console MUSIC.console folder did not verify on the hard disk.");
        }
    }

    private static string EnsureFatxDirectory(
        XboxHddImage image,
        FatxFileSystem volume,
        string parentPath,
        string name)
    {
        FatxFileSystem.Entry? existing = FindEntryInDirectory(volume, parentPath, name);
        if (existing is { } found)
        {
            if (!found.IsDirectory)
            {
                throw new IOException($"'{CombinePath(parentPath, name)}' is not a folder.");
            }

            return found.Name;
        }

        MemoryCardWriter.CreateDirectory(image.Disk, volume, parentPath, name);
        return name;
    }

    private static FatxFileSystem.Entry? FindEntryInDirectory(
        FatxFileSystem volume,
        string directoryPath,
        string name)
    {
        try
        {
            foreach (FatxFileSystem.Entry entry in volume.ListDirectory(directoryPath))
            {
                if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        return null;
    }

    private static bool TryGetEntry(
        FatxFileSystem volume,
        string path,
        out FatxFileSystem.Entry entry)
    {
        entry = default;
        string[] parts = path.Split(
            ['\\', '/'],
            StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        string current = "\\";
        for (int index = 0; index < parts.Length; index++)
        {
            FatxFileSystem.Entry? found = FindEntryInDirectory(volume, current, parts[index]);
            if (found is not { } value)
            {
                return false;
            }

            if (index == parts.Length - 1)
            {
                entry = value;
                return true;
            }

            if (!value.IsDirectory)
            {
                return false;
            }

            current = string.Equals(current, "\\", StringComparison.Ordinal)
                ? "\\" + value.Name
                : current + "\\" + value.Name;
        }

        return false;
    }

    private static string DescribeSkip(XboxSoundtrackSkip skip)
    {
        string target = skip.File.Length > 0
            ? skip.Soundtrack + "/" + skip.File
            : skip.Soundtrack;
        return target + ": " + skip.Reason + ".";
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // A leftover staging folder must not hide the import error.
        }
    }

    private sealed class ExistingSoundtrackState
    {
        internal SoundtrackManifest Manifest { get; set; } = new();

        internal bool PreserveConsoleMusic { get; set; }
    }
}
