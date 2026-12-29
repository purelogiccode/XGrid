using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxSoundtracksTests : IDisposable
{
    private static readonly byte[] AsfHeaderGuid =
    [
        0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11,
        0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C,
    ];

    private static readonly byte[] FilePropertiesGuid =
    [
        0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11,
        0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65,
    ];

    private readonly string _directory;

    public XboxSoundtracksTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-soundtracks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover test folder must not fail the test run.
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportSoundtracks_BuildsDatabaseAndFilesFromWmaFolders(bool qcow2)
    {
        using var hdd = new XboxHddTestImage(
            _directory,
            qcow2 ? "soundtracks.qcow2" : "soundtracks.raw",
            qcow2);
        string host = Path.Combine(_directory, "music source");
        Directory.CreateDirectory(Path.Combine(host, "Album One"));
        Directory.CreateDirectory(Path.Combine(host, "Empty Folder"));
        byte[] songA = BuildWma(125_000, 1);
        byte[] songB = BuildWma(5_000, 2);
        byte[] loose = BuildWma(7_000, 3);
        _ = WriteBytes(
            Path.Combine("music source", "Album One", "Song A.wma"),
            songA);
        _ = WriteBytes(
            Path.Combine("music source", "Album One", "Song B.wma"),
            songB);
        _ = WriteBytes(
            Path.Combine("music source", "Album One", "cover.jpg"),
            [1, 2, 3]);
        _ = WriteBytes(Path.Combine("music source", "Loose.wma"), loose);

        XboxSoundtrackImportResult result =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);

        Assert.Equal(2, result.Soundtracks);
        Assert.Equal(3, result.Songs);
        Assert.Equal(0, result.Converted);
        Assert.Equal(3, result.Copied);
        Assert.Equal(0, result.Reused);
        Assert.False(result.PreservedConsoleMusic);
        Assert.Empty(result.Skipped);
        Assert.True(XboxHddWriter.HasBackup(hdd.Path));

        using (XboxHddImage backup = XboxHddImage.Open(XboxHddWriter.BackupPath(hdd.Path)))
        {
            Assert.Empty(backup.ListDirectory(backup.FindPartition("E")!));
        }

        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        XboxHddPartition e = image.FindPartition("E")!;
        Assert.Equal("TDATA", Assert.Single(image.ListDirectory(e)).Name);
        FatxFileSystem.Entry fffe = Assert.Single(image.ListDirectory(e, "\\TDATA"));
        Assert.Equal("FFFE0000", fffe.Name);
        Assert.True(fffe.IsDirectory);
        FatxFileSystem.Entry music = Assert.Single(image.ListDirectory(e, "\\TDATA\\FFFE0000"));
        Assert.Equal("MUSIC", music.Name);
        Assert.True(music.IsDirectory);

        IReadOnlyList<FatxFileSystem.Entry> musicEntries =
            image.ListDirectory(e, "\\TDATA\\FFFE0000\\MUSIC");
        Assert.Equal(4, musicEntries.Count);
        Assert.Contains(musicEntries, entry =>
            string.Equals(entry.Name, "ST.DB", StringComparison.Ordinal) && !entry.IsDirectory);
        Assert.Contains(musicEntries, entry =>
            string.Equals(entry.Name, "XGRID.TXT", StringComparison.Ordinal) && !entry.IsDirectory);
        Assert.Contains(musicEntries, entry =>
            string.Equals(entry.Name, "0001", StringComparison.Ordinal) && entry.IsDirectory);
        Assert.Contains(musicEntries, entry =>
            string.Equals(entry.Name, "0002", StringComparison.Ordinal) && entry.IsDirectory);

        byte[] database = image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\ST.DB");
        Assert.Equal((1 + 100 + 2) * 512, database.Length);
        Assert.Equal(1u, ReadUInt32(database, 0));
        Assert.Equal(2u, ReadUInt32(database, 4));
        Assert.Equal(3u, ReadUInt32(database, 8));
        Assert.Equal(1u, ReadUInt32(database, 0x0C));
        Assert.Equal(2u, ReadUInt32(database, 0x10));
        Assert.Equal(3u, ReadUInt32(database, 0x19C));

        const int track1 = 1 * 512;
        Assert.Equal(0x00021371u, ReadUInt32(database, track1));
        Assert.Equal(1u, ReadUInt32(database, track1 + 4));
        Assert.Equal(2u, ReadUInt32(database, track1 + 8));
        Assert.Equal(0u, ReadUInt32(database, track1 + 0x0C));
        Assert.Equal(130_000u, ReadUInt32(database, track1 + 0x15C));
        Assert.Equal("Album One", ReadName(database, track1 + 0x160));

        const int group0 = 101 * 512;
        Assert.Equal(0x00031073u, ReadUInt32(database, group0));
        Assert.Equal(1u, ReadUInt32(database, group0 + 4));
        Assert.Equal(0u, ReadUInt32(database, group0 + 8));
        Assert.Equal(0x00010001u, ReadUInt32(database, group0 + 0x10));
        Assert.Equal(0x00010002u, ReadUInt32(database, group0 + 0x14));
        Assert.Equal(0u, ReadUInt32(database, group0 + 0x18));
        Assert.Equal(125_000u, ReadUInt32(database, group0 + 0x28));
        Assert.Equal(5_000u, ReadUInt32(database, group0 + 0x2C));
        Assert.Equal(0u, ReadUInt32(database, group0 + 0x30));
        Assert.Equal("Song A", ReadName(database, group0 + 0x40));
        Assert.Equal("Song B", ReadName(database, group0 + 0x80));

        const int track2 = 2 * 512;
        Assert.Equal(0x00021371u, ReadUInt32(database, track2));
        Assert.Equal(2u, ReadUInt32(database, track2 + 4));
        Assert.Equal(1u, ReadUInt32(database, track2 + 8));
        Assert.Equal(1u, ReadUInt32(database, track2 + 0x0C));
        Assert.Equal(7_000u, ReadUInt32(database, track2 + 0x15C));
        Assert.Equal("music source", ReadName(database, track2 + 0x160));

        const int group1 = 102 * 512;
        Assert.Equal(0x00031073u, ReadUInt32(database, group1));
        Assert.Equal(2u, ReadUInt32(database, group1 + 4));
        Assert.Equal(0x00020001u, ReadUInt32(database, group1 + 0x10));
        Assert.Equal(7_000u, ReadUInt32(database, group1 + 0x28));
        Assert.Equal("Loose", ReadName(database, group1 + 0x40));

        Assert.Equal(
            songA,
            image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\0001\\00010001.WMA"));
        Assert.Equal(
            songB,
            image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\0001\\00010002.WMA"));
        Assert.Equal(
            loose,
            image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\0002\\00020001.WMA"));
        string manifest = Encoding.UTF8.GetString(
            image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\XGRID.TXT"));
        Assert.Contains("S\t1\tAlbum One\n", manifest, StringComparison.Ordinal);
        Assert.Contains("S\t2\tmusic source\n", manifest, StringComparison.Ordinal);
        Assert.Contains("F\t00010001\t", manifest, StringComparison.Ordinal);
        Assert.Contains("Album One/Song A.wma", manifest, StringComparison.Ordinal);
        Assert.Contains("Loose.wma", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportSoundtracks_ReusesUnchangedSongsAndUpdatesChangedOnes()
    {
        using var hdd = new XboxHddTestImage(_directory, "incremental.qcow2", qcow2: true);
        string host = Path.Combine(_directory, "music");
        string album = Path.Combine(host, "Album");
        Directory.CreateDirectory(album);
        string songPath = Path.Combine(album, "A Song.wma");
        string otherPath = Path.Combine(album, "B Other.wma");
        byte[] otherBytes = BuildWma(2_000, 2);
        File.WriteAllBytes(songPath, BuildWma(1_000, 1));
        File.WriteAllBytes(otherPath, otherBytes);
        DateTime baseTime = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(songPath, baseTime);
        File.SetLastWriteTimeUtc(otherPath, baseTime);

        XboxSoundtrackImportResult first =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);
        Assert.Equal(2, first.Copied);
        Assert.Empty(first.Skipped);
        byte[] firstDatabase = ReadDatabase(hdd.Path);
        byte[] firstSong = ReadWma(hdd.Path, "0001\\00010001.WMA");
        byte[] firstOther = ReadWma(hdd.Path, "0001\\00010002.WMA");

        XboxSoundtrackImportResult second =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);
        Assert.Equal(0, second.Copied);
        Assert.Equal(0, second.Converted);
        Assert.Equal(2, second.Reused);
        Assert.Equal(2, second.Songs);
        Assert.Empty(second.Skipped);
        Assert.Equal(firstDatabase, ReadDatabase(hdd.Path));
        Assert.Equal(firstSong, ReadWma(hdd.Path, "0001\\00010001.WMA"));
        Assert.Equal(firstOther, ReadWma(hdd.Path, "0001\\00010002.WMA"));

        byte[] changedSong = BuildWma(3_000, 4);
        File.WriteAllBytes(songPath, changedSong);
        File.SetLastWriteTimeUtc(songPath, baseTime.AddMinutes(1));
        byte[] newSong = BuildWma(4_000, 5);
        File.WriteAllBytes(Path.Combine(album, "C New.wma"), newSong);

        XboxSoundtrackImportResult third =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);
        Assert.Equal(1, third.Soundtracks);
        Assert.Equal(3, third.Songs);
        Assert.Equal(2, third.Copied);
        Assert.Equal(0, third.Converted);
        Assert.Equal(1, third.Reused);
        Assert.Empty(third.Skipped);
        Assert.Equal(changedSong, ReadWma(hdd.Path, "0001\\00010001.WMA"));
        Assert.Equal(otherBytes, ReadWma(hdd.Path, "0001\\00010002.WMA"));
        Assert.Equal(newSong, ReadWma(hdd.Path, "0001\\00010003.WMA"));
        byte[] thirdDatabase = ReadDatabase(hdd.Path);
        Assert.Equal(1u, ReadUInt32(thirdDatabase, 4));
        Assert.Equal(2u, ReadUInt32(thirdDatabase, 8));
        Assert.Equal(4u, ReadUInt32(thirdDatabase, 0x19C));
        const int group0 = 101 * 512;
        Assert.Equal(3u, ReadUInt32(thirdDatabase, 512 + 8));
        Assert.Equal(0x00010001u, ReadUInt32(thirdDatabase, group0 + 0x10));
        Assert.Equal(0x00010002u, ReadUInt32(thirdDatabase, group0 + 0x14));
        Assert.Equal(0x00010003u, ReadUInt32(thirdDatabase, group0 + 0x18));
        Assert.Equal(3_000u, ReadUInt32(thirdDatabase, group0 + 0x28));
        Assert.Equal(2_000u, ReadUInt32(thirdDatabase, group0 + 0x2C));
        Assert.Equal(4_000u, ReadUInt32(thirdDatabase, group0 + 0x30));
        Assert.Equal("A Song", ReadName(thirdDatabase, group0 + 0x40));
        Assert.Equal("B Other", ReadName(thirdDatabase, group0 + 0x80));
        Assert.Equal("C New", ReadName(thirdDatabase, group0 + 0xC0));

        File.Delete(otherPath);
        File.Delete(Path.Combine(album, "C New.wma"));
        XboxSoundtrackImportResult fourth =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);
        Assert.Equal(1, fourth.Songs);
        Assert.Equal(1, fourth.Reused);
        Assert.Equal(0, fourth.Copied);
        Assert.Empty(fourth.Skipped);
        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        XboxHddPartition e = image.FindPartition("E")!;
        IReadOnlyList<FatxFileSystem.Entry> files =
            image.ListDirectory(e, "\\TDATA\\FFFE0000\\MUSIC\\0001");
        FatxFileSystem.Entry only = Assert.Single(files);
        Assert.Equal("00010001.WMA", only.Name);
        byte[] finalDatabase = image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\ST.DB");
        Assert.Equal(1u, ReadUInt32(finalDatabase, 512 + 8));
        Assert.Equal(2u, ReadUInt32(finalDatabase, 0x19C));
    }

    [Fact]
    public void ImportSoundtracks_PreservesConsoleMusicAndRefusesAConsoleConflict()
    {
        using var hdd = new XboxHddTestImage(_directory, "console.qcow2", qcow2: true);
        XboxHddWriter.CreateDirectory(hdd.Path, "E", "\\", "TDATA");
        XboxHddWriter.CreateDirectory(hdd.Path, "E", "\\TDATA", "FFFE0000");
        XboxHddWriter.CreateDirectory(hdd.Path, "E", "\\TDATA\\FFFE0000", "MUSIC");
        string consoleSource = WriteBytes(
            Path.Combine("console", "ST.DB"),
            [0x10, 0x20, 0x30]);
        XboxHddWriter.ImportFile(
            hdd.Path,
            "E",
            "\\TDATA\\FFFE0000\\MUSIC",
            consoleSource);
        string host = Path.Combine(_directory, "music");
        Directory.CreateDirectory(host);
        _ = WriteBytes(Path.Combine("music", "Song.wma"), BuildWma(1_500, 1));

        XboxSoundtrackImportResult result =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);

        Assert.True(result.PreservedConsoleMusic);
        Assert.Equal(1, result.Soundtracks);
        Assert.Equal(1, result.Songs);
        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            XboxHddPartition e = image.FindPartition("E")!;
            FatxFileSystem.Entry console = Assert.Single(
                image.ListDirectory(e, "\\TDATA\\FFFE0000"),
                entry => string.Equals(entry.Name, "MUSIC.console", StringComparison.Ordinal));
            Assert.True(console.IsDirectory);
            Assert.Equal(
                [0x10, 0x20, 0x30],
                image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC.console\\ST.DB"));
            Assert.Contains(
                image.ListDirectory(e, "\\TDATA\\FFFE0000\\MUSIC"),
                entry => string.Equals(entry.Name, "XGRID.TXT", StringComparison.Ordinal));
        }

        XboxSoundtrackImportResult next =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);
        Assert.False(next.PreservedConsoleMusic);
        Assert.Equal(1, next.Reused);
        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            XboxHddPartition e = image.FindPartition("E")!;
            Assert.Contains(
                image.ListDirectory(e, "\\TDATA\\FFFE0000"),
                entry => string.Equals(entry.Name, "MUSIC.console", StringComparison.Ordinal)
                         && entry.IsDirectory);
            Assert.Equal(
                [0x10, 0x20, 0x30],
                image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC.console\\ST.DB"));
        }

        using var conflict = new XboxHddTestImage(_directory, "conflict.qcow2", qcow2: true);
        XboxHddWriter.CreateDirectory(conflict.Path, "E", "\\", "TDATA");
        XboxHddWriter.CreateDirectory(conflict.Path, "E", "\\TDATA", "FFFE0000");
        XboxHddWriter.CreateDirectory(conflict.Path, "E", "\\TDATA\\FFFE0000", "MUSIC");
        XboxHddWriter.CreateDirectory(conflict.Path, "E", "\\TDATA\\FFFE0000", "MUSIC.console");
        XboxHddWriter.ImportFile(
            conflict.Path,
            "E",
            "\\TDATA\\FFFE0000\\MUSIC",
            consoleSource);
        byte[] imageBefore = File.ReadAllBytes(conflict.Path);
        byte[] backupBefore = File.ReadAllBytes(XboxHddWriter.BackupPath(conflict.Path));

        IOException error = Assert.Throws<IOException>(
            () => XboxHddWriter.ImportSoundtracks(
                conflict.Path,
                host,
                ffmpegPath: string.Empty));

        Assert.Contains("MUSIC.console", error.Message, StringComparison.Ordinal);
        Assert.Equal(imageBefore, File.ReadAllBytes(conflict.Path));
        Assert.Equal(backupBefore, File.ReadAllBytes(XboxHddWriter.BackupPath(conflict.Path)));
    }

    [Fact]
    public void ImportSoundtracks_RejectsEmptyFoldersMissingFfmpegAndReadOnlyImages()
    {
        using var hdd = new XboxHddTestImage(_directory, "reject.qcow2", qcow2: true);
        string empty = Path.Combine(_directory, "empty");
        Directory.CreateDirectory(empty);
        InvalidOperationException emptyError = Assert.Throws<InvalidOperationException>(
            () => XboxHddWriter.ImportSoundtracks(hdd.Path, empty, ffmpegPath: string.Empty));
        Assert.Contains("No supported music files", emptyError.Message, StringComparison.Ordinal);
        Assert.False(XboxHddWriter.HasBackup(hdd.Path));
        byte[] before = File.ReadAllBytes(hdd.Path);

        _ = WriteBytes(Path.Combine("mp3-only", "Song.mp3"), [1, 2, 3]);
        string mp3Only = Path.Combine(_directory, "mp3-only");
        InvalidOperationException mp3Error = Assert.Throws<InvalidOperationException>(
            () => XboxHddWriter.ImportSoundtracks(hdd.Path, mp3Only, ffmpegPath: string.Empty));
        Assert.Contains("ffmpeg", mp3Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, File.ReadAllBytes(hdd.Path));
        Assert.False(XboxHddWriter.HasBackup(hdd.Path));

        Assert.Throws<FileNotFoundException>(
            () => XboxHddWriter.ImportSoundtracks(
                hdd.Path,
                mp3Only,
                Path.Combine(_directory, "missing-ffmpeg.exe")));
        Assert.Equal(before, File.ReadAllBytes(hdd.Path));

        File.SetAttributes(hdd.Path, File.GetAttributes(hdd.Path) | FileAttributes.ReadOnly);
        try
        {
            IOException readOnlyError = Assert.Throws<IOException>(
                () => XboxHddWriter.ImportSoundtracks(
                    hdd.Path,
                    mp3Only,
                    ffmpegPath: string.Empty));
            Assert.Contains("read-only", readOnlyError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before, File.ReadAllBytes(hdd.Path));
        }
        finally
        {
            File.SetAttributes(hdd.Path, File.GetAttributes(hdd.Path) & ~FileAttributes.ReadOnly);
        }
    }

    [Fact]
    public void ImportSoundtracks_TruncatesXboxDatabaseNamesToThirtyOneCharacters()
    {
        using var hdd = new XboxHddTestImage(_directory, "names.qcow2", qcow2: true);
        string host = Path.Combine(_directory, "names");
        string longTrack = new string('T', 40);
        string longSong = new string('S', 40) + ".wma";
        string trackFolder = Path.Combine(host, longTrack);
        Directory.CreateDirectory(trackFolder);
        File.WriteAllBytes(Path.Combine(trackFolder, longSong), BuildWma(1_000, 1));

        XboxSoundtrackImportResult result =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host, ffmpegPath: string.Empty);

        Assert.Equal(1, result.Songs);
        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        XboxHddPartition e = image.FindPartition("E")!;
        byte[] database = image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\ST.DB");
        Assert.Equal(new string('T', 31), ReadName(database, 512 + 0x160));
        Assert.Equal(new string('S', 31), ReadName(database, (101 * 512) + 0x40));
        string manifest = Encoding.UTF8.GetString(
            image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\XGRID.TXT"));
        Assert.Contains("S\t1\t" + longTrack, manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void AsfDuration_ReadsPlayDurationMinusPreroll()
    {
        string path = WriteBytes(
            Path.Combine("duration", "valid.wma"),
            BuildWma(12_345, 0, prerollMs: 500));
        Assert.Equal(12_345u, AsfDuration.ReadMilliseconds(path));
        string invalid = WriteBytes(Path.Combine("duration", "bad.wma"), [1, 2, 3, 4]);
        Assert.Equal(0u, AsfDuration.ReadMilliseconds(invalid));
    }

    [Fact]
    public void ImportSoundtracks_CopiesWmaWhenFfmpegIsAvailableButCannotDecodeIt()
    {
        string? ffmpeg = SoundtrackEncoder.FindFfmpeg(null);
        if (ffmpeg is null)
        {
            return;
        }

        using var hdd = new XboxHddTestImage(_directory, "wma-fallback.qcow2", qcow2: true);
        string host = Path.Combine(_directory, "wma-fallback-music");
        Directory.CreateDirectory(host);
        byte[] song = BuildWma(1_250, 3);
        _ = WriteBytes(Path.Combine("wma-fallback-music", "Song.wma"), song);

        XboxSoundtrackImportResult result =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host);

        Assert.Equal(1, result.Soundtracks);
        Assert.Equal(1, result.Songs);
        Assert.Equal(0, result.Converted);
        Assert.Equal(1, result.Copied);
        Assert.Empty(result.Skipped);
        Assert.Equal(song, ReadWma(hdd.Path, "0001\\00010001.WMA"));
    }

    [Fact]
    public void ImportSoundtracks_ConvertsWavWhenFfmpegIsAvailable()
    {
        string? ffmpeg = SoundtrackEncoder.FindFfmpeg(null);
        if (ffmpeg is null)
        {
            return;
        }

        using var hdd = new XboxHddTestImage(_directory, "wav.qcow2", qcow2: true);
        string host = Path.Combine(_directory, "wav-music");
        Directory.CreateDirectory(Path.Combine(host, "Tone Album"));
        _ = WriteBytes(Path.Combine("wav-music", "Tone Album", "Tone.wav"), BuildWav(200));

        XboxSoundtrackImportResult result =
            XboxHddWriter.ImportSoundtracks(hdd.Path, host);

        Assert.Equal(1, result.Soundtracks);
        Assert.Equal(1, result.Songs);
        Assert.Equal(1, result.Converted);
        Assert.Equal(0, result.Copied);
        Assert.Empty(result.Skipped);
        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        XboxHddPartition e = image.FindPartition("E")!;
        byte[] wma = image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\0001\\00010001.WMA");
        Assert.True(wma.Length > 134);
        Assert.True(wma.AsSpan(0, 16).SequenceEqual(AsfHeaderGuid));
        uint durationMs = AsfDuration.ReadMilliseconds(new MemoryStream(wma));
        Assert.True(durationMs > 0);
        byte[] database = image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\ST.DB");
        Assert.Equal(durationMs, ReadUInt32(database, (101 * 512) + 0x28));
    }

    private static byte[] BuildWma(uint durationMs, byte salt, uint prerollMs = 1_000)
    {
        const int headerSize = 30;
        const int filePropertiesSize = 24 + 80;
        byte[] file = new byte[headerSize + filePropertiesSize + 32 + (salt % 17)];
        AsfHeaderGuid.CopyTo(file.AsSpan(0, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(
            file.AsSpan(16, 8),
            headerSize + filePropertiesSize);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24, 4), 1);
        file[28] = 1;
        file[29] = 2;
        FilePropertiesGuid.CopyTo(file.AsSpan(headerSize, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(
            file.AsSpan(headerSize + 16, 8),
            filePropertiesSize);
        int propertiesStart = headerSize + 24;
        ulong playDuration = ((ulong)durationMs + prerollMs) * 10_000UL;
        BinaryPrimitives.WriteUInt64LittleEndian(
            file.AsSpan(propertiesStart + 40, 8),
            playDuration);
        BinaryPrimitives.WriteUInt64LittleEndian(
            file.AsSpan(propertiesStart + 56, 8),
            prerollMs);
        for (int index = propertiesStart + 80; index < file.Length; index++)
        {
            file[index] = (byte)((index + salt) % 251);
        }

        return file;
    }

    private static byte[] BuildWav(int milliseconds)
    {
        const int sampleRate = 44_100;
        const int channels = 2;
        const int bytesPerSample = 2;
        int frames = sampleRate * milliseconds / 1_000;
        int dataSize = frames * channels * bytesPerSample;
        byte[] wav = new byte[44 + dataSize];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(4, 4), (uint)(36 + dataSize));
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(
            wav.AsSpan(28, 4),
            sampleRate * channels * bytesPerSample);
        BinaryPrimitives.WriteUInt16LittleEndian(
            wav.AsSpan(32, 2),
            channels * bytesPerSample);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(40, 4), (uint)dataSize);
        return wav;
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }

    private static string ReadName(byte[] data, int offset)
    {
        var characters = new List<char>();
        for (int index = 0; index < 32; index++)
        {
            char character = (char)BinaryPrimitives.ReadUInt16LittleEndian(
                data.AsSpan(offset + (index * 2), 2));
            if (character == '\0')
            {
                break;
            }

            characters.Add(character);
        }

        return new string(characters.ToArray());
    }

    private static byte[] ReadDatabase(string imagePath)
    {
        using XboxHddImage image = XboxHddImage.Open(imagePath);
        XboxHddPartition e = image.FindPartition("E")!;
        return image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\ST.DB");
    }

    private static byte[] ReadWma(string imagePath, string relativePath)
    {
        using XboxHddImage image = XboxHddImage.Open(imagePath);
        XboxHddPartition e = image.FindPartition("E")!;
        return image.ReadFile(e, "\\TDATA\\FFFE0000\\MUSIC\\" + relativePath);
    }

    private string WriteBytes(string relativePath, byte[] content)
    {
        string path = Path.Combine(_directory, relativePath);
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(path, content);
        return path;
    }
}
