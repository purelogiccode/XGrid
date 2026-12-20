using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using XGrid.Storage;

namespace XGrid.XboxFs.Tests;

/// <summary>
/// Builds a sparse raw or qcow2 Xbox hard-disk image with the fixed retail
/// FATX partitions and a small test F: partition, for writer round-trip tests.
/// </summary>
internal sealed class XboxHddTestImage : IDisposable
{
    public const uint DiskSectors = 0x1000000;
    public const uint FStartLba = XboxHddPartitionTable.RetailEndLba;
    public const uint FSectorCount = 0x2000;

    private const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint ioControlCode,
        IntPtr inputBuffer,
        int inputBufferSize,
        IntPtr outputBuffer,
        int outputBufferSize,
        out int bytesReturned,
        IntPtr overlapped);

    public XboxHddTestImage(string directory, string name, bool qcow2, bool includeF = true)
    {
        IsQcow2 = qcow2;
        Path = System.IO.Path.Combine(directory, name);
        if (qcow2)
        {
            CreateQcow2(Path);
        }
        else
        {
            CreateSparseRaw(Path);
        }

        using IDiskImage disk = OpenDisk(writable: true);
        if (includeF)
        {
            WritePartitionTable(disk, FStartLba, FSectorCount);
            MemoryCardWriter.Format(disk, FStartLba, FSectorCount);
        }

        MemoryCardWriter.Format(disk, XboxHddPartitionTable.CStartLba, XboxHddPartitionTable.CSectorCount);
        MemoryCardWriter.Format(disk, XboxHddPartitionTable.EStartLba, XboxHddPartitionTable.ESectorCount);
        MemoryCardWriter.Format(disk, XboxHddPartitionTable.XStartLba, XboxHddPartitionTable.GameCacheSectors);
        MemoryCardWriter.Format(disk, XboxHddPartitionTable.YStartLba, XboxHddPartitionTable.GameCacheSectors);
        MemoryCardWriter.Format(disk, XboxHddPartitionTable.ZStartLba, XboxHddPartitionTable.GameCacheSectors);
    }

    public string Path { get; }

    public bool IsQcow2 { get; }

    public IDiskImage OpenDisk(bool writable)
    {
        return IsQcow2
            ? new Qcow2DiskImage(Path, writable)
            : new RawDiskImage(Path, writable, writable ? FileShare.None : FileShare.ReadWrite);
    }

    public void SetRootEntryReadOnly(string partitionLetter, string entryName)
    {
        FatxLayout layout;
        int index = -1;
        using (XboxHddImage image = XboxHddImage.Open(Path))
        {
            XboxHddPartition partition = image.FindPartition(partitionLetter)
                ?? throw new InvalidOperationException("Partition not found.");
            FatxFileSystem volume = image.OpenVolume(partition);
            layout = volume.Layout;
            var entries = volume.ListDirectory("\\");
            for (int i = 0; i < entries.Count; i++)
            {
                if (string.Equals(entries[i].Name, entryName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        if (index < 0 || index >= 8)
        {
            throw new InvalidOperationException("Only an entry in the first root sector can be patched.");
        }

        using IDiskImage disk = OpenDisk(writable: true);
        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(layout.DataStartLba, sector);
        sector[(index * 64) + 1] |= 0x01;
        disk.WriteSector(layout.DataStartLba, sector);
    }

    public void CorruptPartitionTable()
    {
        using IDiskImage disk = OpenDisk(writable: true);
        Span<byte> sector = stackalloc byte[512];
        sector.Clear();
        "****PARTINFO****"u8.CopyTo(sector);
        sector[16] = 0xFF;
        disk.WriteSector(0, sector);
    }

    public void WriteSector(uint lba, ReadOnlySpan<byte> sector)
    {
        using IDiskImage disk = OpenDisk(writable: true);
        disk.WriteSector(lba, sector);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(Path))
            {
                File.SetAttributes(Path, FileAttributes.Normal);
                File.Delete(Path);
            }
        }
        catch (IOException)
        {
            // A leftover test image must not fail cleanup.
        }
    }

    private static void CreateSparseRaw(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        if (OperatingSystem.IsWindows())
        {
            if (!DeviceIoControl(
                    stream.SafeFileHandle,
                    FsctlSetSparse,
                    IntPtr.Zero,
                    0,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero))
            {
                throw new IOException("Could not mark the test image sparse.");
            }
        }

        stream.SetLength((long)DiskSectors * 512);
    }

    private static void CreateQcow2(string path)
    {
        const int clusterBits = 16;
        const int clusterSize = 1 << clusterBits;
        const uint l1Size = 16;
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        stream.SetLength(4L * clusterSize);
        Span<byte> header = stackalloc byte[104];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x514649FBu);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 3);
        BinaryPrimitives.WriteUInt32BigEndian(header[20..], clusterBits);
        BinaryPrimitives.WriteUInt64BigEndian(header[24..], (ulong)DiskSectors * 512);
        BinaryPrimitives.WriteUInt32BigEndian(header[36..], l1Size);
        BinaryPrimitives.WriteUInt64BigEndian(header[40..], clusterSize);
        BinaryPrimitives.WriteUInt64BigEndian(header[48..], 2ul * clusterSize);
        BinaryPrimitives.WriteUInt32BigEndian(header[56..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(header[96..], 4);
        BinaryPrimitives.WriteUInt32BigEndian(header[100..], 104);
        stream.Position = 0;
        stream.Write(header);

        Span<byte> tableEntry = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(tableEntry, 3UL * clusterSize);
        stream.Position = 2 * clusterSize;
        stream.Write(tableEntry);

        Span<byte> refcount = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(refcount, 1);
        stream.Position = 3 * clusterSize;
        for (int cluster = 0; cluster < 4; cluster++)
        {
            stream.Write(refcount);
        }
    }

    private static void WritePartitionTable(IDiskImage disk, uint fStart, uint fSectorCount)
    {
        Span<byte> sector = stackalloc byte[512];
        sector.Clear();
        "****PARTINFO****"u8.CopyTo(sector);
        sector[16] = 0;
        int entry = 0x30 + (5 * 0x20);
        BinaryPrimitives.WriteUInt32LittleEndian(sector[(entry + 0x10)..], 0x80000000u);
        BinaryPrimitives.WriteUInt32LittleEndian(sector[(entry + 0x14)..], fStart);
        BinaryPrimitives.WriteUInt32LittleEndian(sector[(entry + 0x18)..], fSectorCount);
        disk.WriteSector(0, sector);
    }
}
