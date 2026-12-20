using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// Parses the original Xbox hard-disk partitioning scheme. The retail X, Y, Z,
/// C and E partitions live at fixed sectors; optional F and G (and later
/// PARTINFO entries) come from a <c>****PARTINFO****</c> table at sector 0,
/// N - 8 or N - 1, or from the kernel's automatic layout when no table exists.
/// </summary>
public sealed class XboxHddPartitionTable
{
    /// <summary>First sector of the retail X: game-cache partition.</summary>
    public const uint XStartLba = 0x00000400;

    /// <summary>Sector count of each retail game-cache partition (X, Y and Z).</summary>
    public const uint GameCacheSectors = 0x00177000;

    /// <summary>First sector of the retail Y: game-cache partition.</summary>
    public const uint YStartLba = 0x00177400;

    /// <summary>First sector of the retail Z: game-cache partition.</summary>
    public const uint ZStartLba = 0x002EE400;

    /// <summary>First sector of the retail C: system partition.</summary>
    public const uint CStartLba = 0x00465400;

    /// <summary>Sector count of the retail C: system partition.</summary>
    public const uint CSectorCount = 0x000FA000;

    /// <summary>First sector of the retail E: data partition.</summary>
    public const uint EStartLba = 0x0055F400;

    /// <summary>Sector count of the retail E: data partition.</summary>
    public const uint ESectorCount = 0x009896B0;

    /// <summary>First sector after the retail partitions; the usual start of F:.</summary>
    public const uint RetailEndLba = 0x00EE8AB0;

    /// <summary>Sector that begins the LBA28 boundary partition (G:).</summary>
    public const uint Lba28Boundary = 0x0FFFFFFF;

    /// <summary>Largest automatic G: partition in sectors.</summary>
    public const uint MaxAutomaticGSectors = 0x74000000;

    /// <summary>Minimum length of an automatic F:/G: partition in sectors.</summary>
    public const uint MinimumAutomaticPartitionSectors = 0x00200000;

    private const int TableEntryOffset = 0x30;
    private const int TableEntrySize = 0x20;
    private const int TableEntryCount = 14;
    private const uint PartitionInUseFlag = 0x80000000u;

    private static readonly byte[] TableMagic = Encoding.ASCII.GetBytes("****PARTINFO****");

    private XboxHddPartitionTable(
        IReadOnlyList<XboxHddPartition> partitions,
        bool hasTable,
        uint tableSector)
    {
        Partitions = partitions;
        HasPartitionTable = hasTable;
        TableSector = tableSector;
    }

    /// <summary>Gets a value indicating whether a PARTINFO table defined the extra partitions.</summary>
    public bool HasPartitionTable { get; }

    /// <summary>Gets the sector holding the selected PARTINFO table, or 0 when none exists.</summary>
    public uint TableSector { get; }

    /// <summary>Gets the partitions in display order: C, E, F, G, X, Y, Z where present.</summary>
    public IReadOnlyList<XboxHddPartition> Partitions { get; }

    /// <summary>Finds a partition by drive letter.</summary>
    /// <param name="letter">Drive letter without the colon, such as <c>E</c>.</param>
    /// <returns>The partition, or null when it is absent.</returns>
    public XboxHddPartition? Find(string letter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(letter);
        return Partitions.FirstOrDefault(partition =>
            string.Equals(partition.Letter, letter, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Parses the hard-disk layout of an image.</summary>
    /// <param name="disk">Opened raw or qcow2 hard-disk image.</param>
    /// <returns>The parsed partition table.</returns>
    /// <exception cref="InvalidDataException">
    /// The image is too small, or a PARTINFO table is malformed, overlaps the
    /// retail partitions or runs past the end of the disk.
    /// </exception>
    public static XboxHddPartitionTable Parse(IDiskImage disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        if (disk.SectorCount < RetailEndLba)
        {
            throw new InvalidDataException(
                $"The image has {disk.SectorCount} sectors; an Xbox hard disk needs at least {RetailEndLba}.");
        }

        uint? tableSector = FindTableSector(disk);
        var partitions = new List<XboxHddPartition>();
        if (tableSector is { } sector)
        {
            var tableEntries = ParseTable(disk, sector);
            AddRetailPartitions(partitions);
            List<TableEntry> extras = ValidateTableEntries(disk, tableEntries);
            foreach (TableEntry entry in extras)
            {
                if (entry.PartitionNumber == 6)
                {
                    partitions.Add(new XboxHddPartition(
                        "F",
                        "Extra storage",
                        entry.PartitionNumber,
                        (uint)entry.StartSector,
                        (uint)entry.SectorCount,
                        isRetail: false,
                        fromPartitionTable: true));
                }
                else if (entry.PartitionNumber == 7)
                {
                    partitions.Add(new XboxHddPartition(
                        "G",
                        "Large-disk storage",
                        entry.PartitionNumber,
                        (uint)entry.StartSector,
                        (uint)entry.SectorCount,
                        isRetail: false,
                        fromPartitionTable: true));
                }
            }

            return new XboxHddPartitionTable(SortPartitions(partitions), hasTable: true, sector);
        }

        AddRetailPartitions(partitions);
        AddAutomaticExtraPartitions(disk, partitions);
        return new XboxHddPartitionTable(SortPartitions(partitions), hasTable: false, 0);
    }

    private static void AddRetailPartitions(List<XboxHddPartition> partitions)
    {
        partitions.Add(new XboxHddPartition("X", "Game cache", 3, XStartLba, GameCacheSectors, isRetail: true, fromPartitionTable: false));
        partitions.Add(new XboxHddPartition("Y", "Game cache", 4, YStartLba, GameCacheSectors, isRetail: true, fromPartitionTable: false));
        partitions.Add(new XboxHddPartition("Z", "Game cache", 5, ZStartLba, GameCacheSectors, isRetail: true, fromPartitionTable: false));
        partitions.Add(new XboxHddPartition("C", "System files", 2, CStartLba, CSectorCount, isRetail: true, fromPartitionTable: false));
        partitions.Add(new XboxHddPartition("E", "Game saves and data", 1, EStartLba, ESectorCount, isRetail: true, fromPartitionTable: false));
    }

    private static void AddAutomaticExtraPartitions(IDiskImage disk, List<XboxHddPartition> partitions)
    {
        ulong fLimit = Math.Min((ulong)disk.SectorCount, Lba28Boundary);
        ulong fCount = fLimit > RetailEndLba ? fLimit - RetailEndLba : 0;
        if (fCount > 0
            && (fCount > MinimumAutomaticPartitionSectors || HasFatxSignature(disk, RetailEndLba)))
        {
            partitions.Add(new XboxHddPartition(
                "F",
                "Extra storage",
                6,
                RetailEndLba,
                (uint)fCount,
                isRetail: false,
                fromPartitionTable: false));
        }

        if (disk.SectorCount > Lba28Boundary)
        {
            ulong gCount = Math.Min(
                (ulong)disk.SectorCount - Lba28Boundary,
                MaxAutomaticGSectors);
            if (gCount > 0
                && (gCount > MinimumAutomaticPartitionSectors || HasFatxSignature(disk, Lba28Boundary)))
            {
                partitions.Add(new XboxHddPartition(
                    "G",
                    "Large-disk storage",
                    7,
                    Lba28Boundary,
                    (uint)gCount,
                    isRetail: false,
                    fromPartitionTable: false));
            }
        }
    }

    private static uint? FindTableSector(IDiskImage disk)
    {
        Span<byte> sector = stackalloc byte[512];
        if (IsTableSector(disk, 0, sector))
        {
            return 0;
        }

        if (disk.SectorCount >= 8 && IsTableSector(disk, disk.SectorCount - 8, sector))
        {
            return disk.SectorCount - 8;
        }

        if (disk.SectorCount >= 1 && IsTableSector(disk, disk.SectorCount - 1, sector))
        {
            return disk.SectorCount - 1;
        }

        return null;
    }

    private static bool IsTableSector(IDiskImage disk, uint lba, Span<byte> sector)
    {
        disk.ReadSector(lba, sector);
        return sector[..16].SequenceEqual(TableMagic);
    }

    private static List<TableEntry> ParseTable(IDiskImage disk, uint tableSector)
    {
        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(tableSector, sector);
        if (!sector[..16].SequenceEqual(TableMagic))
        {
            throw new InvalidDataException("The Xbox partition table magic is missing.");
        }

        byte formatType = sector[16];
        if (formatType > 3)
        {
            throw new InvalidDataException($"Unsupported Xbox partition table format type {formatType}.");
        }

        var entries = new List<TableEntry>(TableEntryCount);
        for (int index = 0; index < TableEntryCount; index++)
        {
            int offset = TableEntryOffset + (index * TableEntrySize);
            ReadOnlySpan<byte> raw = sector.Slice(offset, TableEntrySize);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(raw[0x10..]);
            bool inUse = (flags & PartitionInUseFlag) != 0;
            uint startLow = BinaryPrimitives.ReadUInt32LittleEndian(raw[0x14..]);
            uint countLow = BinaryPrimitives.ReadUInt32LittleEndian(raw[0x18..]);
            ushort startHigh = BinaryPrimitives.ReadUInt16LittleEndian(raw[0x1C..]);
            ushort countHigh = BinaryPrimitives.ReadUInt16LittleEndian(raw[0x1E..]);
            ulong start = startLow | ((ulong)startHigh << 32);
            ulong count = countLow | ((ulong)countHigh << 32);
            entries.Add(new TableEntry(index + 1, inUse, start, count));
        }

        return entries;
    }

    private static List<TableEntry> ValidateTableEntries(
        IDiskImage disk,
        IReadOnlyList<TableEntry> entries)
    {
        var inUse = new List<TableEntry>();
        foreach (TableEntry entry in entries)
        {
            if (!entry.InUse)
            {
                continue;
            }

            if (entry.SectorCount == 0
                || entry.StartSector >= disk.SectorCount
                || entry.StartSector + entry.SectorCount > disk.SectorCount)
            {
                throw new InvalidDataException(
                    $"The Xbox partition table entry {entry.PartitionNumber} is outside the disk.");
            }

            if (entry.PartitionNumber >= 6)
            {
                if (entry.StartSector < RetailEndLba)
                {
                    throw new InvalidDataException(
                        $"The Xbox partition table entry {entry.PartitionNumber} overlaps the retail partitions.");
                }

                inUse.Add(entry);
            }
        }

        inUse.Sort(static (left, right) => left.StartSector.CompareTo(right.StartSector));
        for (int index = 1; index < inUse.Count; index++)
        {
            TableEntry previous = inUse[index - 1];
            TableEntry current = inUse[index];
            if (current.StartSector < previous.StartSector + previous.SectorCount)
            {
                throw new InvalidDataException(
                    $"The Xbox partition table entries {previous.PartitionNumber} and {current.PartitionNumber} overlap.");
            }
        }

        return inUse;
    }

    private static List<XboxHddPartition> SortPartitions(List<XboxHddPartition> partitions)
    {
        return [.. partitions.OrderBy(partition => LetterOrder(partition.Letter))];
    }

    private static int LetterOrder(string letter)
    {
        return letter switch
        {
            "C" => 0,
            "E" => 1,
            "F" => 2,
            "G" => 3,
            "X" => 4,
            "Y" => 5,
            "Z" => 6,
            _ => 99,
        };
    }

    private static bool HasFatxSignature(IDiskImage disk, uint lba)
    {
        if (lba >= disk.SectorCount)
        {
            return false;
        }

        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(lba, sector);
        return sector[0] == (byte)'F'
               && sector[1] == (byte)'A'
               && sector[2] == (byte)'T'
               && sector[3] == (byte)'X';
    }

    private readonly record struct TableEntry(int PartitionNumber, bool InUse, ulong StartSector, ulong SectorCount);
}
