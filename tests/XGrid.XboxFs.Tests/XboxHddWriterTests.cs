using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxHddWriterTests : IDisposable
{
    private readonly string _directory;

    public XboxHddWriterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-hdd-writer-" + Guid.NewGuid().ToString("N"));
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
            // A leftover temporary folder must not fail a test run.
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportFile_RoundTripsThroughRawAndQcow2Images(bool qcow2)
    {
        using var hdd = new XboxHddTestImage(
            _directory,
            qcow2 ? "round.qcow2" : "round.raw",
            qcow2);
        byte[] data = Enumerable.Range(0, 70_000)
            .Select(index => (byte)(index % 251))
            .ToArray();
        string source = WriteBytes("payload.bin", data);

        FatxVolumeSpace before;
        using (XboxHddImage original = XboxHddImage.Open(hdd.Path))
        {
            before = original.TryGetSpace(original.FindPartition("F")!)!;
        }

        XboxHddWriter.ImportFile(hdd.Path, "F", "\\", source);

        Assert.True(XboxHddWriter.HasBackup(hdd.Path));
        using (XboxHddImage backup = XboxHddImage.Open(XboxHddWriter.BackupPath(hdd.Path)))
        {
            Assert.Empty(backup.ListDirectory(backup.FindPartition("F")!));
        }

        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            Assert.Equal(qcow2, image.IsQcow2);
            Assert.Equal(hdd.Path, image.ImagePath);
            XboxHddPartition partition = image.FindPartition("F")!;
            FatxFileSystem.Entry entry = Assert.Single(image.ListDirectory(partition));
            Assert.Equal("payload.bin", entry.Name);
            Assert.Equal((uint)data.Length, entry.Size);
            Assert.Equal(data, image.ReadFile(partition, "\\payload.bin"));

            FatxVolumeSpace after = image.TryGetSpace(partition)!;
            uint expectedClusters = (uint)((data.Length + before.ClusterBytes - 1) / before.ClusterBytes);
            Assert.Equal(before.FreeClusters - expectedClusters, after.FreeClusters);
            Assert.True(after.UsedBytes >= (ulong)data.Length);
        }

        string exported = Path.Combine(_directory, "exported.bin");
        XboxHddWriter.ExportFile(hdd.Path, "F", "\\payload.bin", exported);
        Assert.Equal(data, File.ReadAllBytes(exported));
    }

    [Fact]
    public void FolderInstall_RenameDelete_WorkTogether()
    {
        using var hdd = new XboxHddTestImage(_directory, "ops.qcow2", qcow2: true);
        XboxHddWriter.CreateDirectory(hdd.Path, "F", "\\", "SAVED");
        string source = WriteBytes("slot.dat", Encoding.ASCII.GetBytes("save data"));
        XboxHddWriter.ImportFile(hdd.Path, "F", "\\SAVED", source);

        XboxHddWriter.Rename(hdd.Path, "F", "\\", "SAVED", "DATA");
        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            XboxHddPartition partition = image.FindPartition("F")!;
            FatxFileSystem.Entry folder = Assert.Single(image.ListDirectory(partition));
            Assert.Equal("DATA", folder.Name);
            Assert.True(folder.IsDirectory);
            Assert.Equal("save data", Encoding.ASCII.GetString(image.ReadFile(partition, "\\DATA\\slot.dat")));
        }

        XboxHddWriter.Delete(hdd.Path, "F", "\\DATA", "slot.dat", recursive: false);
        XboxHddWriter.Delete(hdd.Path, "F", "\\", "DATA", recursive: true);
        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            Assert.Empty(image.ListDirectory(image.FindPartition("F")!));
        }

        using XboxHddImage backup = XboxHddImage.Open(XboxHddWriter.BackupPath(hdd.Path));
        Assert.Single(backup.ListDirectory(backup.FindPartition("F")!));
    }

    [Fact]
    public void ImportFolder_CopiesNestedTreeAndHonoursOverwrite()
    {
        using var hdd = new XboxHddTestImage(_directory, "folder.qcow2", qcow2: true);
        string host = Path.Combine(_directory, "install");
        Directory.CreateDirectory(Path.Combine(host, "sub"));
        WriteBytes(Path.Combine("install", "default.xbe"), Encoding.ASCII.GetBytes("dashboard"));
        WriteBytes(Path.Combine("install", "sub", "readme.txt"), Encoding.ASCII.GetBytes("hello"));

        XboxHddWriter.ImportFolder(hdd.Path, "F", "\\", host);

        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            XboxHddPartition partition = image.FindPartition("F")!;
            IReadOnlyList<FatxFileSystem.Entry> root = image.ListDirectory(partition);
            Assert.Equal(2, root.Count);
            Assert.Contains(root, entry => string.Equals(entry.Name, "default.xbe", StringComparison.Ordinal) && !entry.IsDirectory);
            Assert.Contains(root, entry => string.Equals(entry.Name, "sub", StringComparison.Ordinal) && entry.IsDirectory);
            Assert.Equal(
                "dashboard",
                Encoding.ASCII.GetString(image.ReadFile(partition, "\\default.xbe")));
            Assert.Equal(
                "hello",
                Encoding.ASCII.GetString(image.ReadFile(partition, "\\sub\\readme.txt")));
        }

        WriteBytes(Path.Combine("install", "default.xbe"), Encoding.ASCII.GetBytes("replaced"));
        IOException conflict = Assert.Throws<IOException>(
            () => XboxHddWriter.ImportFolder(hdd.Path, "F", "\\", host, overwrite: false));
        Assert.Contains("already exists", conflict.Message, StringComparison.Ordinal);

        XboxHddWriter.ImportFolder(hdd.Path, "F", "\\", host, overwrite: true);
        using XboxHddImage updated = XboxHddImage.Open(hdd.Path);
        XboxHddPartition updatedPartition = updated.FindPartition("F")!;
        Assert.Equal(
            "replaced",
            Encoding.ASCII.GetString(updated.ReadFile(updatedPartition, "\\default.xbe")));
    }

    [Fact]
    public void ImportGuards_RejectLargeFileFolderAndFileCount()
    {
        using var hdd = new XboxHddTestImage(_directory, "limits.qcow2", qcow2: true);
        string largeFile = WriteBytes("large.bin", new byte[11]);
        Assert.Throws<IOException>(() => XboxHddWriter.ImportFile(
            hdd.Path,
            "F",
            "\\",
            largeFile,
            limits: new XboxHddLimits(10, 100, 10)));

        string folder = Path.Combine(_directory, "too-big-folder");
        Directory.CreateDirectory(folder);
        WriteBytes(Path.Combine("too-big-folder", "one.bin"), new byte[8]);
        WriteBytes(Path.Combine("too-big-folder", "two.bin"), new byte[8]);
        IOException folderError = Assert.Throws<IOException>(() => XboxHddWriter.ImportFolder(
            hdd.Path,
            "F",
            "\\",
            folder,
            limits: new XboxHddLimits(100, 15, 10)));
        Assert.Contains("import limit", folderError.Message, StringComparison.Ordinal);

        string many = Path.Combine(_directory, "too-many-files");
        Directory.CreateDirectory(many);
        for (int index = 0; index < 3; index++)
        {
            WriteBytes(Path.Combine("too-many-files", $"f{index}.bin"), new byte[1]);
        }

        IOException countError = Assert.Throws<IOException>(() => XboxHddWriter.ImportFolder(
            hdd.Path,
            "F",
            "\\",
            many,
            limits: new XboxHddLimits(100, 1000, 2)));
        Assert.Contains("more than 2 files", countError.Message, StringComparison.Ordinal);
        Assert.False(XboxHddWriter.HasBackup(hdd.Path));
        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        Assert.Empty(image.ListDirectory(image.FindPartition("F")!));
    }

    [Fact]
    public void FullDisk_LeavesImageAndBackupUnchanged()
    {
        using var hdd = new XboxHddTestImage(_directory, "full.qcow2", qcow2: true);
        string seed = WriteBytes("seed.bin", new byte[1024]);
        XboxHddWriter.ImportFile(hdd.Path, "F", "\\", seed);
        byte[] imageBefore = File.ReadAllBytes(hdd.Path);
        byte[] backupBefore = File.ReadAllBytes(XboxHddWriter.BackupPath(hdd.Path));

        string huge = Path.Combine(_directory, "huge.bin");
        using (var stream = new FileStream(huge, FileMode.CreateNew, FileAccess.Write))
        {
            stream.SetLength((long)XboxHddTestImage.FSectorCount * 512);
        }

        IOException error = Assert.Throws<IOException>(
            () => XboxHddWriter.ImportFile(hdd.Path, "F", "\\", huge));
        Assert.Contains("free space", error.Message, StringComparison.Ordinal);

        Assert.Equal(imageBefore, File.ReadAllBytes(hdd.Path));
        Assert.Equal(backupBefore, File.ReadAllBytes(XboxHddWriter.BackupPath(hdd.Path)));
        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        Assert.Equal("seed.bin", Assert.Single(image.ListDirectory(image.FindPartition("F")!)).Name);
        Assert.False(Directory.EnumerateFiles(_directory, "*.xgrid-hdd-edit-*.tmp").Any());
    }

    [Fact]
    public void ReadOnlyImage_RejectsEditAndLeavesImageAndBackupUnchanged()
    {
        using var hdd = new XboxHddTestImage(_directory, "readonly-image.qcow2", qcow2: true);
        string seed = WriteBytes("seed.bin", new byte[2048]);
        XboxHddWriter.ImportFile(hdd.Path, "F", "\\", seed);
        byte[] imageBefore = File.ReadAllBytes(hdd.Path);
        byte[] backupBefore = File.ReadAllBytes(XboxHddWriter.BackupPath(hdd.Path));
        string next = WriteBytes("next.bin", new byte[3072]);

        File.SetAttributes(hdd.Path, File.GetAttributes(hdd.Path) | FileAttributes.ReadOnly);
        IOException error = Assert.Throws<IOException>(
            () => XboxHddWriter.ImportFile(hdd.Path, "F", "\\", next));
        Assert.Contains("read-only", error.Message, StringComparison.Ordinal);

        Assert.Equal(imageBefore, File.ReadAllBytes(hdd.Path));
        Assert.Equal(backupBefore, File.ReadAllBytes(XboxHddWriter.BackupPath(hdd.Path)));
        using XboxHddImage image = XboxHddImage.Open(hdd.Path);
        XboxHddPartition partition = image.FindPartition("F")!;
        Assert.Equal("seed.bin", Assert.Single(image.ListDirectory(partition)).Name);
        Assert.False(Directory.EnumerateFiles(_directory, "*.xgrid-hdd-edit-*.tmp").Any());
    }

    [Fact]
    public void ReadOnlyFolder_RejectsWritesAndProtectsAncestors()
    {
        using var hdd = new XboxHddTestImage(_directory, "readonly.qcow2", qcow2: true);
        XboxHddWriter.CreateDirectory(hdd.Path, "F", "\\", "LOCKED");
        XboxHddWriter.CreateDirectory(hdd.Path, "F", "\\LOCKED", "INNER");
        hdd.SetRootEntryReadOnly("F", "LOCKED");

        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            FatxFileSystem.Entry folder = Assert.Single(image.ListDirectory(image.FindPartition("F")!));
            Assert.True(folder.IsReadOnly);
        }

        string source = WriteBytes("blocked.bin", new byte[64]);
        IOException direct = Assert.Throws<IOException>(
            () => XboxHddWriter.ImportFile(hdd.Path, "F", "\\LOCKED", source));
        Assert.Contains("read-only", direct.Message, StringComparison.Ordinal);
        IOException nested = Assert.Throws<IOException>(
            () => XboxHddWriter.ImportFile(hdd.Path, "F", "\\LOCKED\\INNER", source));
        Assert.Contains("read-only", nested.Message, StringComparison.Ordinal);
        Assert.Throws<IOException>(() => XboxHddWriter.CreateDirectory(hdd.Path, "F", "\\LOCKED", "NEW"));
        Assert.Throws<IOException>(() => XboxHddWriter.Rename(hdd.Path, "F", "\\", "LOCKED", "MOVED"));
        Assert.Throws<IOException>(
            () => XboxHddWriter.Delete(hdd.Path, "F", "\\", "LOCKED", recursive: true));

        using XboxHddImage verify = XboxHddImage.Open(hdd.Path);
        XboxHddPartition partition = verify.FindPartition("F")!;
        Assert.Equal("LOCKED", Assert.Single(verify.ListDirectory(partition)).Name);
        Assert.Equal("INNER", Assert.Single(verify.ListDirectory(partition, "\\LOCKED")).Name);
    }

    [Fact]
    public void ClearCache_FormatsOnlyGameCachePartitions()
    {
        using var hdd = new XboxHddTestImage(_directory, "cache.qcow2", qcow2: true);
        string source = WriteBytes("cache.bin", Encoding.ASCII.GetBytes("temporary cache"));
        XboxHddWriter.ImportFile(hdd.Path, "X", "\\", source);
        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            XboxHddPartition x = image.FindPartition("X")!;
            Assert.Single(image.ListDirectory(x));
        }

        Assert.Throws<InvalidOperationException>(
            () => XboxHddWriter.ClearCachePartition(hdd.Path, "E"));
        XboxHddWriter.ClearCachePartition(hdd.Path, "X");

        using XboxHddImage cleared = XboxHddImage.Open(hdd.Path);
        XboxHddPartition partition = cleared.FindPartition("X")!;
        Assert.Empty(cleared.ListDirectory(partition));
        Assert.True(cleared.TryGetSpace(partition)!.FreeClusters > 0);
    }

    [Fact]
    public void Restore_ReturnsToPreviousStateAndKeepsBackup()
    {
        using var hdd = new XboxHddTestImage(_directory, "restore.qcow2", qcow2: true);
        string first = WriteBytes("first.bin", Encoding.ASCII.GetBytes("first"));
        string second = WriteBytes("second.bin", Encoding.ASCII.GetBytes("second"));
        XboxHddWriter.ImportFile(hdd.Path, "F", "\\", first);
        XboxHddWriter.ImportFile(hdd.Path, "F", "\\", second);

        XboxHddWriter.Restore(hdd.Path);

        Assert.True(XboxHddWriter.HasBackup(hdd.Path));
        using (XboxHddImage image = XboxHddImage.Open(hdd.Path))
        {
            XboxHddPartition partition = image.FindPartition("F")!;
            Assert.Equal("first.bin", Assert.Single(image.ListDirectory(partition)).Name);
            Assert.Equal("first", Encoding.ASCII.GetString(image.ReadFile(partition, "\\first.bin")));
        }

        byte[] liveBefore = File.ReadAllBytes(hdd.Path);
        string backup = XboxHddWriter.BackupPath(hdd.Path);
        File.WriteAllBytes(backup, new byte[1024]);
        Assert.Throws<InvalidDataException>(() => XboxHddWriter.Restore(hdd.Path));
        Assert.Equal(liveBefore, File.ReadAllBytes(hdd.Path));
    }

    [Fact]
    public void ExportFile_RejectsTheImagePathAsItsOwnDestination()
    {
        using var hdd = new XboxHddTestImage(_directory, "self-export.qcow2", qcow2: true);
        string seed = WriteBytes("seed.bin", new byte[2048]);
        XboxHddWriter.ImportFile(hdd.Path, "F", "\\", seed);
        byte[] imageBefore = File.ReadAllBytes(hdd.Path);

        IOException error = Assert.Throws<IOException>(
            () => XboxHddWriter.ExportFile(hdd.Path, "F", "\\seed.bin", hdd.Path));

        Assert.Contains("cannot be the hard-disk image", error.Message, StringComparison.Ordinal);
        Assert.Equal(imageBefore, File.ReadAllBytes(hdd.Path));
    }

    [Fact]
    public void Restore_WithoutABackupIsRefused()
    {
        using var hdd = new XboxHddTestImage(_directory, "nobackup.qcow2", qcow2: true);
        Assert.False(XboxHddWriter.HasBackup(hdd.Path));
        Assert.Throws<FileNotFoundException>(() => XboxHddWriter.Restore(hdd.Path));
    }

    [Fact]
    public void ReadOnlyImage_IsRefusedForWritesButStillReadable()
    {
        using var hdd = new XboxHddTestImage(_directory, "readonly-image.raw", qcow2: false);
        string source = WriteBytes("blocked.bin", new byte[64]);
        File.SetAttributes(hdd.Path, FileAttributes.ReadOnly);
        try
        {
            IOException error = Assert.Throws<IOException>(
                () => XboxHddWriter.ImportFile(hdd.Path, "F", "\\", source));
            Assert.Contains("read-only", error.Message, StringComparison.Ordinal);

            using XboxHddImage image = XboxHddImage.Open(hdd.Path);
            Assert.Empty(image.ListDirectory(image.FindPartition("F")!));
        }
        finally
        {
            File.SetAttributes(hdd.Path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void CorruptPartitionTable_IsRejected()
    {
        using var hdd = new XboxHddTestImage(_directory, "corrupt.qcow2", qcow2: true, includeF: false);
        hdd.CorruptPartitionTable();
        Assert.Throws<InvalidDataException>(() => XboxHddImage.Open(hdd.Path));
    }

    [Fact]
    public void Import_RefusesAMissingPartition()
    {
        using var hdd = new XboxHddTestImage(_directory, "missing-g.qcow2", qcow2: true);
        string source = WriteBytes("file.bin", new byte[16]);
        Assert.Throws<InvalidDataException>(
            () => XboxHddWriter.ImportFile(hdd.Path, "G", "\\", source));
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
