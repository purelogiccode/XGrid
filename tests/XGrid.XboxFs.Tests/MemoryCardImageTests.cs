using System;
using System.Buffers.Binary;
using System.IO;
using XGrid.Storage;
using Xunit;

namespace XGrid.XboxFs.Tests;

/// <summary>
/// Pins the memory-unit image layout: a blank card created by the shell must be
/// readable by the FATX reader, and a populated card must list and export its
/// saves through the shared-read path used while the core has it attached.
/// </summary>
public sealed class MemoryCardImageTests : IDisposable
{
    private const uint DataStartSector = 24;
    private const uint ClusterSectors = 4;

    private readonly string _directory;

    public MemoryCardImageTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-memory-card-" + Guid.NewGuid().ToString("N"));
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
    public void Create_WritesAnEmptyEightMegabyteCard()
    {
        string path = Path.Combine(_directory, "blank.img");

        MemoryCardImage.Create(path);

        Assert.Equal(MemoryCardImage.MemoryUnitBytes, new FileInfo(path).Length);
        using MemoryCardImage card = MemoryCardImage.Open(path);
        Assert.Empty(card.ListDirectory("\\"));
    }

    [Fact]
    public void Open_ListsAndReadsASaveFromAPopulatedCard()
    {
        string path = Path.Combine(_directory, "saves.img");
        MemoryCardImage.Create(path);
        PopulateCard(path);

        using MemoryCardImage card = MemoryCardImage.Open(path);

        FatxFileSystem.Entry entry = Assert.Single(card.ListDirectory("\\"));
        Assert.Equal("SAVE.DAT", entry.Name);
        Assert.False(entry.IsDirectory);
        Assert.Equal(10u, entry.Size);
        Assert.Equal("SAVE DATA!", System.Text.Encoding.ASCII.GetString(card.ReadFile("\\SAVE.DAT")));
    }

    [Fact]
    public void Open_AllowsSharedReadingWhileAnotherHandleIsOpen()
    {
        string path = Path.Combine(_directory, "shared.img");
        MemoryCardImage.Create(path);

        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        using MemoryCardImage card = MemoryCardImage.Open(path);

        Assert.Empty(card.ListDirectory("\\"));
    }

    [Fact]
    public void Open_RejectsAFileWithoutTheFatxSuperblock()
    {
        string path = Path.Combine(_directory, "broken.img");
        File.WriteAllBytes(path, new byte[MemoryCardImage.MemoryUnitBytes]);

        Assert.Throws<InvalidDataException>(() => MemoryCardImage.Open(path));
    }

    [Fact]
    public void Create_RefusesToReplaceAnExistingCardByDefault()
    {
        string path = Path.Combine(_directory, "existing.img");
        MemoryCardImage.Create(path);

        Assert.Throws<IOException>(() => MemoryCardImage.Create(path));
    }

    [Fact]
    public void Create_ReplacesAnExistingCardWhenAsked()
    {
        string path = Path.Combine(_directory, "replace.img");
        MemoryCardImage.Create(path);
        File.WriteAllText(path, "not a card");

        MemoryCardImage.Create(path, overwrite: true);

        using MemoryCardImage card = MemoryCardImage.Open(path);
        Assert.Empty(card.ListDirectory("\\"));
    }

    private static void PopulateCard(string path)
    {
        using var disk = new RawDiskImage(path);
        Span<byte> sector = stackalloc byte[512];
        sector.Clear();

        // FAT entry 2 marks the file's only cluster as the end of its chain.
        BinaryPrimitives.WriteUInt16LittleEndian(sector[4..], 0xFFFF);
        disk.WriteSector(8, sector);

        // Root directory: one file entry followed by the end marker.
        sector.Clear();
        sector[0] = 8;
        sector[1] = 0;
        "SAVE.DAT"u8.CopyTo(sector[2..]);
        BinaryPrimitives.WriteUInt32LittleEndian(sector[44..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(sector[48..], 10);
        sector[64] = 0xFF;
        disk.WriteSector(DataStartSector, sector);

        sector.Clear();
        "SAVE DATA!"u8.CopyTo(sector);
        disk.WriteSector(DataStartSector + ClusterSectors, sector);
    }
}
