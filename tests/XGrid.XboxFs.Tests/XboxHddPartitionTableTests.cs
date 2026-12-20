using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XGrid.Storage;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxHddPartitionTableTests
{
    [Fact]
    public void Parse_WithoutTable_UsesRetailLayoutAndAutomaticF()
    {
        const uint sectors = 0x02000000;
        var disk = new FakeHddDisk(sectors);

        XboxHddPartitionTable table = XboxHddPartitionTable.Parse(disk);

        Assert.False(table.HasPartitionTable);
        Assert.Equal("C,E,F,X,Y,Z", string.Join(',', table.Partitions.Select(p => p.Letter)));
        XboxHddPartition f = table.Find("F")!;
        Assert.Equal(XboxHddPartitionTable.RetailEndLba, f.StartLba);
        Assert.Equal(sectors - XboxHddPartitionTable.RetailEndLba, f.SectorCount);
        Assert.False(f.FromPartitionTable);
        Assert.Equal(6, f.PartitionNumber);
        Assert.False(f.IsRetail);
        XboxHddPartition c = table.Find("C")!;
        Assert.True(c.IsRetail);
        Assert.Equal(2, c.PartitionNumber);
        Assert.Equal(XboxHddPartitionTable.CStartLba, c.StartLba);
        Assert.Equal(XboxHddPartitionTable.CSectorCount, c.SectorCount);
        Assert.Equal(XboxHddPartitionTable.EStartLba, table.Find("E")!.StartLba);
        Assert.Equal(XboxHddPartitionTable.ESectorCount, table.Find("E")!.SectorCount);
        Assert.Equal(XboxHddPartitionTable.XStartLba, table.Find("X")!.StartLba);
        Assert.Equal(XboxHddPartitionTable.YStartLba, table.Find("Y")!.StartLba);
        Assert.Equal(XboxHddPartitionTable.ZStartLba, table.Find("Z")!.StartLba);
        Assert.Null(table.Find("G"));
    }

    [Fact]
    public void Parse_WithoutTable_NeedsFatxSignatureForASmallF()
    {
        const uint sectors = 0x01000000;
        var disk = new FakeHddDisk(sectors);
        Assert.Null(XboxHddPartitionTable.Parse(disk).Find("F"));

        disk.WriteMagic(XboxHddPartitionTable.RetailEndLba, "FATX");
        XboxHddPartition? f = XboxHddPartitionTable.Parse(disk).Find("F");
        Assert.NotNull(f);
        Assert.Equal(sectors - XboxHddPartitionTable.RetailEndLba, f.SectorCount);
    }

    [Fact]
    public void Parse_WithTableAtNMinus8_ReadsFAndG()
    {
        const uint sectors = 0x20000000;
        var disk = new FakeHddDisk(sectors);
        uint tableSector = sectors - 8;
        uint fStart = XboxHddPartitionTable.RetailEndLba;
        const uint fCount = 0x400000;
        const uint gStart = XboxHddPartitionTable.Lba28Boundary;
        const uint gCount = 0x05000000;
        WriteTable(
            disk,
            tableSector,
            0,
            (6, fStart, fCount),
            (7, gStart, gCount));

        XboxHddPartitionTable table = XboxHddPartitionTable.Parse(disk);

        Assert.True(table.HasPartitionTable);
        Assert.Equal(tableSector, table.TableSector);
        XboxHddPartition f = table.Find("F")!;
        Assert.Equal(fStart, f.StartLba);
        Assert.Equal(fCount, f.SectorCount);
        Assert.True(f.FromPartitionTable);
        XboxHddPartition g = table.Find("G")!;
        Assert.Equal(gStart, g.StartLba);
        Assert.Equal(gCount, g.SectorCount);
        Assert.Equal("C,E,F,G,X,Y,Z", string.Join(',', table.Partitions.Select(p => p.Letter)));
    }

    [Fact]
    public void Parse_WithTableAtLastSector_IsAccepted()
    {
        const uint sectors = 0x02000000;
        var disk = new FakeHddDisk(sectors);
        WriteTable(disk, sectors - 1, 3, (6, XboxHddPartitionTable.RetailEndLba, 0x300000));

        XboxHddPartitionTable table = XboxHddPartitionTable.Parse(disk);

        Assert.True(table.HasPartitionTable);
        Assert.Equal(sectors - 1, table.TableSector);
        Assert.NotNull(table.Find("F"));
    }

    [Fact]
    public void Parse_RejectsImagesSmallerThanTheRetailLayout()
    {
        var disk = new FakeHddDisk(XboxHddPartitionTable.RetailEndLba - 1);
        Assert.Throws<InvalidDataException>(() => XboxHddPartitionTable.Parse(disk));
    }

    [Fact]
    public void Parse_RejectsAnUnsupportedTableFormat()
    {
        var disk = new FakeHddDisk(0x02000000);
        WriteTable(disk, 0, 4, (6, XboxHddPartitionTable.RetailEndLba, 0x300000));
        Assert.Throws<InvalidDataException>(() => XboxHddPartitionTable.Parse(disk));
    }

    [Fact]
    public void Parse_RejectsAnEntryOutsideTheDisk()
    {
        var disk = new FakeHddDisk(0x02000000);
        WriteTable(disk, 0, 0, (6, 0x01000000, 0x02000000));
        Assert.Throws<InvalidDataException>(() => XboxHddPartitionTable.Parse(disk));
    }

    [Fact]
    public void Parse_RejectsAnEntryOverlappingRetailPartitions()
    {
        var disk = new FakeHddDisk(0x02000000);
        WriteTable(disk, 0, 0, (6, XboxHddPartitionTable.RetailEndLba - 1, 0x300000));
        Assert.Throws<InvalidDataException>(() => XboxHddPartitionTable.Parse(disk));
    }

    [Fact]
    public void Parse_RejectsOverlappingExtraPartitions()
    {
        var disk = new FakeHddDisk(0x12000000);
        uint start = XboxHddPartitionTable.RetailEndLba;
        WriteTable(disk, 0, 0, (6, start, 0x400000), (7, start + 0x300000, 0x100000));
        Assert.Throws<InvalidDataException>(() => XboxHddPartitionTable.Parse(disk));
    }

    private static void WriteTable(
        FakeHddDisk disk,
        uint sector,
        byte format,
        params (int Number, uint Start, uint Count)[] entries)
    {
        byte[] data = new byte[512];
        "****PARTINFO****"u8.CopyTo(data);
        data[16] = format;
        foreach ((int number, uint start, uint count) in entries)
        {
            int offset = 0x30 + ((number - 1) * 0x20);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 0x10), 0x80000000u);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 0x14), start);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 0x18), count);
        }

        disk.WriteSector(sector, data);
    }

    private sealed class FakeHddDisk(uint sectors) : IDiskImage
    {
        private readonly Dictionary<uint, byte[]> _sectors = [];

        public uint SectorCount { get; } = sectors;

        public void WriteMagic(uint lba, string magic)
        {
            byte[] data = new byte[512];
            System.Text.Encoding.ASCII.GetBytes(magic).CopyTo(data, 0);
            WriteSector(lba, data);
        }

        public void ReadSector(uint lba, Span<byte> destination)
        {
            if (_sectors.TryGetValue(lba, out byte[]? data))
            {
                data.CopyTo(destination[..512]);
                return;
            }

            destination[..512].Clear();
        }

        public void WriteSector(uint lba, ReadOnlySpan<byte> source)
        {
            _sectors[lba] = source[..512].ToArray();
        }

        public void Dispose()
        {
        }
    }
}
