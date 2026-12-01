using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using XGrid.Storage;
using Xunit;

namespace XGrid.XboxFs.Tests;

/// <summary>
/// Pins single-file import into a FATX memory unit: root and subdirectory
/// placement, multi-cluster chains, directory growth, duplicate names, full
/// cards and rollback when an import fails.
/// </summary>
public sealed class MemoryCardWriterTests : IDisposable
{
    private const uint RootLba = 24;
    private const uint ClusterSectors = 4;

    private readonly string _directory;

    public MemoryCardWriterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-memory-writer-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void Import_WritesAFileToTheRoot()
    {
        string card = Card("root.img");
        string source = Source("hello.txt", "hello save");

        MemoryCardWriter.Import(card, "\\", source);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        FatxFileSystem.Entry entry = Assert.Single(image.ListDirectory("\\"));
        Assert.Equal("hello.txt", entry.Name);
        Assert.Equal((uint)new FileInfo(source).Length, entry.Size);
        Assert.Equal("hello save", Encoding.ASCII.GetString(image.ReadFile("\\hello.txt")));
    }

    [Fact]
    public void Import_FollowsAMultiClusterChain()
    {
        string card = Card("chain.img");
        byte[] data = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        string source = Path.Combine(_directory, "big.bin");
        File.WriteAllBytes(source, data);

        MemoryCardWriter.Import(card, "\\", source);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Equal(data, image.ReadFile("\\big.bin"));
    }

    [Fact]
    public void Import_WritesIntoASubdirectory()
    {
        string card = Card("sub.img");
        WriteDirectoryEntry(card, "SAVEDATA", cluster: 2);
        string source = Source("slot.dat", "inside a folder");

        MemoryCardWriter.Import(card, "\\SAVEDATA", source);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        FatxFileSystem.Entry entry = Assert.Single(image.ListDirectory("\\SAVEDATA"));
        Assert.Equal("slot.dat", entry.Name);
        Assert.Equal("inside a folder", Encoding.ASCII.GetString(image.ReadFile("\\SAVEDATA\\slot.dat")));
    }

    [Fact]
    public void Import_RefusesADuplicateName()
    {
        string card = Card("duplicate.img");
        string source = Source("save.dat", "first");
        MemoryCardWriter.Import(card, "\\", source);

        IOException error = Assert.Throws<IOException>(() => MemoryCardWriter.Import(card, "\\", source));
        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_RefusesAnUnsupportedName()
    {
        string card = Card("name.img");
        string source = Source("caf\u00e9.txt", "accents are not FATX names");

        IOException error = Assert.Throws<IOException>(() => MemoryCardWriter.Import(card, "\\", source));
        Assert.Contains("characters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_RefusesWhenTheCardIsFull()
    {
        string card = SmallCard("small.img");
        string source = Path.Combine(_directory, "too-big.bin");
        File.WriteAllBytes(source, new byte[200 * 1024]);

        IOException error = Assert.Throws<IOException>(() => MemoryCardWriter.Import(card, "\\", source));
        Assert.Contains("free space", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_LeavesTheCardUnchangedWhenItFails()
    {
        string card = Card("rollback.img");
        string first = Source("first.dat", "keep me");
        MemoryCardWriter.Import(card, "\\", first);
        byte[] before = File.ReadAllBytes(card);
        string large = Path.Combine(_directory, "large.bin");
        File.WriteAllBytes(large, new byte[9 * 1024 * 1024]);

        Assert.Throws<IOException>(() => MemoryCardWriter.Import(card, "\\", large));

        Assert.Equal(before, File.ReadAllBytes(card));
    }

    [Fact]
    public void SuccessfulEdit_KeepsThePreviousImageAsABackup()
    {
        string card = Card("backup.img");
        byte[] original = File.ReadAllBytes(card);
        string source = Source("backup.dat", "new save");

        MemoryCardWriter.Import(card, "\\", source);

        Assert.True(MemoryCardWriter.HasBackup(card));
        Assert.Equal(original, File.ReadAllBytes(MemoryCardWriter.BackupPath(card)));
    }

    [Fact]
    public void FailedEdit_DoesNotReplaceTheGoodBackup()
    {
        string card = Card("backup-failed.img");
        string source = Source("backup-failed.dat", "first");
        MemoryCardWriter.Import(card, "\\", source);
        byte[] backup = File.ReadAllBytes(MemoryCardWriter.BackupPath(card));

        Assert.Throws<IOException>(() => MemoryCardWriter.Import(card, "\\", source));

        Assert.Equal(backup, File.ReadAllBytes(MemoryCardWriter.BackupPath(card)));
    }

    [Fact]
    public void Restore_ReplacesTheCardWithThePreEditBackup()
    {
        string card = Card("restore.img");
        MemoryCardWriter.CreateDirectory(card, "\\", "KEEP");
        byte[] afterFolder = File.ReadAllBytes(card);
        MemoryCardWriter.Import(card, "\\", Source("restore.dat", "round trip"));

        MemoryCardWriter.Restore(card);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        FatxFileSystem.Entry entry = Assert.Single(image.ListDirectory());
        Assert.Equal("KEEP", entry.Name);
        Assert.True(entry.IsDirectory);
        Assert.Equal(afterFolder, File.ReadAllBytes(card));
    }

    [Fact]
    public void Restore_WithoutABackupIsRefused()
    {
        string card = Card("restore-missing.img");

        Assert.False(MemoryCardWriter.HasBackup(card));
        Assert.Throws<FileNotFoundException>(() => MemoryCardWriter.Restore(card));
    }

    [Fact]
    public void Import_GrowsAFullRootDirectory()
    {
        string card = Card("full-root.img");
        FillRoot(card, 32);
        string source = Source("new.bin", "new file");

        MemoryCardWriter.Import(card, "\\", source);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Equal(33, image.ListDirectory("\\").Count);
        Assert.Equal("new file", Encoding.ASCII.GetString(image.ReadFile("\\new.bin")));
    }

    [Fact]
    public void CreateDirectory_CreatesAnEmptyFolder()
    {
        string card = Card("mkdir.img");

        MemoryCardWriter.CreateDirectory(card, "\\", "SAVEDATA");

        using MemoryCardImage image = MemoryCardImage.Open(card);
        FatxFileSystem.Entry entry = Assert.Single(image.ListDirectory("\\"));
        Assert.True(entry.IsDirectory);
        Assert.Equal("SAVEDATA", entry.Name);
        Assert.Empty(image.ListDirectory("\\SAVEDATA"));
    }

    [Fact]
    public void CreateDirectory_RefusesADuplicateName()
    {
        string card = Card("mkdir-dup.img");
        MemoryCardWriter.CreateDirectory(card, "\\", "SAVEDATA");

        IOException error = Assert.Throws<IOException>(
            () => MemoryCardWriter.CreateDirectory(card, "\\", "savedata"));
        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rename_RenamesAFile()
    {
        string card = Card("rename-file.img");
        string source = Source("old.txt", "rename me");
        MemoryCardWriter.Import(card, "\\", source);

        MemoryCardWriter.Rename(card, "\\", "old.txt", "NEW.TXT");

        using MemoryCardImage image = MemoryCardImage.Open(card);
        FatxFileSystem.Entry entry = Assert.Single(image.ListDirectory("\\"));
        Assert.Equal("NEW.TXT", entry.Name);
        Assert.Equal("rename me", Encoding.ASCII.GetString(image.ReadFile("\\NEW.TXT")));
    }

    [Fact]
    public void Rename_RenamesAFolderAndKeepsItsContents()
    {
        string card = Card("rename-dir.img");
        MemoryCardWriter.CreateDirectory(card, "\\", "SAVEDATA");
        string source = Source("slot.dat", "inside");
        MemoryCardWriter.Import(card, "\\SAVEDATA", source);

        MemoryCardWriter.Rename(card, "\\", "SAVEDATA", "BACKUP");

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Throws<DirectoryNotFoundException>(() => image.ListDirectory("\\SAVEDATA"));
        Assert.Equal("inside", Encoding.ASCII.GetString(image.ReadFile("\\BACKUP\\slot.dat")));
    }

    [Fact]
    public void Rename_RefusesADuplicateName()
    {
        string card = Card("rename-dup.img");
        MemoryCardWriter.Import(card, "\\", Source("a.txt", "a"));
        MemoryCardWriter.Import(card, "\\", Source("b.txt", "b"));

        IOException error = Assert.Throws<IOException>(
            () => MemoryCardWriter.Rename(card, "\\", "a.txt", "b.txt"));
        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Equal("a", Encoding.ASCII.GetString(image.ReadFile("\\a.txt")));
        Assert.Equal("b", Encoding.ASCII.GetString(image.ReadFile("\\b.txt")));
    }

    [Fact]
    public void Rename_CanChangeOnlyTheCase()
    {
        string card = Card("rename-case.img");
        MemoryCardWriter.Import(card, "\\", Source("save.dat", "case"));

        MemoryCardWriter.Rename(card, "\\", "save.dat", "SAVE.DAT");

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Equal("SAVE.DAT", Assert.Single(image.ListDirectory("\\")).Name);
    }

    [Fact]
    public void Rename_RefusesAMissingEntry()
    {
        string card = Card("rename-missing.img");

        Assert.Throws<FileNotFoundException>(
            () => MemoryCardWriter.Rename(card, "\\", "missing.txt", "new.txt"));
    }

    [Fact]
    public void Delete_RemovesAFile()
    {
        string card = Card("delete-file.img");
        MemoryCardWriter.Import(card, "\\", Source("remove.txt", "remove"));

        MemoryCardWriter.Delete(card, "\\", "remove.txt", recursive: false);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Empty(image.ListDirectory("\\"));
    }

    [Fact]
    public void Delete_RemovesAnEmptyFolder()
    {
        string card = Card("delete-empty-dir.img");
        MemoryCardWriter.CreateDirectory(card, "\\", "EMPTY");

        MemoryCardWriter.Delete(card, "\\", "EMPTY", recursive: false);

        using MemoryCardImage image = MemoryCardImage.Open(card);
        Assert.Empty(image.ListDirectory("\\"));
    }

    [Fact]
    public void Delete_RefusesANonEmptyFolderWithoutRecursion()
    {
        string card = Card("delete-nonempty.img");
        MemoryCardWriter.CreateDirectory(card, "\\", "SAVEDATA");
        MemoryCardWriter.Import(card, "\\SAVEDATA", Source("slot.dat", "keep"));
        byte[] before = File.ReadAllBytes(card);

        IOException error = Assert.Throws<IOException>(
            () => MemoryCardWriter.Delete(card, "\\", "SAVEDATA", recursive: false));
        Assert.Contains("not empty", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(card));
    }

    [Fact]
    public void Delete_RemovesANonEmptyFolderRecursively()
    {
        string card = Card("delete-recursive.img");
        MemoryCardWriter.CreateDirectory(card, "\\", "SAVEDATA");
        MemoryCardWriter.CreateDirectory(card, "\\SAVEDATA", "SUB");
        MemoryCardWriter.Import(card, "\\SAVEDATA", Source("one.dat", "one"));
        MemoryCardWriter.Import(card, "\\SAVEDATA\\SUB", Source("two.dat", "two"));

        MemoryCardWriter.Delete(card, "\\", "SAVEDATA", recursive: true);

        using (MemoryCardImage image = MemoryCardImage.Open(card))
        {
            Assert.Empty(image.ListDirectory("\\"));
        }

        string replacement = Source("replacement.bin", new string('R', 5000));
        MemoryCardWriter.Import(card, "\\", replacement);
        using MemoryCardImage reopened = MemoryCardImage.Open(card);
        Assert.Equal(5000, reopened.ReadFile("\\replacement.bin").Length);
    }

    [Fact]
    public void Delete_RefusesAMissingEntry()
    {
        string card = Card("delete-missing.img");

        Assert.Throws<FileNotFoundException>(
            () => MemoryCardWriter.Delete(card, "\\", "missing.txt", recursive: false));
    }

    private string Card(string name)
    {
        string path = Path.Combine(_directory, name);
        MemoryCardImage.Create(path);
        return path;
    }

    private string Source(string name, string content)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllText(path, content, Encoding.ASCII);
        return path;
    }

    private string SmallCard(string name)
    {
        string path = Path.Combine(_directory, name);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        const int size = 64 * 1024;
        stream.SetLength(size);
        Span<byte> superblock = stackalloc byte[4096];
        superblock.Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock, 0x58544146);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[4..], 0x12345678);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[8..], ClusterSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(superblock[16..], 0);
        stream.Write(superblock);
        Span<byte> fat = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(fat, 0xFFF8);
        BinaryPrimitives.WriteUInt16LittleEndian(fat[2..], 0xFFFF);
        stream.Write(fat);
        return path;
    }

    private static void WriteDirectoryEntry(string card, string name, uint cluster)
    {
        using var disk = new RawDiskImage(card);
        Span<byte> sector = stackalloc byte[512];
        sector.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(sector[4..], 0xFFFF);
        disk.WriteSector(8, sector);

        sector.Clear();
        sector[0] = (byte)name.Length;
        sector[1] = 0x10;
        Encoding.ASCII.GetBytes(name).CopyTo(sector[2..]);
        BinaryPrimitives.WriteUInt32LittleEndian(sector[44..], cluster);
        sector[64] = 0xFF;
        disk.WriteSector(RootLba, sector);
    }

    private static void FillRoot(string card, int entries)
    {
        using var disk = new RawDiskImage(card);
        Span<byte> sector = stackalloc byte[512];
        for (int i = 0; i < entries; i += 8)
        {
            sector.Clear();
            for (int j = 0; j < 8 && i + j < entries; j++)
            {
                int offset = j * 64;
                string name = $"F{i + j:D2}.BIN";
                sector[offset] = (byte)name.Length;
                Encoding.ASCII.GetBytes(name).CopyTo(sector[(offset + 2)..]);
            }

            disk.WriteSector(RootLba + (uint)(i / 8), sector);
        }
    }
}
