using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace XGrid.Storage;

/// <summary>
/// Read/write qcow2 (version 2 or 3) image reader and writer for standard,
/// uncompressed clusters without a backing file or internal snapshots.
/// </summary>
/// <remarks>
/// Reads accept the same subset the emulator needs and report unallocated or
/// zero-flagged clusters as zeros. A writable open allocates missing L2 tables,
/// data clusters and refcount blocks on demand, and updates the refcount table
/// so the resulting file is a valid qcow2 image. Writes to an existing cluster
/// are in place when its refcount is one and copy-on-write otherwise.
/// </remarks>
public sealed class Qcow2DiskImage : IDiskImage
{
    private const ulong OffsetMask = 0x00FFFFFFFFFFFE00ul;
    private const ulong ZeroFlag = 0x01ul;
    private const ulong CompressedFlag = 1UL << 62;
    private const ulong CopiedFlag = 1UL << 63;
    private const ulong DirtyFeature = 1UL << 0;
    private const ulong CorruptFeature = 1UL << 1;
    private const ulong DataFileFeature = 1UL << 2;
    private const ulong CompressionFeature = 1UL << 3;
    private const ulong ExtendedL2Feature = 1UL << 4;

    private readonly FileStream _stream;
    private readonly bool _writable;
    private readonly bool _hasBackingFile;
    private readonly int _clusterBits;
    private readonly int _clusterSize;
    private readonly uint _l2Entries;
    private readonly ulong[] _l1;
    private readonly ulong _l1Offset;
    private readonly ulong _refcountTableOffset;
    private readonly ulong _refcountTableEntries;
    private readonly int _refcountEntryBytes;
    private readonly ulong _refcountEntriesPerBlock;
    private readonly Dictionary<uint, byte[]> _l2Tables = [];
    private readonly Dictionary<ulong, byte[]> _refcountBlocks = [];
    private readonly Dictionary<ulong, ulong> _refcountTableCache = [];
    private bool _disposed;

    /// <summary>Opens a qcow2 image for reading.</summary>
    public Qcow2DiskImage(string path)
        : this(path, writable: false, FileShare.Read)
    {
    }

    /// <summary>Opens a qcow2 image for reading or writing.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="writable">True to open for read/write.</param>
    public Qcow2DiskImage(string path, bool writable)
        : this(path, writable, writable ? FileShare.None : FileShare.Read)
    {
    }

    /// <summary>Opens a qcow2 image with an explicit sharing mode.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="writable">True to open for read/write.</param>
    /// <param name="share">What other handles may do with the file.</param>
    public Qcow2DiskImage(string path, bool writable, FileShare share)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        FileStream stream = new(
            path,
            FileMode.Open,
            writable ? FileAccess.ReadWrite : FileAccess.Read,
            share);
        int clusterBits;
        uint l2Entries;
        ulong[] l1;
        uint sectorCount;
        ulong l1Offset;
        ulong refcountTableOffset = 0;
        uint refcountTableClusters = 0;
        int refcountEntryBytes = 2;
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

            ulong incompatibleFeatures = version >= 3
                ? BinaryPrimitives.ReadUInt64BigEndian(header[72..])
                : 0;
            if ((incompatibleFeatures & (DataFileFeature | CompressionFeature | ExtendedL2Feature)) != 0)
            {
                throw new InvalidDataException(
                    "Compressed, external-data and extended-L2 qcow2 images are not supported.");
            }

            ulong backingOffset = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
            uint backingSize = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
            if (writable && (backingOffset != 0 || backingSize != 0))
            {
                throw new InvalidDataException(
                    "Editing a qcow2 image with a backing file is not supported.");
            }

            if (writable)
            {
                if ((incompatibleFeatures & (DirtyFeature | CorruptFeature)) != 0)
                {
                    throw new InvalidDataException(
                        "The qcow2 image is marked dirty or corrupt; editing it is refused.");
                }

                uint snapshots = BinaryPrimitives.ReadUInt32BigEndian(header[60..]);
                if (snapshots != 0)
                {
                    throw new InvalidDataException(
                        "Editing a qcow2 image with internal snapshots is not supported.");
                }
            }

            clusterBits = (int)BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
            if (clusterBits is < 9 or > 21)
            {
                throw new InvalidDataException($"Unsupported qcow2 cluster bits {clusterBits}.");
            }

            ulong virtualSize = BinaryPrimitives.ReadUInt64BigEndian(header[24..]);
            uint l1Size = BinaryPrimitives.ReadUInt32BigEndian(header[36..]);
            l1Offset = BinaryPrimitives.ReadUInt64BigEndian(header[40..]);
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

            if (writable)
            {
                refcountTableOffset = BinaryPrimitives.ReadUInt64BigEndian(header[48..]);
                refcountTableClusters = BinaryPrimitives.ReadUInt32BigEndian(header[56..]);
                if (refcountTableClusters == 0
                    || (refcountTableOffset & (clusterSize - 1)) != 0
                    || refcountTableOffset > (ulong)stream.Length
                    || refcountTableClusters * clusterSize
                    > (ulong)stream.Length - refcountTableOffset)
                {
                    throw new InvalidDataException("The qcow2 refcount table is outside the file.");
                }

                uint refcountOrder = 4;
                if (version >= 3)
                {
                    uint headerLength = BinaryPrimitives.ReadUInt32BigEndian(header[100..]);
                    uint storedOrder = BinaryPrimitives.ReadUInt32BigEndian(header[96..]);
                    if (headerLength < 104 || storedOrder is < 4 or > 6)
                    {
                        throw new InvalidDataException(
                            "The qcow2 header length or refcount order is not supported for editing.");
                    }

                    refcountOrder = storedOrder;
                }

                refcountEntryBytes = refcountOrder == 4 ? 2 : refcountOrder == 5 ? 4 : 8;
            }

            _hasBackingFile = backingOffset != 0 || backingSize != 0;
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
        _writable = writable;
        _clusterBits = clusterBits;
        _clusterSize = 1 << clusterBits;
        _l2Entries = l2Entries;
        _l1 = l1;
        _l1Offset = l1Offset;
        _refcountTableOffset = refcountTableOffset;
        _refcountEntryBytes = refcountEntryBytes;
        _refcountTableEntries = refcountTableClusters * (ulong)_clusterSize / 8;
        _refcountEntriesPerBlock = (ulong)_clusterSize / (ulong)_refcountEntryBytes;
        SectorCount = sectorCount;
    }

    /// <summary>Gets the number of 512-byte sectors from the qcow2 virtual size in the header.</summary>
    public uint SectorCount { get; }

    /// <summary>Gets a value indicating whether this image can allocate or modify sectors.</summary>
    public bool IsWritable => _writable;

    /// <summary>Walks the qcow2 L1/L2 tables for the cluster holding the LBA and reads one 512-byte sector; unallocated or zero-flagged clusters are reported as zeroes.</summary>
    /// <param name="lba">Logical block address, less than <see cref="SectorCount"/>.</param>
    /// <param name="destination">Destination holding at least one sector.</param>
    public void ReadSector(uint lba, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lba, SectorCount);
        if (destination.Length < 512)
        {
            throw new ArgumentException("Destination must hold at least one sector.", nameof(destination));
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
            if (_hasBackingFile)
            {
                throw new InvalidDataException(
                    "An unallocated cluster of a qcow2 image with a backing file cannot be read.");
            }

            destination[..512].Clear();
            return;
        }

        byte[] table = GetL2Table(l1Index, l2Offset);
        ulong l2Entry = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan((int)l2Index * 8, 8));
        if ((l2Entry & CompressedFlag) != 0)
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
            if (_hasBackingFile)
            {
                throw new InvalidDataException(
                    "An unallocated cluster of a qcow2 image with a backing file cannot be read.");
            }

            destination[..512].Clear();
            return;
        }

        if ((clusterOffset & (ulong)(_clusterSize - 1)) != 0)
        {
            throw new InvalidDataException("A qcow2 data cluster offset is not cluster-aligned.");
        }

        ulong sectorOffset = clusterOffset + (offset & ((1ul << _clusterBits) - 1));
        ulong fileLength = (ulong)_stream.Length;
        if (clusterOffset > fileLength
            || sectorOffset > fileLength
            || fileLength - sectorOffset < 512)
        {
            throw new InvalidDataException("A qcow2 data cluster is outside the file.");
        }

        _stream.Position = (long)sectorOffset;
        _stream.ReadExactly(destination[..512]);
    }

    /// <summary>Writes one 512-byte sector, allocating a cluster/L2 table and refcount entries when needed.</summary>
    /// <param name="lba">Logical block address, less than <see cref="SectorCount"/>.</param>
    /// <param name="source">Source holding at least one sector.</param>
    /// <exception cref="NotSupportedException">The image was opened read-only.</exception>
    public void WriteSector(uint lba, ReadOnlySpan<byte> source)
    {
        if (!_writable)
        {
            throw new NotSupportedException("The qcow2 image is read-only.");
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lba, SectorCount);
        if (source.Length < 512)
        {
            throw new ArgumentException("Source must hold at least one sector.", nameof(source));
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
        byte[] table;
        if (l2Offset == 0)
        {
            long tableCluster = AllocateCluster();
            l2Offset = (ulong)tableCluster;
            _l1[l1Index] = l2Offset | CopiedFlag;
            WriteL1Entry(l1Index, _l1[l1Index]);
            table = new byte[_clusterSize];
            _l2Tables[l1Index] = table;
        }
        else
        {
            table = GetL2Table(l1Index, l2Offset);
            ulong tableRefcount = GetRefcount(l2Offset >> _clusterBits);
            if (tableRefcount > 1)
            {
                long newTableOffset = AllocateCluster();
                byte[] copy = (byte[])table.Clone();
                WriteCluster(newTableOffset, copy);
                DecrementRefcount(l2Offset >> _clusterBits);
                l2Offset = (ulong)newTableOffset;
                _l1[l1Index] = l2Offset | CopiedFlag;
                WriteL1Entry(l1Index, _l1[l1Index]);
                table = copy;
                _l2Tables[l1Index] = table;
            }
        }

        int tableOffset = (int)l2Index * 8;
        ulong l2Entry = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(tableOffset, 8));
        if ((l2Entry & CompressedFlag) != 0)
        {
            throw new InvalidDataException("Compressed qcow2 clusters are not supported.");
        }

        uint within = (uint)(offset & (ulong)(_clusterSize - 1));
        ulong dataOffset = l2Entry & OffsetMask;
        if (dataOffset != 0 && (dataOffset & (ulong)(_clusterSize - 1)) != 0)
        {
            throw new InvalidDataException("A qcow2 data cluster offset is not cluster-aligned.");
        }

        if ((l2Entry & ZeroFlag) != 0 || dataOffset == 0)
        {
            if (dataOffset != 0)
            {
                DecrementRefcount(dataOffset >> _clusterBits);
            }

            long newOffset = AllocateCluster();
            WriteAt(newOffset + within, source[..512]);
            ulong entry = (ulong)newOffset | CopiedFlag;
            BinaryPrimitives.WriteUInt64BigEndian(table.AsSpan(tableOffset, 8), entry);
            WriteAt((long)l2Offset + tableOffset, table.AsSpan(tableOffset, 8));
            return;
        }

        ulong dataRefcount = GetRefcount(dataOffset >> _clusterBits);
        if (dataRefcount > 1)
        {
            long newOffset = AllocateCluster();
            byte[] copy = new byte[_clusterSize];
            ulong fileLength = (ulong)_stream.Length;
            if (dataOffset > fileLength || fileLength - dataOffset < (ulong)_clusterSize)
            {
                throw new InvalidDataException("A qcow2 data cluster is outside the file.");
            }

            _stream.Position = (long)dataOffset;
            _stream.ReadExactly(copy);
            source[..512].CopyTo(copy.AsSpan((int)within, 512));
            WriteCluster(newOffset, copy);
            DecrementRefcount(dataOffset >> _clusterBits);
            ulong entry = (ulong)newOffset | CopiedFlag;
            BinaryPrimitives.WriteUInt64BigEndian(table.AsSpan(tableOffset, 8), entry);
            WriteAt((long)l2Offset + tableOffset, table.AsSpan(tableOffset, 8));
            return;
        }

        ulong sourceOffset = dataOffset + within;
        if (dataOffset > (ulong)_stream.Length
            || sourceOffset > (ulong)_stream.Length
            || (ulong)_stream.Length - sourceOffset < 512)
        {
            throw new InvalidDataException("A qcow2 data cluster is outside the file.");
        }

        WriteAt((long)sourceOffset, source[..512]);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_writable)
            {
                _stream.Flush(flushToDisk: true);
            }
        }
        finally
        {
            _stream.Dispose();
        }
    }

    private byte[] GetL2Table(uint l1Index, ulong l2Offset)
    {
        if (_l2Tables.TryGetValue(l1Index, out byte[]? cached))
        {
            return cached;
        }

        ulong fileLength = (ulong)_stream.Length;
        if (l2Offset > fileLength
            || (l2Offset & (ulong)(_clusterSize - 1)) != 0
            || fileLength - l2Offset < (ulong)_clusterSize)
        {
            throw new InvalidDataException("The qcow2 L2 table is outside the file or misaligned.");
        }

        byte[] table = new byte[_clusterSize];
        _stream.Position = (long)l2Offset;
        _stream.ReadExactly(table);
        _l2Tables[l1Index] = table;
        return table;
    }

    private long AllocateCluster()
    {
        long aligned = AlignUp(_stream.Length, _clusterSize);
        if (aligned > _stream.Length)
        {
            _stream.SetLength(aligned);
        }

        while (true)
        {
            long offset = _stream.Length;
            ulong clusterIndex = (ulong)offset >> _clusterBits;
            ulong blockIndex = clusterIndex / _refcountEntriesPerBlock;
            if (blockIndex >= _refcountTableEntries)
            {
                throw new InvalidDataException("The qcow2 refcount table is full.");
            }

            ulong blockOffset = ReadRefcountTableEntry(blockIndex);
            if (blockOffset == 0)
            {
                // Use this cluster for the missing refcount block itself. It
                // maps to its own block index and records its own refcount.
                _stream.SetLength(offset + _clusterSize);
                WriteRefcountTableEntry(blockIndex, (ulong)offset);
                byte[] block = new byte[_clusterSize];
                _refcountBlocks[blockIndex] = block;
                WriteRefcountEntry(blockIndex, block, clusterIndex, 1);
                continue;
            }

            _stream.SetLength(offset + _clusterSize);
            SetRefcount(clusterIndex, 1);
            return offset;
        }
    }

    private ulong ReadRefcountTableEntry(ulong blockIndex)
    {
        if (_refcountTableCache.TryGetValue(blockIndex, out ulong cached))
        {
            return cached;
        }

        if (blockIndex >= _refcountTableEntries)
        {
            throw new InvalidDataException("The qcow2 refcount table index is outside the table.");
        }

        long position = (long)_refcountTableOffset + (long)(blockIndex * 8);
        if (position < 0 || position + 8 > _stream.Length)
        {
            throw new InvalidDataException("The qcow2 refcount table is outside the file.");
        }

        Span<byte> raw = stackalloc byte[8];
        _stream.Position = position;
        _stream.ReadExactly(raw);
        ulong value = BinaryPrimitives.ReadUInt64BigEndian(raw) & OffsetMask;
        if (value != 0 && (value & (ulong)(_clusterSize - 1)) != 0)
        {
            throw new InvalidDataException("A qcow2 refcount block offset is not cluster-aligned.");
        }

        _refcountTableCache[blockIndex] = value;
        return value;
    }

    private void WriteRefcountTableEntry(ulong blockIndex, ulong offset)
    {
        if (blockIndex >= _refcountTableEntries)
        {
            throw new InvalidDataException("The qcow2 refcount table is full.");
        }

        long position = (long)_refcountTableOffset + (long)(blockIndex * 8);
        if (position < 0 || position + 8 > _stream.Length)
        {
            throw new InvalidDataException("The qcow2 refcount table is outside the file.");
        }

        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(raw, offset);
        _stream.Position = position;
        _stream.Write(raw);
        _refcountTableCache[blockIndex] = offset;
    }

    private ulong GetRefcount(ulong clusterIndex)
    {
        ulong blockIndex = clusterIndex / _refcountEntriesPerBlock;
        byte[]? block = GetRefcountBlock(blockIndex);
        if (block is null)
        {
            return 0;
        }

        int slot = (int)(clusterIndex % _refcountEntriesPerBlock);
        ReadOnlySpan<byte> raw = block.AsSpan(slot * _refcountEntryBytes, _refcountEntryBytes);
        return _refcountEntryBytes switch
        {
            2 => BinaryPrimitives.ReadUInt16BigEndian(raw),
            4 => BinaryPrimitives.ReadUInt32BigEndian(raw),
            _ => BinaryPrimitives.ReadUInt64BigEndian(raw),
        };
    }

    private void SetRefcount(ulong clusterIndex, ulong value)
    {
        ulong blockIndex = clusterIndex / _refcountEntriesPerBlock;
        byte[] block = GetRefcountBlock(blockIndex)
            ?? throw new InvalidDataException("The qcow2 refcount block is missing.");
        WriteRefcountEntry(blockIndex, block, clusterIndex, value);
    }

    private void DecrementRefcount(ulong clusterIndex)
    {
        ulong current = GetRefcount(clusterIndex);
        if (current > 1)
        {
            SetRefcount(clusterIndex, current - 1);
        }
    }

    private void WriteRefcountEntry(ulong blockIndex, byte[] block, ulong clusterIndex, ulong value)
    {
        int slot = (int)(clusterIndex % _refcountEntriesPerBlock);
        int offset = slot * _refcountEntryBytes;
        Span<byte> raw = block.AsSpan(offset, _refcountEntryBytes);
        switch (_refcountEntryBytes)
        {
            case 2:
                BinaryPrimitives.WriteUInt16BigEndian(raw, (ushort)Math.Min(value, ushort.MaxValue));
                break;
            case 4:
                BinaryPrimitives.WriteUInt32BigEndian(raw, (uint)Math.Min(value, uint.MaxValue));
                break;
            default:
                BinaryPrimitives.WriteUInt64BigEndian(raw, value);
                break;
        }

        ulong blockOffset = ReadRefcountTableEntry(blockIndex);
        if (blockOffset == 0)
        {
            throw new InvalidDataException("The qcow2 refcount block is missing.");
        }

        WriteAt((long)(blockOffset + (ulong)offset), raw);
    }

    private byte[]? GetRefcountBlock(ulong blockIndex)
    {
        if (_refcountBlocks.TryGetValue(blockIndex, out byte[]? cached))
        {
            return cached;
        }

        ulong blockOffset = ReadRefcountTableEntry(blockIndex);
        if (blockOffset == 0)
        {
            return null;
        }

        ulong fileLength = (ulong)_stream.Length;
        if (blockOffset > fileLength || fileLength - blockOffset < (ulong)_clusterSize)
        {
            throw new InvalidDataException("A qcow2 refcount block is outside the file.");
        }

        byte[] block = new byte[_clusterSize];
        _stream.Position = (long)blockOffset;
        _stream.ReadExactly(block);
        _refcountBlocks[blockIndex] = block;
        return block;
    }

    private void WriteL1Entry(uint l1Index, ulong value)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(raw, value);
        WriteAt((long)(_l1Offset + (l1Index * 8ul)), raw);
    }

    private void WriteCluster(long offset, ReadOnlySpan<byte> data)
    {
        WriteAt(offset, data);
    }

    private void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        _stream.Position = offset;
        _stream.Write(data);
    }

    private static long AlignUp(long value, int alignment)
    {
        long mask = alignment - 1;
        return (value + mask) & ~mask;
    }
}
