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
