using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// The on-disk geometry of one FATX volume. Writers use the same values the
/// reader parsed so both sides agree on cluster numbering.
/// </summary>
/// <param name="BaseLba">Partition start in 512-byte sectors.</param>
/// <param name="SectorCount">Partition size in 512-byte sectors.</param>
/// <param name="ClusterSectors">Sectors per cluster.</param>
/// <param name="DataStartLba">First data cluster's LBA.</param>
/// <param name="MaxCluster">Highest valid cluster number.</param>
/// <param name="Wide">True when the FAT uses 32-bit entries.</param>
public readonly record struct FatxLayout(
    uint BaseLba,
    uint SectorCount,
    uint ClusterSectors,
    uint DataStartLba,
    uint MaxCluster,
    bool Wide);

/// <summary>Bytes and cluster counts reported for one FATX volume.</summary>
/// <param name="TotalClusters">Usable data clusters in the partition.</param>
/// <param name="FreeClusters">Clusters whose FAT entry is free.</param>
/// <param name="ClusterBytes">Bytes per cluster.</param>
public sealed record FatxVolumeSpace(uint TotalClusters, uint FreeClusters, uint ClusterBytes)
{
    /// <summary>Gets the total data-area size in bytes.</summary>
    public ulong TotalBytes => (ulong)TotalClusters * ClusterBytes;

    /// <summary>Gets the free data-area size in bytes.</summary>
    public ulong FreeBytes => (ulong)FreeClusters * ClusterBytes;

    /// <summary>Gets the used data-area size in bytes.</summary>
    public ulong UsedBytes => TotalBytes - FreeBytes;
}

/// <summary>
/// Read-only FATX filesystem reader for Xbox hard-disk partitions.
/// Layout facts (verified against a real image): 4096-byte superblock with ASCII magic
/// "FATX", volume serial, cluster size in 512-byte sectors (32 on HDD); FAT of
/// little-endian entries after the superblock (16-bit below 0xFFF5 clusters, 32-bit
/// above; free entries read back as zero); data clusters numbered from 1 with the root
/// directory first; 64-byte directory entries (name length, attributes, 42-byte ASCII
/// name, start cluster, size; 0xFF ends a directory, 0x00 is a free slot). Timestamps
/// are not interpreted.
/// </summary>
public sealed class FatxFileSystem
{
    private const uint SuperblockSectors = 8;
    private const uint Signature = 0x58544146u;
    private const int EntrySize = 64;
    private const int MaxNameLength = 42;
    private const ulong WideEntryThreshold = 0xFFF0u;
    private const ulong FatAlignmentBytes = 4096;

    private readonly IDiskImage _disk;
    private readonly uint _base;
    private readonly uint _sectors;
    private readonly uint _clusterSectors;
    private readonly uint _dataStart;
    private readonly uint _maxCluster;
    private readonly bool _wide;
    private readonly uint _endMarker;

    private FatxFileSystem(
        IDiskImage disk,
        uint partitionLba,
        uint partitionSectors,
        uint clusterSectors,
        uint dataStart,
        uint maxCluster,
        bool wide)
    {
        _disk = disk;
        _base = partitionLba;
        _sectors = partitionSectors;
        _clusterSectors = clusterSectors;
        _dataStart = dataStart;
        _maxCluster = maxCluster;
        _wide = wide;
        _endMarker = wide ? 0xFFFFFFF8u : 0xFFF8u;
        Layout = new FatxLayout(
            partitionLba,
            partitionSectors,
            clusterSectors,
            dataStart,
            maxCluster,
            wide);
    }

    /// <summary>Gets the parsed volume geometry.</summary>
    public FatxLayout Layout { get; }

    /// <summary>A parsed FATX directory entry.</summary>
    /// <remarks>Creates an entry record.</remarks>
    public readonly struct Entry(string name, byte attributes, uint startCluster, uint size)
    {

        /// <summary>Gets the file or directory name.</summary>
        public string Name { get; } = name;

        /// <summary>Gets the attribute byte (0x10 = directory).</summary>
        private byte Attributes { get; } = attributes;

        /// <summary>Gets the first data cluster (0 when empty).</summary>
        public uint StartCluster { get; } = startCluster;

        /// <summary>Gets the size in bytes.</summary>
        public uint Size { get; } = size;

        /// <summary>Gets whether the entry is a directory.</summary>
        public bool IsDirectory => (Attributes & 0x10) != 0;

        /// <summary>Gets whether the entry carries the FATX read-only attribute.</summary>
        public bool IsReadOnly => (Attributes & 0x01) != 0;
    }

    /// <summary>Opens the FATX partition at the given LBA with the given size in sectors.</summary>
    public static FatxFileSystem Open(IDiskImage disk, uint partitionLba, uint partitionSectors)
    {
        ArgumentNullException.ThrowIfNull(disk);
        if (partitionSectors < 16)
        {
            throw new ArgumentException("Partition is too small.", nameof(partitionSectors));
        }

        Span<byte> superblock = stackalloc byte[16];
        ReadSectors(disk, partitionLba, superblock);
        if (ReadU32(superblock, 0) != Signature)
        {
            throw new InvalidDataException(
                $"Not a FATX superblock at LBA 0x{partitionLba:X}.");
        }

        uint clusterSectors = ReadU32(superblock, 8);
        if (clusterSectors == 0 || clusterSectors > 256)
        {
            throw new InvalidDataException($"Bad FATX cluster size {clusterSectors}.");
        }

        // Layout facts match libfatx: the FAT holds one entry per cluster the
        // whole partition would fit plus one reserved entry, its byte size is
        // rounded up to a 4 KiB boundary, and data clusters start after it.
        ulong partitionBytes = (ulong)partitionSectors * 512;
        ulong bytesPerCluster = (ulong)clusterSectors * 512;
        ulong fatEntries = (partitionBytes / bytesPerCluster) + 1;
        bool wide = fatEntries >= WideEntryThreshold;
        ulong fatBytes = fatEntries * (wide ? 4ul : 2ul);
        ulong remainder = fatBytes % FatAlignmentBytes;
        if (remainder != 0)
        {
            fatBytes += FatAlignmentBytes - remainder;
        }

        ulong fatSectors = fatBytes / 512;
        if (fatSectors == 0
            || (ulong)partitionLba + SuperblockSectors + fatSectors >= partitionLba + (ulong)partitionSectors)
        {
            throw new InvalidDataException("The FATX FAT leaves the partition.");
        }

        if (partitionBytes < fatBytes + FatAlignmentBytes)
        {
            throw new InvalidDataException("The FATX partition is too small for its FAT.");
        }

        ulong maxCluster64 = (partitionBytes - fatBytes - FatAlignmentBytes) / bytesPerCluster;
        if (maxCluster64 == 0 || maxCluster64 > 0x0FFFFFFFul)
        {
            throw new InvalidDataException("The FATX volume has an unsupported cluster count.");
        }

        ulong dataStart64 = (ulong)partitionLba + SuperblockSectors + fatSectors;
        if (dataStart64 > uint.MaxValue)
        {
            throw new InvalidDataException("The FATX partition starts beyond the image.");
        }

        uint dataStart = (uint)dataStart64;
        uint maxCluster = (uint)maxCluster64;
        return new FatxFileSystem(
            disk, partitionLba, partitionSectors, clusterSectors, dataStart, maxCluster, wide);
    }

    /// <summary>
    /// Gets the usable-cluster accounting for the volume's FAT. Clusters that
    /// would extend past the partition's end are not counted as usable.
    /// </summary>
    public FatxVolumeSpace GetSpace()
    {
        byte[] fat = LoadFatBytes();
        uint entryCount = FatEntryCount(fat);
        uint usableMax = Math.Min(UsableMaxCluster(), entryCount > 0 ? entryCount - 1 : 0);
        uint free = 0;
        for (uint cluster = 2; cluster <= usableMax; cluster++)
        {
            ulong offset = (ulong)cluster * (uint)(_wide ? 4 : 2);
            uint value = _wide
                ? ReadU32(fat, (int)offset)
                : ReadU16(fat, (int)offset);
            if (value == 0)
            {
                free++;
            }
        }

        return new FatxVolumeSpace(usableMax, free, _clusterSectors * 512);
    }

    /// <summary>
    /// Walks the full directory tree and every file's cluster chain, verifying
    /// that no chain leaves the partition, loops, shares a cluster with another
    /// chain or is shorter than its declared size.
    /// </summary>
    public void ValidateTree()
    {
        byte[] fat = LoadFatBytes();
        uint entryCount = FatEntryCount(fat);
        uint usableMax = Math.Min(UsableMaxCluster(), entryCount > 0 ? entryCount - 1 : 0);
        if (usableMax < 1)
        {
            throw new InvalidDataException("The FATX volume has no usable clusters.");
        }

        var usedClusters = new HashSet<uint>();
        var visitedDirectories = new HashSet<uint>();
        var pending = new Stack<(uint Cluster, int Depth)>();
        pending.Push((1, 0));
        while (pending.Count > 0)
        {
            (uint directoryCluster, int depth) = pending.Pop();
            if (depth > 64)
            {
                throw new InvalidDataException("The FATX directory tree is too deep.");
            }

            if (!visitedDirectories.Add(directoryCluster))
            {
                throw new InvalidDataException("The FATX directory tree contains a loop or shared folder.");
            }

            var directoryChain = new HashSet<uint>();
            foreach (uint cluster in WalkValidatedChain(
                         directoryCluster,
                         fat,
                         usableMax,
                         directoryChain,
                         "directory"))
            {
                if (!usedClusters.Add(cluster))
                {
                    throw new InvalidDataException(
                        $"Directory cluster {cluster} is shared with another chain.");
                }
            }

            foreach (Entry entry in ListDirectoryClusters(directoryCluster))
            {
                if (entry.IsDirectory)
                {
                    if (entry.StartCluster == 0 || entry.StartCluster > usableMax)
                    {
                        throw new InvalidDataException(
                            $"Directory '{entry.Name}' has an invalid cluster.");
                    }

                    pending.Push((entry.StartCluster, depth + 1));
                    continue;
                }

                if (entry.Size == 0)
                {
                    continue;
                }

                if (entry.StartCluster == 0 || entry.StartCluster > usableMax)
                {
                    throw new InvalidDataException($"File '{entry.Name}' has an invalid cluster.");
                }

                ulong clusters = 0;
                foreach (uint cluster in WalkValidatedChain(
                             entry.StartCluster,
                             fat,
                             usableMax,
                             allocated: null,
                             $"file '{entry.Name}'"))
                {
                    if (!usedClusters.Add(cluster))
                    {
                        throw new InvalidDataException(
                            $"File '{entry.Name}' shares cluster {cluster} with another chain.");
                    }

                    clusters++;
                }

                ulong capacity = clusters * _clusterSectors * 512;
                if (entry.Size > capacity)
                {
                    throw new InvalidDataException(
                        $"File '{entry.Name}' declares {entry.Size} bytes but its chain holds {capacity}.");
                }
            }
        }
    }

    private IEnumerable<uint> WalkValidatedChain(
        uint start,
        byte[] fat,
        uint usableMax,
        HashSet<uint>? allocated,
        string label)
    {
        uint cluster = start;
        uint guard = usableMax;
        while (cluster != 0 && cluster < _endMarker)
        {
            if (guard == 0)
            {
                throw new InvalidDataException($"The {label} chain loops.");
            }

            guard--;
            if (cluster > usableMax)
            {
                throw new InvalidDataException(
                    $"The {label} chain leaves the usable partition at cluster {cluster}.");
            }

            if (allocated is not null && !allocated.Add(cluster))
            {
                throw new InvalidDataException($"The {label} chain loops at cluster {cluster}.");
            }

            yield return cluster;
            uint next = ReadFatEntry(fat, cluster);
            if (next == cluster)
            {
                throw new InvalidDataException($"The {label} chain loops at cluster {cluster}.");
            }

            cluster = next;
        }
    }

    private uint ReadFatEntry(byte[] fat, uint cluster)
    {
        ulong offset = (ulong)cluster * (uint)(_wide ? 4 : 2);
        if (offset + (uint)(_wide ? 4 : 2) > (ulong)fat.Length)
        {
            throw new InvalidDataException($"FAT cluster {cluster} leaves the FAT.");
        }

        return _wide
            ? ReadU32(fat, (int)offset)
            : ReadU16(fat, (int)offset);
    }

    private uint FatEntryCount(byte[] fat)
    {
        return (uint)(fat.Length / (_wide ? 4 : 2));
    }

    private byte[] LoadFatBytes()
    {
        ulong fatStart = (ulong)_base + SuperblockSectors;
        ulong dataStart = _dataStart;
        if (dataStart <= fatStart)
        {
            throw new InvalidDataException("The FATX FAT has no space before the data area.");
        }

        ulong fatBytes = (dataStart - fatStart) * 512;
        if (fatBytes > int.MaxValue)
        {
            throw new InvalidDataException("The FATX FAT is too large to read.");
        }

        byte[] fat = new byte[fatBytes];
        Span<byte> sector = stackalloc byte[512];
        ulong fatSectorCount = fatBytes / 512;
        for (ulong i = 0; i < fatSectorCount; i++)
        {
            ReadSectors(_disk, (uint)(fatStart + i), sector);
            sector.CopyTo(fat.AsSpan((int)(i * 512), 512));
        }

        return fat;
    }

    private uint UsableMaxCluster()
    {
        return _maxCluster;
    }

    /// <summary>Lists the directory at the given path (both <c>/</c> and <c>\</c> work).</summary>
    public IReadOnlyList<Entry> ListDirectory(string path)
    {
        uint cluster = ResolveDirectory(path);
        var entries = new List<Entry>();
        foreach (uint dataCluster in WalkChain(cluster))
        {
            if (!ReadDirectoryCluster(dataCluster, entries))
            {
                break;
            }
        }

        return entries;
    }

    /// <summary>Gets the entry for one file at the given path.</summary>
    /// <param name="path">FATX file path.</param>
    /// <returns>The parsed directory entry.</returns>
    public Entry GetFileEntry(string path)
    {
        return ResolveFile(path);
    }

    /// <summary>Reads the file at the given path.</summary>
    public byte[] ReadFile(string path)
    {
        return ReadFile(ResolveFile(path));
    }

    /// <summary>
    /// Opens a sequential read-only stream over a file entry without buffering
    /// the whole file in memory.
    /// </summary>
    /// <param name="entry">File entry to read.</param>
    /// <returns>A stream positioned at the start of the file.</returns>
    public Stream OpenFile(Entry entry)
    {
        if (entry.IsDirectory)
        {
            throw new InvalidOperationException($"'{entry.Name}' is a directory.");
        }

        ulong dataStartByte = (ulong)_dataStart * 512;
        ulong volumeEndByte = ((ulong)_base + _sectors) * 512;
        ulong capacity = dataStartByte <= volumeEndByte
            ? volumeEndByte - dataStartByte
            : 0;
        if (entry.Size > capacity)
        {
            throw new InvalidDataException(
                $"File '{entry.Name}' declares {entry.Size} bytes, but the FATX data area holds {capacity}.");
        }

        return new FatxFileReadStream(this, entry);
    }

    /// <summary>
    /// Streams a file's contents into a host stream without buffering the whole
    /// file in memory.
    /// </summary>
    /// <param name="entry">File entry to read.</param>
    /// <param name="destination">Writable destination stream.</param>
    public void CopyFileTo(Entry entry, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (entry.IsDirectory)
        {
            throw new InvalidOperationException($"'{entry.Name}' is a directory.");
        }

        ulong dataStartByte = (ulong)_dataStart * 512;
        ulong volumeEndByte = ((ulong)_base + _sectors) * 512;
        ulong capacity = dataStartByte <= volumeEndByte
            ? volumeEndByte - dataStartByte
            : 0;
        if (entry.Size > capacity)
        {
            throw new InvalidDataException(
                $"File '{entry.Name}' declares {entry.Size} bytes, but the FATX data area holds {capacity}.");
        }

        if (entry.Size == 0)
        {
            return;
        }

        uint clusterBytes = _clusterSectors * 512;
        byte[] buffer = new byte[clusterBytes];
        uint remaining = entry.Size;
        foreach (uint cluster in WalkChain(entry.StartCluster))
        {
            int want = (int)Math.Min(remaining, clusterBytes);
            ReadCluster(cluster, buffer.AsSpan(0, want));
            destination.Write(buffer, 0, want);
            remaining -= (uint)want;
            if (remaining == 0)
            {
                return;
            }
        }

        throw new InvalidDataException(
            $"File '{entry.Name}' is truncated at {entry.Size - remaining} of {entry.Size} bytes.");
    }

    /// <summary>Reads the given file entry.</summary>
    public byte[] ReadFile(Entry entry)
    {
        if (entry.IsDirectory)
        {
            throw new InvalidOperationException($"'{entry.Name}' is a directory.");
        }

        // The size comes from a directory entry. Bound it by the volume's data
        // area before allocating: a corrupt entry must not request a buffer
        // larger than the image can possibly hold.
        ulong dataStartByte = (ulong)_dataStart * 512;
        ulong volumeEndByte = ((ulong)_base + _sectors) * 512;
        ulong capacity = dataStartByte <= volumeEndByte
            ? volumeEndByte - dataStartByte
            : 0;
        if (entry.Size > int.MaxValue || entry.Size > capacity)
        {
            throw new InvalidDataException(
                $"File '{entry.Name}' declares {entry.Size} bytes, but the FATX data area holds {capacity}.");
        }

        byte[] data = new byte[entry.Size];
        if (entry.Size == 0)
        {
            return data;
        }

        int filled = 0;
        foreach (uint cluster in WalkChain(entry.StartCluster))
        {
            int want = Math.Min(data.Length - filled, (int)(_clusterSectors * 512));
            ReadCluster(cluster, data.AsSpan(filled, want));
            filled += want;
            if (filled >= data.Length)
            {
                break;
            }
        }

        return filled < data.Length
            ? throw new InvalidDataException(
                $"File '{entry.Name}' is truncated at {filled} of {data.Length} bytes.")
            : data;
    }

    private static bool TryParseEntry(ReadOnlySpan<byte> raw, uint maxCluster, out Entry entry)
    {
        entry = default;
        if (raw.Length < EntrySize)
        {
            return false;
        }

        byte length = raw[0];
        if (length == 0xFF || length == 0x00 || length > MaxNameLength)
        {
            return false;
        }

        byte attributes = raw[1];
        if ((attributes & ~0x37u) != 0)
        {
            return false;
        }

        for (int i = 0; i < length; i++)
        {
            byte c = raw[2 + i];
            if (c < 32 || c > 126)
            {
                return false;
            }
        }

        uint start = ReadU32(raw, 44);
        uint size = ReadU32(raw, 48);
        if (start > maxCluster || size > 2000000000u)
        {
            return false;
        }

        string name = System.Text.Encoding.ASCII.GetString(raw.Slice(2, length));
        entry = new Entry(name, attributes, start, size);
        return true;
    }

    private uint ResolveDirectory(string path)
    {
        uint cluster = 1;
        foreach (string part in Split(path))
        {
            cluster = Find(cluster, part, expectDirectory: true).StartCluster;
        }

        return cluster;
    }

    private Entry ResolveFile(string path)
    {
        string[] parts = Split(path);
        if (parts.Length == 0)
        {
            throw new FileNotFoundException($"Empty path '{path}'.");
        }

        uint cluster = 1;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            cluster = Find(cluster, parts[i], expectDirectory: true).StartCluster;
        }

        return Find(cluster, parts[^1], expectDirectory: false);
    }

    private Entry Find(uint cluster, string name, bool expectDirectory)
    {
        bool wrongType = false;
        foreach (Entry entry in ListDirectoryClusters(cluster))
        {
            if (!string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (entry.IsDirectory != expectDirectory)
            {
                wrongType = true;
                continue;
            }

            return entry;
        }

        if (wrongType)
        {
            throw new InvalidOperationException(
                expectDirectory ? $"'{name}' is not a directory." : $"'{name}' is not a file.");
        }

        if (expectDirectory)
        {
            throw new DirectoryNotFoundException($"Directory '{name}' was not found.");
        }

        throw new FileNotFoundException($"File '{name}' was not found.");
    }

    private List<Entry> ListDirectoryClusters(uint cluster)
    {
        var entries = new List<Entry>();
        foreach (uint dataCluster in WalkChain(cluster))
        {
            if (!ReadDirectoryCluster(dataCluster, entries))
            {
                break;
            }
        }

        return entries;
    }

    private bool ReadDirectoryCluster(uint cluster, List<Entry> entries)
    {
        Span<byte> sector = stackalloc byte[512];
        uint baseLba = ClusterToLba(cluster);
        for (uint i = 0; i < _clusterSectors; i++)
        {
            sector.Clear();
            ReadSectors(_disk, baseLba + i, sector);
            for (int offset = 0; offset + EntrySize <= sector.Length; offset += EntrySize)
            {
                ReadOnlySpan<byte> raw = sector.Slice(offset, EntrySize);
                if (raw[0] == 0xFF)
                {
                    return false;
                }

                if (TryParseEntry(raw, _maxCluster, out Entry entry))
                {
                    entries.Add(entry);
                }
            }
        }

        return true;
    }

    private IEnumerable<uint> WalkChain(uint start)
    {
        uint cluster = start;
        uint guard = _maxCluster;
        while (cluster != 0 && cluster < _endMarker)
        {
            if (guard == 0)
            {
                throw new InvalidDataException("FAT chain loops.");
            }

            guard--;
            yield return cluster > _maxCluster ? throw new InvalidDataException($"FAT chain leaves the partition at {cluster}.") : cluster;
            cluster = ReadFat(cluster);
        }
    }

    private uint ReadFat(uint cluster)
    {
        int entrySize = _wide ? 4 : 2;
        uint byteOffset = cluster * (uint)entrySize;
        uint lba = _base + SuperblockSectors + (byteOffset / 512u);
        int offset = (int)(byteOffset % 512u);
        Span<byte> sector = stackalloc byte[512];
        if (offset + entrySize <= 512)
        {
            ReadSectors(_disk, lba, sector);
            return _wide ? ReadU32(sector, offset) : ReadU16(sector, offset);
        }

        Span<byte> next = stackalloc byte[512];
        ReadSectors(_disk, lba, sector);
        ReadSectors(_disk, lba + 1, next);
        return (uint)(sector[511] | (next[0] << 8));
    }

    private void ReadCluster(uint cluster, Span<byte> destination)
    {
        uint baseLba = ClusterToLba(cluster);
        Span<byte> sector = stackalloc byte[512];
        int filled = 0;
        while (filled < destination.Length)
        {
            ReadSectors(_disk, baseLba + (uint)(filled / 512), sector);
            int count = Math.Min(destination.Length - filled, 512);
            sector.Slice(0, count).CopyTo(destination.Slice(filled, count));
            filled += count;
        }
    }

    private uint ClusterToLba(uint cluster)
    {
        if (cluster == 0 || cluster > _maxCluster)
        {
            throw new InvalidDataException($"Cluster {cluster} is out of range.");
        }

        checked
        {
            uint lba = _dataStart + ((cluster - 1) * _clusterSectors);
            if (lba + _clusterSectors > _base + _sectors)
            {
                throw new InvalidDataException($"Cluster {cluster} leaves the partition.");
            }

            return lba;
        }
    }

    private static string[] Split(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static void ReadSectors(IDiskImage disk, uint lba, Span<byte> destination)
    {
        Span<byte> sector = stackalloc byte[512];
        int filled = 0;
        while (filled < destination.Length)
        {
            disk.ReadSector(lba + (uint)(filled / 512), sector);
            int count = Math.Min(destination.Length - filled, 512);
            sector.Slice(0, count).CopyTo(destination.Slice(filled, count));
            filled += count;
        }
    }

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset)
    {
        return (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
    }

    private static uint ReadU16(ReadOnlySpan<byte> data, int offset)
    {
        return (uint)(data[offset] | (data[offset + 1] << 8));
    }

    private sealed class FatxFileReadStream : Stream
    {
        private readonly FatxFileSystem _owner;
        private readonly uint _size;
        private readonly uint _clusterBytes;
        private readonly byte[] _buffer;
        private long _position;
        private uint _nextCluster;
        private bool _hasCluster;
        private int _bufferOffset;
        private int _bufferLength;

        public FatxFileReadStream(FatxFileSystem owner, Entry entry)
        {
            _owner = owner;
            _size = entry.Size;
            _clusterBytes = owner._clusterSectors * 512;
            _buffer = new byte[_clusterBytes];
            if (entry.Size > 0)
            {
                if (entry.StartCluster == 0 || entry.StartCluster > owner._maxCluster)
                {
                    throw new InvalidDataException($"File '{entry.Name}' has an invalid cluster.");
                }

                _nextCluster = entry.StartCluster;
            }
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _size;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            int total = 0;
            while (!buffer.IsEmpty)
            {
                if (_bufferOffset >= _bufferLength)
                {
                    if (!Fill())
                    {
                        break;
                    }
                }

                int take = Math.Min(buffer.Length, _bufferLength - _bufferOffset);
                _buffer.AsSpan(_bufferOffset, take).CopyTo(buffer);
                _bufferOffset += take;
                _position += take;
                buffer = buffer[take..];
                total += take;
            }

            return total;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        private bool Fill()
        {
            if (_position >= _size)
            {
                return false;
            }

            if (!_hasCluster)
            {
                _hasCluster = true;
            }
            else
            {
                if (_nextCluster == 0 || _nextCluster >= _owner._endMarker)
                {
                    throw new InvalidDataException("The FATX file is truncated.");
                }

                if (_nextCluster > _owner._maxCluster)
                {
                    throw new InvalidDataException($"The FATX file chain leaves the partition at {_nextCluster}.");
                }
            }

            uint cluster = _nextCluster;
            if (cluster == 0 || cluster > _owner._maxCluster)
            {
                throw new InvalidDataException($"File cluster {cluster} is out of range.");
            }

            int wanted = (int)Math.Min(_clusterBytes, _size - _position);
            _owner.ReadCluster(cluster, _buffer.AsSpan(0, wanted));
            _nextCluster = _owner.ReadFat(cluster);
            _bufferOffset = 0;
            _bufferLength = wanted;
            return true;
        }
    }
}
