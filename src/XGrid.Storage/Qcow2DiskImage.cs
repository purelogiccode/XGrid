using System;
using System.Buffers.Binary;
using System.IO;

namespace XGrid.Storage;

/// <summary>Read-only qcow2 (version 2 or 3) image reader.</summary>
public sealed class Qcow2DiskImage : IDiskImage
{
    private const ulong OffsetMask = 0x00FFFFFFFFFFFE00ul;
    private const ulong ZeroFlag = 0x01ul;

    private readonly FileStream _stream;
    private readonly int _clusterBits;
    private readonly uint _l2Entries;
    private readonly ulong[] _l1;

    /// <summary>Opens a qcow2 image for reading.</summary>
    public Qcow2DiskImage(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int clusterBits;
        uint l2Entries;
        ulong[] l1;
        uint sectorCount;
        try
        {
            Span<byte> header = stackalloc byte[104];
            stream.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0x514649FB)
            {
                throw new InvalidDataException("Not a qcow2 image.");
            }

            int version = (int)BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            if (version is not (2 or 3))
            {
                throw new InvalidDataException($"Unsupported qcow2 version {version}.");
            }

            uint cryptMethod = BinaryPrimitives.ReadUInt32BigEndian(header[32..]);
            if (cryptMethod != 0)
            {
                throw new InvalidDataException("Encrypted qcow2 images are not supported.");
            }

            if (version >= 3)
            {
                ulong incompatibleFeatures = BinaryPrimitives.ReadUInt64BigEndian(header[72..]);
                const ulong DataFile = 1UL << 2;
                const ulong Compression = 1UL << 3;
                const ulong ExtendedL2 = 1UL << 4;
                if ((incompatibleFeatures & (DataFile | Compression | ExtendedL2)) != 0)
                {
                    throw new InvalidDataException(
                        "Compressed, external-data and extended-L2 qcow2 images are not supported.");
                }
            }

            clusterBits = (int)BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
            if (clusterBits is < 9 or > 21)
            {
                throw new InvalidDataException($"Unsupported qcow2 cluster bits {clusterBits}.");
            }

            ulong virtualSize = BinaryPrimitives.ReadUInt64BigEndian(header[24..]);
            uint l1Size = BinaryPrimitives.ReadUInt32BigEndian(header[36..]);
            ulong l1Offset = BinaryPrimitives.ReadUInt64BigEndian(header[40..]);
            if (virtualSize == 0 || (virtualSize & 511) != 0
                || virtualSize / 512 > uint.MaxValue)
            {
                throw new InvalidDataException("The qcow2 virtual size is not a valid disk size.");
            }

            ulong clusterSize = 1UL << clusterBits;
            ulong l2EntryCount = clusterSize / 8;
            ulong clusters = (virtualSize + clusterSize - 1) / clusterSize;
            ulong requiredL1 = (clusters + l2EntryCount - 1) / l2EntryCount;
            if (l1Size < requiredL1)
            {
                throw new InvalidDataException(
                    $"The qcow2 L1 table has {l1Size} entries, expected at least {requiredL1}.");
            }

            if (l1Offset > (ulong)stream.Length
                || (ulong)l1Size * 8 > (ulong)stream.Length - l1Offset)
            {
                throw new InvalidDataException("The qcow2 L1 table is outside the file.");
            }

            sectorCount = (uint)(virtualSize / 512);
            l2Entries = (uint)l2EntryCount;
            l1 = new ulong[l1Size];

            stream.Position = (long)l1Offset;
            Span<byte> entry = stackalloc byte[8];
            for (uint i = 0; i < l1Size; i++)
            {
                stream.ReadExactly(entry);
                l1[i] = BinaryPrimitives.ReadUInt64BigEndian(entry);
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        _stream = stream;
        _clusterBits = clusterBits;
        _l2Entries = l2Entries;
        _l1 = l1;
        SectorCount = sectorCount;
    }

    /// <summary>Gets the number of 512-byte sectors from the qcow2 virtual size in the header.</summary>
    public uint SectorCount { get; }

    /// <summary>Walks the qcow2 L1/L2 tables for the cluster holding the LBA and reads one 512-byte sector; unallocated or zero-flagged clusters are reported as zeroes.</summary>
    /// <param name="lba">Logical block address, less than <see cref="SectorCount"/>.</param>
    /// <param name="destination">Destination holding at least one sector.</param>
    public void ReadSector(uint lba, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lba, SectorCount);
        if (destination.Length < 512)
        {
            throw new ArgumentException("Destination must hold one sector.", nameof(destination));
        }

        ulong offset = (ulong)lba * 512;
        ulong clusterIndex = offset >> _clusterBits;
        uint l1Index = (uint)(clusterIndex / _l2Entries);
        uint l2Index = (uint)(clusterIndex % _l2Entries);
        if (l1Index >= _l1.Length)
        {
            throw new InvalidDataException("The qcow2 L1 index is outside the table.");
        }

        ulong l2Offset = _l1[l1Index] & OffsetMask;
        if (l2Offset == 0)
        {
            destination[..512].Clear();
            return;
        }

        ulong tableEntryOffset = l2Offset + (ulong)l2Index * 8;
        ulong fileLength = (ulong)_stream.Length;
        if (l2Offset > fileLength
            || tableEntryOffset > fileLength
            || fileLength - tableEntryOffset < 8)
        {
            throw new InvalidDataException("The qcow2 L2 table is outside the file.");
        }

        Span<byte> entry = stackalloc byte[8];
        _stream.Position = (long)tableEntryOffset;
        _stream.ReadExactly(entry);
        ulong l2Entry = BinaryPrimitives.ReadUInt64BigEndian(entry);
        if ((l2Entry & (1UL << 62)) != 0)
        {
            throw new InvalidDataException("Compressed qcow2 clusters are not supported.");
        }
        if ((l2Entry & ZeroFlag) != 0)
        {
            destination[..512].Clear();
            return;
        }

        ulong clusterOffset = l2Entry & OffsetMask;
        if (clusterOffset == 0)
        {
            destination[..512].Clear();
            return;
        }

        ulong sectorOffset = clusterOffset + (offset & ((1ul << _clusterBits) - 1));
        if (clusterOffset > fileLength
            || sectorOffset > fileLength
            || fileLength - sectorOffset < 512)
        {
            throw new InvalidDataException("A qcow2 data cluster is outside the file.");
        }

        _stream.Position = (long)(clusterOffset + (offset & ((1ul << _clusterBits) - 1)));
        _stream.ReadExactly(destination[..512]);
    }

    /// <summary>Always throws <see cref="NotSupportedException"/>; the qcow2 reader is read-only.</summary>
    public void WriteSector(uint lba, ReadOnlySpan<byte> source)
    {
        throw new NotSupportedException("The qcow2 reader is read-only.");
    }

    /// <summary>Closes the backing file stream.</summary>
    public void Dispose()
    {
        _stream.Dispose();
    }
}
