using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// Opens an original Xbox hard-disk image (raw or qcow2) offline, parses its
/// partition layout and exposes the FATX partitions C, E, F, G, X, Y and Z.
/// </summary>
public sealed class XboxHddImage : IDisposable
{
    private readonly IDiskImage _disk;
    private readonly Dictionary<string, FatxFileSystem?> _volumes =
        new(StringComparer.OrdinalIgnoreCase);

    private XboxHddImage(
        string imagePath,
        IDiskImage disk,
        bool isQcow2,
        bool writable,
        XboxHddPartitionTable partitionTable)
    {
        ImagePath = imagePath;
        _disk = disk;
        IsQcow2 = isQcow2;
        IsWritable = writable;
        PartitionTable = partitionTable;
    }

    /// <summary>Gets the image path.</summary>
    public string ImagePath { get; }

    /// <summary>Gets a value indicating whether the image is qcow2 (otherwise raw).</summary>
    public bool IsQcow2 { get; }

    /// <summary>Gets a value indicating whether this image was opened for writing.</summary>
    public bool IsWritable { get; }

    /// <summary>Gets the total number of 512-byte sectors in the virtual disk.</summary>
    public uint SectorCount => _disk.SectorCount;

    /// <summary>Gets the virtual disk size in bytes.</summary>
    public long SizeBytes => (long)_disk.SectorCount * 512;

    /// <summary>Gets the parsed partition layout.</summary>
    public XboxHddPartitionTable PartitionTable { get; }

    /// <summary>Gets the fixed and optional partitions across the disk.</summary>
    public IReadOnlyList<XboxHddPartition> Partitions => PartitionTable.Partitions;

    /// <summary>Gets the underlying sector image (used by the transactional writer).</summary>
    internal IDiskImage Disk => _disk;

    /// <summary>Opens a raw or qcow2 Xbox hard-disk image without a core session.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="writable">True to open the image for writing.</param>
    /// <returns>The opened image.</returns>
    /// <exception cref="InvalidDataException">The image or partition table is malformed.</exception>
    public static XboxHddImage Open(string path, bool writable = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The Xbox hard-disk image was not found.", path);
        }

        bool isQcow2 = IsQcow2Image(path);
        IDiskImage disk = isQcow2
            ? new Qcow2DiskImage(path, writable, writable ? FileShare.None : FileShare.ReadWrite)
            : new RawDiskImage(path, writable, writable ? FileShare.None : FileShare.ReadWrite);
        try
        {
            XboxHddPartitionTable table = XboxHddPartitionTable.Parse(disk);
            return new XboxHddImage(path, disk, isQcow2, writable, table);
        }
        catch
        {
            disk.Dispose();
            throw;
        }
    }

    /// <summary>Finds a partition by letter on the parsed layout.</summary>
    /// <param name="letter">Drive letter without a colon.</param>
    /// <returns>The partition, or null when absent.</returns>
    public XboxHddPartition? FindPartition(string letter)
    {
        return PartitionTable.Find(letter);
    }

    /// <summary>
    /// Tries to open a partition as FATX. An unformatted partition (no FATX
    /// superblock) returns null; a damaged FATX superblock throws.
    /// </summary>
    /// <param name="partition">Partition to open.</param>
    /// <returns>The FATX filesystem, or null when the partition is not formatted.</returns>
    public FatxFileSystem? TryOpenVolume(XboxHddPartition partition)
    {
        ArgumentNullException.ThrowIfNull(partition);
        if (partition.StartLba >= SectorCount
            || (ulong)partition.StartLba + partition.SectorCount > SectorCount)
        {
            throw new InvalidDataException(
                $"Partition {partition.DriveLabel} is outside the disk image.");
        }

        if (_volumes.TryGetValue(partition.Letter, out FatxFileSystem? cached))
        {
            return cached;
        }

        Span<byte> sector = stackalloc byte[512];
        _disk.ReadSector(partition.StartLba, sector);
        if (sector[0] != (byte)'F' || sector[1] != (byte)'A' || sector[2] != (byte)'T' || sector[3] != (byte)'X')
        {
            if (!IsWritable)
            {
                _volumes[partition.Letter] = null;
            }

            return null;
        }

        FatxFileSystem volume = FatxFileSystem.Open(
            _disk,
            partition.StartLba,
            partition.SectorCount);
        if (!IsWritable)
        {
            _volumes[partition.Letter] = volume;
        }

        return volume;
    }

    /// <summary>Opens a partition as FATX or explains that it is not formatted.</summary>
    /// <param name="partition">Partition to open.</param>
    /// <returns>The FATX filesystem.</returns>
    /// <exception cref="InvalidDataException">The partition has no FATX superblock.</exception>
    public FatxFileSystem OpenVolume(XboxHddPartition partition)
    {
        return TryOpenVolume(partition)
               ?? throw new InvalidDataException(
                   $"Partition {partition.DriveLabel} is not formatted as FATX.");
    }

    /// <summary>Lists a directory in a FATX partition.</summary>
    /// <param name="partition">Partition to browse.</param>
    /// <param name="path">FATX directory path; <c>\</c> is the root.</param>
    /// <returns>The directory entries.</returns>
    public IReadOnlyList<FatxFileSystem.Entry> ListDirectory(
        XboxHddPartition partition,
        string path = "\\")
    {
        return OpenVolume(partition).ListDirectory(path);
    }

    /// <summary>Reads a file from a FATX partition.</summary>
    /// <param name="partition">Partition to read.</param>
    /// <param name="path">FATX file path.</param>
    /// <returns>The file bytes.</returns>
    public byte[] ReadFile(XboxHddPartition partition, string path)
    {
        return OpenVolume(partition).ReadFile(path);
    }

    /// <summary>Returns free/used cluster accounting for a formatted partition.</summary>
    /// <param name="partition">Partition to measure.</param>
    /// <returns>The space report, or null when the partition is not formatted.</returns>
    public FatxVolumeSpace? TryGetSpace(XboxHddPartition partition)
    {
        return TryOpenVolume(partition)?.GetSpace();
    }

    /// <summary>Validates the FATX tree of one formatted partition.</summary>
    /// <param name="partition">Partition to validate.</param>
    /// <exception cref="InvalidDataException">The partition is not formatted or its tree is damaged.</exception>
    public void ValidatePartition(XboxHddPartition partition)
    {
        OpenVolume(partition).ValidateTree();
    }

    /// <summary>
    /// Validates the FATX tree of every formatted partition in the layout.
    /// Partitions without a FATX superblock (usually absent F or G) are skipped.
    /// </summary>
    public void ValidateFormattedPartitions()
    {
        foreach (XboxHddPartition partition in Partitions)
        {
            TryOpenVolume(partition)?.ValidateTree();
        }
    }

    /// <summary>Exports one file from a FATX partition to a host file.</summary>
    /// <param name="partition">Partition to read.</param>
    /// <param name="path">FATX file path.</param>
    /// <param name="destinationPath">Host destination path.</param>
    public void ExportFile(XboxHddPartition partition, string path, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(partition);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string destination = Path.GetFullPath(destinationPath);
        string source = Path.GetFullPath(ImagePath);
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(destination, source, comparison))
        {
            throw new IOException("The export destination cannot be the hard-disk image itself.");
        }

        FatxFileSystem volume = OpenVolume(partition);
        FatxFileSystem.Entry entry = volume.GetFileEntry(path);
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        string temporary = destination + ".xgrid-export-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(
                       temporary,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                volume.CopyFileTo(entry, output);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temporary file must not hide the export error.
            }

            throw;
        }
    }

    /// <summary>Closes the backing disk image.</summary>
    public void Dispose()
    {
        _volumes.Clear();
        _disk.Dispose();
    }

    private static bool IsQcow2Image(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4
               && BinaryPrimitives.ReadUInt32BigEndian(magic) == 0x514649FB;
    }
}
