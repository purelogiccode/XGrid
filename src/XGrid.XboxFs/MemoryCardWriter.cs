using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// Writes a single host file into a FATX memory-unit image. The import is
/// performed on a temporary copy, validated by reading the file back, and only
/// then moved over the original image, so a failed import cannot corrupt the
/// card. The card must not be attached to a running core while this runs.
/// </summary>
public static class MemoryCardWriter
{
    private const uint SuperblockSectors = 8;
    private const int EntrySize = 64;
    private const int MaxNameLength = 42;
    private const uint FreeEntry = 0;
    private const uint DeletedEntry = 0xE5;
    private const uint EndEntry = 0xFF;

    /// <summary>
    /// Copies one file into a directory on a memory-unit image.
    /// </summary>
    /// <param name="imagePath">FATX memory-unit image to modify.</param>
    /// <param name="directoryPath">FATX directory, <c>\</c> for the root.</param>
    /// <param name="sourcePath">Host file to import.</param>
    /// <exception cref="IOException">The card is full, the name is invalid or the file exists.</exception>
    public static void Import(string imagePath, string directoryPath, string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("The memory-card image was not found.", imagePath);
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The file to import was not found.", sourcePath);
        }

        string name = ValidateName(Path.GetFileName(sourcePath));
        string normalizedDirectory = NormalizeDirectory(directoryPath);
        long size = new FileInfo(sourcePath).Length;
        if (size > uint.MaxValue)
        {
            throw new IOException("The file is too large for a FATX memory unit.");
        }

        string temporary = imagePath + ".xgrid-import-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(imagePath, temporary, overwrite: false);
            WriteFile(temporary, normalizedDirectory, name, sourcePath, (uint)size);
            VerifyFile(temporary, normalizedDirectory, name, sourcePath, (uint)size);
            File.Move(temporary, imagePath, overwrite: true);
        }
        catch (IOException)
        {
            TryDelete(temporary);
            throw;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void WriteFile(
        string imagePath,
        string directoryPath,
        string name,
        string sourcePath,
        uint size)
    {
        using var disk = new RawDiskImage(imagePath, writable: true, share: FileShare.None);
        FatxFileSystem fileSystem = FatxFileSystem.Open(disk, 0, disk.SectorCount);
        FatxLayout layout = fileSystem.Layout;
        uint directoryCluster = ResolveDirectory(fileSystem, directoryPath);

        bool exists = fileSystem.ListDirectory(directoryPath)
            .Any(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            throw new IOException($"A file named '{name}' already exists in that folder.");
        }

        uint fatStart = layout.BaseLba + SuperblockSectors;
        uint fatSectors = layout.DataStartLba - fatStart;
        byte[] fat = new byte[fatSectors * 512];
        for (uint sector = 0; sector < fatSectors; sector++)
        {
            disk.ReadSector(fatStart + sector, fat.AsSpan((int)(sector * 512), 512));
        }

        uint clusterBytes = layout.ClusterSectors * 512;
        uint clusterCount = size == 0 ? 0 : (size + clusterBytes - 1) / clusterBytes;
        var clusters = new List<uint>((int)clusterCount);
        uint searchFrom = 2;
        for (uint i = 0; i < clusterCount; i++)
        {
            uint cluster = FindFreeCluster(layout, fat, ref searchFrom);
            if (cluster == 0)
            {
                throw new IOException("The memory card does not have enough free space.");
            }

            clusters.Add(cluster);
            WriteFat(fat, cluster, layout.Wide ? 0xFFFFFFFFu : 0xFFFFu, layout.Wide);
        }

        for (int i = 0; i < clusters.Count; i++)
        {
            uint next = i + 1 < clusters.Count
                ? clusters[i + 1]
                : layout.Wide ? 0xFFFFFFFFu : 0xFFFFu;
            WriteFat(fat, clusters[i], next, layout.Wide);
            WriteData(disk, layout, clusters[i], sourcePath, (uint)i * clusterBytes, size);
        }

        DirectorySlot slot = FindDirectorySlot(disk, layout, fat, directoryCluster);
        WriteEntry(disk, layout, slot, name, clusters.Count > 0 ? clusters[0] : 0, size);

        for (uint sector = 0; sector < fatSectors; sector++)
        {
            disk.WriteSector(fatStart + sector, fat.AsSpan((int)(sector * 512), 512));
        }
    }

    private static uint ResolveDirectory(FatxFileSystem fileSystem, string directoryPath)
    {
        if (string.Equals(directoryPath, "\\", StringComparison.Ordinal))
        {
            return 1;
        }

        string parent = Parent(directoryPath);
        string leaf = directoryPath[(directoryPath.LastIndexOf('\\') + 1)..];
        FatxFileSystem.Entry? directory = fileSystem.ListDirectory(parent)
            .FirstOrDefault(entry => entry.IsDirectory
                && string.Equals(entry.Name, leaf, StringComparison.OrdinalIgnoreCase));
        return directory is null
            ? throw new DirectoryNotFoundException($"Directory '{directoryPath}' was not found.")
            : directory.Value.StartCluster;
    }

    private static uint FindFreeCluster(FatxLayout layout, byte[] fat, ref uint searchFrom)
    {
        for (uint cluster = searchFrom; cluster <= layout.MaxCluster; cluster++)
        {
            if (ReadFat(fat, cluster, layout.Wide) != FreeEntry)
            {
                continue;
            }

            uint dataLba = layout.DataStartLba + ((cluster - 1) * layout.ClusterSectors);
            if (dataLba + layout.ClusterSectors > layout.BaseLba + layout.SectorCount)
            {
                continue;
            }

            searchFrom = cluster + 1;
            return cluster;
        }

        return 0;
    }

    private static DirectorySlot FindDirectorySlot(
        RawDiskImage disk,
        FatxLayout layout,
        byte[] fat,
        uint startCluster)
    {
        uint cluster = startCluster;
        uint previous = 0;
        uint guard = layout.MaxCluster + 1;
        Span<byte> data = stackalloc byte[512];
        while (cluster != 0 && cluster < (layout.Wide ? 0xFFFFFFF8u : 0xFFF8u) && guard-- > 0)
        {
            if (cluster == 0 || cluster > layout.MaxCluster)
            {
                throw new InvalidDataException($"Directory chain leaves the card at cluster {cluster}.");
            }

            uint baseLba = layout.DataStartLba + ((cluster - 1) * layout.ClusterSectors);
            for (uint sector = 0; sector < layout.ClusterSectors; sector++)
            {
                data.Clear();
                disk.ReadSector(baseLba + sector, data);
                for (int offset = 0; offset + EntrySize <= data.Length; offset += EntrySize)
                {
                    byte marker = data[offset];
                    if (marker == EndEntry || marker == FreeEntry || marker == DeletedEntry)
                    {
                        return new DirectorySlot(baseLba + sector, offset, marker == EndEntry);
                    }
                }
            }

            previous = cluster;
            cluster = ReadFat(fat, cluster, layout.Wide);
        }

        if (guard == 0)
        {
            throw new InvalidDataException("Directory chain loops.");
        }

        // The directory is full (no free slot and no end marker). Link a new
        // zeroed cluster so the entry has room; the reader follows the chain.
        uint search = 2;
        uint newCluster = FindFreeCluster(layout, fat, ref search);
        if (newCluster == 0)
        {
            throw new IOException("The memory card does not have enough free space for another file entry.");
        }

        WriteFat(fat, newCluster, layout.Wide ? 0xFFFFFFFFu : 0xFFFFu, layout.Wide);
        if (previous != 0)
        {
            WriteFat(fat, previous, newCluster, layout.Wide);
        }

        uint newBase = layout.DataStartLba + ((newCluster - 1) * layout.ClusterSectors);
        Span<byte> zero = stackalloc byte[512];
        zero.Clear();
        for (uint sector = 0; sector < layout.ClusterSectors; sector++)
        {
            disk.WriteSector(newBase + sector, zero);
        }

        return new DirectorySlot(newBase, 0, false);
    }

    private static void WriteEntry(
        RawDiskImage disk,
        FatxLayout layout,
        DirectorySlot slot,
        string name,
        uint startCluster,
        uint size)
    {
        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(slot.Lba, sector);
        Span<byte> entry = sector.Slice(slot.Offset, EntrySize);
        entry.Clear();
        entry[0] = (byte)name.Length;
        entry[1] = 0;
        Encoding.ASCII.GetBytes(name).CopyTo(entry[2..]);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[44..], startCluster);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[48..], size);
        WriteTimestamps(entry[52..]);

        if (slot.WasEnd)
        {
            int nextOffset = slot.Offset + EntrySize;
            if (nextOffset + EntrySize <= 512)
            {
                sector[nextOffset] = (byte)EndEntry;
            }
            else if ((slot.Lba - layout.DataStartLba) % layout.ClusterSectors
                     != layout.ClusterSectors - 1)
            {
                Span<byte> nextSector = stackalloc byte[512];
                disk.ReadSector(slot.Lba + 1, nextSector);
                nextSector[0] = (byte)EndEntry;
                disk.WriteSector(slot.Lba + 1, nextSector);
            }
        }

        disk.WriteSector(slot.Lba, sector);
    }

    private static void WriteTimestamps(Span<byte> entry)
    {
        DateTime now = DateTime.Now;
        int year = Math.Clamp(now.Year, 1980, 2107);
        ushort date = (ushort)(((year - 1980) << 9) | (now.Month << 5) | now.Day);
        ushort time = (ushort)((now.Hour << 11) | (now.Minute << 5) | (now.Second / 2));
        BinaryPrimitives.WriteUInt16LittleEndian(entry, time);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], date);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], date);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], date);
    }

    private static void WriteData(
        RawDiskImage disk,
        FatxLayout layout,
        uint cluster,
        string sourcePath,
        uint offset,
        uint totalSize)
    {
        uint clusterBytes = layout.ClusterSectors * 512;
        uint remaining = totalSize > offset ? totalSize - offset : 0;
        int wanted = (int)Math.Min(clusterBytes, remaining);
        byte[] buffer = new byte[clusterBytes];
        if (wanted > 0)
        {
            using var source = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            source.Position = offset;
            source.ReadExactly(buffer, 0, wanted);
        }

        uint baseLba = layout.DataStartLba + ((cluster - 1) * layout.ClusterSectors);
        for (uint sector = 0; sector < layout.ClusterSectors; sector++)
        {
            disk.WriteSector(baseLba + sector, buffer.AsSpan((int)(sector * 512), 512));
        }
    }

    private static void VerifyFile(
        string imagePath,
        string directoryPath,
        string name,
        string sourcePath,
        uint size)
    {
        using MemoryCardImage card = MemoryCardImage.Open(imagePath);
        bool found = card.ListDirectory(directoryPath)
            .Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (!found)
        {
            throw new InvalidDataException("The imported file did not verify on the card.");
        }

        FatxFileSystem.Entry entry = card.ListDirectory(directoryPath)
            .First(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (entry.IsDirectory || entry.Size != size)
        {
            throw new InvalidDataException("The imported file did not verify on the card.");
        }

        string filePath = string.Equals(directoryPath, "\\", StringComparison.Ordinal)
            ? "\\" + name
            : directoryPath + "\\" + name;
        byte[] written = card.ReadFile(filePath);
        byte[] source = File.ReadAllBytes(sourcePath);
        if (!written.AsSpan().SequenceEqual(source))
        {
            throw new InvalidDataException("The imported file did not read back correctly.");
        }
    }

    private static string ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new IOException("The file name is empty.");
        }

        if (name.Length > MaxNameLength)
        {
            throw new IOException($"The file name is longer than {MaxNameLength} characters.");
        }

        foreach (char c in name)
        {
            if (c is < ' ' or > '~' || c is '\\' or '/')
            {
                throw new IOException("The file name contains characters FATX cannot store.");
            }
        }

        return name;
    }

    private static string NormalizeDirectory(string path)
    {
        string[] parts = (path ?? string.Empty).Split(
            ['/', '\\'],
            StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? "\\" : "\\" + string.Join('\\', parts);
    }

    private static string Parent(string path)
    {
        int separator = path.LastIndexOf('\\');
        return separator <= 0 ? "\\" : path[..separator];
    }

    private static uint ReadFat(byte[] fat, uint cluster, bool wide)
    {
        uint offset = cluster * (wide ? 4u : 2u);
        return wide
            ? BinaryPrimitives.ReadUInt32LittleEndian(fat.AsSpan((int)offset, 4))
            : BinaryPrimitives.ReadUInt16LittleEndian(fat.AsSpan((int)offset, 2));
    }

    private static void WriteFat(byte[] fat, uint cluster, uint value, bool wide)
    {
        uint offset = cluster * (wide ? 4u : 2u);
        if (wide)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(fat.AsSpan((int)offset, 4), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(fat.AsSpan((int)offset, 2), (ushort)value);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A leftover temporary file must not hide the original error.
        }
    }

    private readonly record struct DirectorySlot(uint Lba, int Offset, bool WasEnd);
}
