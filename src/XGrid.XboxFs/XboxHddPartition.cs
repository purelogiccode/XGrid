using System;

namespace XGrid.XboxFs;

/// <summary>One partition in the original Xbox hard-disk layout.</summary>
public sealed class XboxHddPartition
{
    /// <summary>Creates a partition descriptor.</summary>
    /// <param name="letter">Drive letter, without the colon.</param>
    /// <param name="description">Short description of the partition's role.</param>
    /// <param name="partitionNumber">Kernel partition number, 1 to 14.</param>
    /// <param name="startLba">First 512-byte sector.</param>
    /// <param name="sectorCount">Partition size in 512-byte sectors.</param>
    /// <param name="isRetail">True for X, Y, Z, C and E at their fixed retail places.</param>
    /// <param name="fromPartitionTable">True when the entry came from a PARTINFO table.</param>
    public XboxHddPartition(
        string letter,
        string description,
        int partitionNumber,
        uint startLba,
        uint sectorCount,
        bool isRetail,
        bool fromPartitionTable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(letter);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        Letter = letter;
        Description = description;
        PartitionNumber = partitionNumber;
        StartLba = startLba;
        SectorCount = sectorCount;
        IsRetail = isRetail;
        FromPartitionTable = fromPartitionTable;
    }

    /// <summary>Gets the drive letter without the colon, such as <c>C</c>.</summary>
    public string Letter { get; }

    /// <summary>Gets the short description shown in the manager.</summary>
    public string Description { get; }

    /// <summary>Gets the Xbox kernel partition number, 1 to 14.</summary>
    public int PartitionNumber { get; }

    /// <summary>Gets the first 512-byte sector.</summary>
    public uint StartLba { get; }

    /// <summary>Gets the partition size in 512-byte sectors.</summary>
    public uint SectorCount { get; }

    /// <summary>Gets the end sector, one past the last sector.</summary>
    public ulong EndLba => (ulong)StartLba + SectorCount;

    /// <summary>Gets a value indicating whether this is a fixed retail partition.</summary>
    public bool IsRetail { get; }

    /// <summary>Gets a value indicating whether the partition was read from a PARTINFO table.</summary>
    public bool FromPartitionTable { get; }

    /// <summary>Gets a value indicating whether this is one of the X/Y/Z game-cache partitions.</summary>
    public bool IsGameCache => Letter is "X" or "Y" or "Z";

    /// <summary>Gets the label with its colon, such as <c>C:</c>.</summary>
    public string DriveLabel => Letter + ":";

    /// <summary>Gets the size in bytes.</summary>
    public ulong SizeBytes => (ulong)SectorCount * 512;
}
