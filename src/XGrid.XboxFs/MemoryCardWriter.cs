using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// Edits a FATX memory-unit image: import a file, create a folder, rename an
/// entry or delete a file/folder. Every operation runs on a temporary copy,
/// verifies the result by reopening it, and only then replaces the original
/// image, so a failed edit cannot corrupt the card. The card must not be
/// attached to a running core while an edit runs.
/// </summary>
public static class MemoryCardWriter
{
    private const uint SuperblockSectors = 8;
    private const int EntrySize = 64;
    private const int MaxNameLength = 42;
    private const uint FreeEntry = 0;
    private const uint DeletedEntry = 0xE5;
    private const uint EndEntry = 0xFF;
    private const int MaxDirectoryDepth = 32;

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

        EnsureImportSource(sourcePath);

        string name = ValidateName(Path.GetFileName(sourcePath));
        string directory = NormalizeDirectory(directoryPath);
        long size = new FileInfo(sourcePath).Length;
        if (size > uint.MaxValue)
        {
            throw new IOException("The file is too large for a FATX memory unit.");
        }

        Mutate(
            imagePath,
            (disk, fileSystem, layout) =>
                WriteFile(disk, fileSystem, layout, directory, name, sourcePath, (uint)size, overwrite: false),
            temporary => VerifyFile(temporary, directory, name, sourcePath, (uint)size));
    }

    /// <summary>Creates an empty folder in a directory on the card.</summary>
    /// <param name="imagePath">FATX memory-unit image to modify.</param>
    /// <param name="directoryPath">Parent directory, <c>\</c> for the root.</param>
    /// <param name="name">New folder name.</param>
    public static void CreateDirectory(string imagePath, string directoryPath, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        string folder = ValidateName(name);
        string directory = NormalizeDirectory(directoryPath);
        Mutate(
            imagePath,
            (disk, fileSystem, layout) =>
                CreateDirectoryCore(disk, fileSystem, layout, directory, folder),
            temporary => VerifyDirectory(temporary, directory, folder));
    }

    /// <summary>Renames one file or folder inside a directory.</summary>
    /// <param name="imagePath">FATX memory-unit image to modify.</param>
    /// <param name="directoryPath">Directory holding the entry.</param>
    /// <param name="oldName">Current name.</param>
    /// <param name="newName">New name.</param>
    public static void Rename(
        string imagePath,
        string directoryPath,
        string oldName,
        string newName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        string current = ValidateName(oldName);
        string replacement = ValidateName(newName);
        string directory = NormalizeDirectory(directoryPath);
        Mutate(
            imagePath,
            (disk, fileSystem, layout) =>
                RenameCore(disk, fileSystem, layout, directory, current, replacement),
            temporary => VerifyRenamed(temporary, directory, current, replacement));
    }

    /// <summary>
    /// Deletes one file or folder. A non-empty folder is refused unless
    /// <paramref name="recursive"/> is true.
    /// </summary>
    /// <param name="imagePath">FATX memory-unit image to modify.</param>
    /// <param name="directoryPath">Directory holding the entry.</param>
    /// <param name="name">Entry to delete.</param>
    /// <param name="recursive">True to delete a folder's contents too.</param>
    public static void Delete(
        string imagePath,
        string directoryPath,
        string name,
        bool recursive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        string entryName = ValidateName(name);
        string directory = NormalizeDirectory(directoryPath);
        Mutate(
            imagePath,
            (disk, fileSystem, layout) =>
                DeleteCore(disk, fileSystem, layout, directory, entryName, recursive),
            temporary => VerifyDeleted(temporary, directory, entryName));
    }

    /// <summary>
    /// Copies one host file into a directory of an already-open FATX volume
    /// (a hard-disk partition or a memory-unit image). The caller owns the
    /// transaction, backup and verification around this operation.
    /// </summary>
    /// <param name="disk">Writable disk image holding the volume.</param>
    /// <param name="fileSystem">FATX volume opened on the same disk image.</param>
    /// <param name="directoryPath">FATX directory, <c>\</c> for the root.</param>
    /// <param name="sourcePath">Host file to import.</param>
    /// <param name="overwrite">True to replace an existing file with the same name.</param>
    public static void Import(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        string directoryPath,
        string sourcePath,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        EnsureImportSource(sourcePath);

        string name = ValidateName(Path.GetFileName(sourcePath));
        string directory = NormalizeDirectory(directoryPath);
        long size = new FileInfo(sourcePath).Length;
        if (size > uint.MaxValue)
        {
            throw new IOException("The file is too large for a FATX volume.");
        }

        WriteFile(disk, fileSystem, fileSystem.Layout, directory, name, sourcePath, (uint)size, overwrite);
    }

    /// <summary>
    /// Writes an in-memory byte array as a file in a directory of an
    /// already-open FATX volume. The caller owns the surrounding transaction.
    /// </summary>
    /// <param name="disk">Writable disk image holding the volume.</param>
    /// <param name="fileSystem">FATX volume opened on the same disk image.</param>
    /// <param name="directoryPath">FATX directory, <c>\</c> for the root.</param>
    /// <param name="name">New file name.</param>
    /// <param name="data">File contents.</param>
    /// <param name="overwrite">True to replace an existing file with the same name.</param>
    public static void ImportBytes(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        string directoryPath,
        string name,
        byte[] data,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(data);
        string fileName = ValidateName(name);
        string directory = NormalizeDirectory(directoryPath);
        if (data.LongLength > uint.MaxValue)
        {
            throw new IOException("The file is too large for a FATX volume.");
        }

        using var source = new MemoryStream(data, writable: false);
        WriteFileCore(
            disk,
            fileSystem,
            fileSystem.Layout,
            directory,
            fileName,
            source,
            (uint)data.Length,
            overwrite);
    }

    /// <summary>
    /// Streams a file of known length into a directory of an already-open FATX
    /// volume. The caller owns the surrounding transaction.
    /// </summary>
    /// <param name="disk">Writable disk image holding the volume.</param>
    /// <param name="fileSystem">FATX volume opened on the same disk image.</param>
    /// <param name="directoryPath">FATX directory, <c>\</c> for the root.</param>
    /// <param name="name">New file name.</param>
    /// <param name="source">Readable stream positioned at the file's start.</param>
    /// <param name="size">Exact number of bytes to copy from <paramref name="source"/>.</param>
    /// <param name="overwrite">True to replace an existing file with the same name.</param>
    public static void ImportStream(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        string directoryPath,
        string name,
        Stream source,
        long size,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead)
        {
            throw new ArgumentException("The source stream is not readable.", nameof(source));
        }

        string fileName = ValidateName(name);
        string directory = NormalizeDirectory(directoryPath);
        if (size < 0 || size > uint.MaxValue)
        {
            throw new IOException("The file is too large for a FATX volume.");
        }

        WriteFileCore(
            disk,
            fileSystem,
            fileSystem.Layout,
            directory,
            fileName,
            source,
            (uint)size,
            overwrite);
    }

    /// <summary>Rejects missing, directory or reparse-point import sources.</summary>
    /// <param name="sourcePath">Host source path.</param>
    internal static void EnsureImportSource(string sourcePath)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The file to import was not found.", sourcePath);
        }

        FileAttributes attributes = File.GetAttributes(sourcePath);
        if ((attributes & FileAttributes.ReparsePoint) != FileAttributes.None)
        {
            throw new IOException(
                "Symbolic links and junctions cannot be imported into a FATX image.");
        }

        if ((attributes & FileAttributes.Directory) != FileAttributes.None)
        {
            throw new IOException("A directory cannot be imported as a file.");
        }
    }

    /// <summary>Creates an empty folder in an already-open FATX volume.</summary>
    /// <param name="disk">Writable disk image holding the volume.</param>
    /// <param name="fileSystem">FATX volume opened on the same disk image.</param>
    /// <param name="directoryPath">Parent directory, <c>\</c> for the root.</param>
    /// <param name="name">New folder name.</param>
    public static void CreateDirectory(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        string directoryPath,
        string name)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(fileSystem);
        string folder = ValidateName(name);
        string directory = NormalizeDirectory(directoryPath);
        CreateDirectoryCore(disk, fileSystem, fileSystem.Layout, directory, folder);
    }

    /// <summary>Renames one file or folder in an already-open FATX volume.</summary>
    /// <param name="disk">Writable disk image holding the volume.</param>
    /// <param name="fileSystem">FATX volume opened on the same disk image.</param>
    /// <param name="directoryPath">Directory holding the entry.</param>
    /// <param name="oldName">Current name.</param>
    /// <param name="newName">New name.</param>
    public static void Rename(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        string directoryPath,
        string oldName,
        string newName)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(fileSystem);
        string current = ValidateName(oldName);
        string replacement = ValidateName(newName);
        string directory = NormalizeDirectory(directoryPath);
        RenameCore(disk, fileSystem, fileSystem.Layout, directory, current, replacement);
    }

    /// <summary>Deletes one entry in an already-open FATX volume.</summary>
    /// <param name="disk">Writable disk image holding the volume.</param>
    /// <param name="fileSystem">FATX volume opened on the same disk image.</param>
    /// <param name="directoryPath">Directory holding the entry.</param>
    /// <param name="name">Entry to delete.</param>
    /// <param name="recursive">True to delete a folder's contents too.</param>
    public static void Delete(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        string directoryPath,
        string name,
        bool recursive)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(fileSystem);
        string entryName = ValidateName(name);
        string directory = NormalizeDirectory(directoryPath);
        DeleteCore(disk, fileSystem, fileSystem.Layout, directory, entryName, recursive);
    }

    /// <summary>
    /// Formats a partition as an empty FATX volume in place. The caller owns
    /// the surrounding backup, temporary copy and verification transaction.
    /// </summary>
    /// <param name="disk">Writable disk image holding the partition.</param>
    /// <param name="partitionLba">Partition start in 512-byte sectors.</param>
    /// <param name="partitionSectors">Partition size in 512-byte sectors.</param>
    /// <param name="clusterSectors">Sectors per cluster; 32 for a hard-disk volume.</param>
    public static void Format(
        IDiskImage disk,
        uint partitionLba,
        uint partitionSectors,
        uint clusterSectors = 32)
    {
        ArgumentNullException.ThrowIfNull(disk);
        if (partitionSectors < 16)
        {
            throw new ArgumentException("Partition is too small.", nameof(partitionSectors));
        }

        if (clusterSectors == 0
            || clusterSectors > 256
            || (clusterSectors & (clusterSectors - 1)) != 0)
        {
            throw new ArgumentException("Cluster size must be a power of two from 1 to 256 sectors.", nameof(clusterSectors));
        }

        ulong partitionEnd = (ulong)partitionLba + partitionSectors;
        if (partitionEnd > disk.SectorCount)
        {
            throw new InvalidDataException("The FATX partition leaves the disk image.");
        }

        ulong partitionBytes = (ulong)partitionSectors * 512;
        ulong bytesPerCluster = (ulong)clusterSectors * 512;
        ulong fatEntries = (partitionBytes / bytesPerCluster) + 1;
        bool wide = fatEntries >= 0xFFF0ul;
        ulong fatBytes = fatEntries * (wide ? 4ul : 2ul);
        ulong remainder = fatBytes % 4096;
        if (remainder != 0)
        {
            fatBytes += 4096 - remainder;
        }

        ulong fatSectors64 = fatBytes / 512;
        if (fatSectors64 == 0
            || partitionBytes < fatBytes + 4096
            || (ulong)partitionLba + SuperblockSectors + fatSectors64 + clusterSectors > partitionEnd)
        {
            throw new InvalidDataException("The FATX volume geometry does not fit its partition.");
        }

        ulong maxCluster = (partitionBytes - fatBytes - 4096) / bytesPerCluster;
        if (maxCluster == 0 || maxCluster > 0x0FFFFFFFul)
        {
            throw new InvalidDataException("The FATX volume has an unsupported cluster count.");
        }

        uint fatSectors = (uint)fatSectors64;
        Span<byte> superblock = stackalloc byte[4096];
        superblock.Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock, 0x58544146u);
        BinaryPrimitives.WriteUInt32LittleEndian(
            superblock[4..],
            (uint)Random.Shared.NextInt64(0, (long)uint.MaxValue + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[8..], clusterSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(superblock[16..], 0);
        for (uint sector = 0; sector < SuperblockSectors; sector++)
        {
            disk.WriteSector(partitionLba + sector, superblock.Slice((int)(sector * 512), 512));
        }

        Span<byte> fatSector = stackalloc byte[512];
        fatSector.Clear();
        if (wide)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(fatSector, 0xFFFFFFF8u);
            BinaryPrimitives.WriteUInt32LittleEndian(fatSector[4..], 0xFFFFFFFFu);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(fatSector, 0xFFF8);
            BinaryPrimitives.WriteUInt16LittleEndian(fatSector[2..], 0xFFFF);
        }

        disk.WriteSector(partitionLba + SuperblockSectors, fatSector);
        Span<byte> zero = stackalloc byte[512];
        zero.Clear();
        for (uint sector = 1; sector < fatSectors; sector++)
        {
            disk.WriteSector(partitionLba + SuperblockSectors + sector, zero);
        }

        uint dataStart = partitionLba + SuperblockSectors + fatSectors;
        Span<byte> ff = stackalloc byte[512];
        ff.Fill(0xFF);
        for (uint sector = 0; sector < clusterSectors; sector++)
        {
            disk.WriteSector(dataStart + sector, ff);
        }
    }

    /// <summary>Gets the backup path used by the writer for a card image.</summary>
    /// <param name="imagePath">FATX memory-unit image.</param>
    /// <returns>The sidecar path that holds the previous image.</returns>
    public static string BackupPath(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return imagePath + ".bak";
    }

    /// <summary>Returns true when an edit backup exists for a card image.</summary>
    /// <param name="imagePath">FATX memory-unit image.</param>
    public static bool HasBackup(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return File.Exists(BackupPath(imagePath));
    }

    /// <summary>
    /// Replaces a card with the backup written before its last successful edit.
    /// </summary>
    /// <param name="imagePath">FATX memory-unit image to restore.</param>
    /// <remarks>
    /// The backup is copied to a temporary file, validated as FATX, and renamed
    /// over the live image, so an interrupted restore leaves the current card
    /// intact. The backup itself is kept, which makes a restore repeatable.
    /// </remarks>
    /// <exception cref="FileNotFoundException">No backup exists for the image.</exception>
    /// <exception cref="InvalidDataException">The backup is not a FATX card.</exception>
    public static void Restore(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        string backup = BackupPath(imagePath);
        if (!File.Exists(backup))
        {
            throw new FileNotFoundException("No backup exists for this memory card.", backup);
        }

        string temporary = imagePath + ".xgrid-restore-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(backup, temporary, overwrite: false);
            using (MemoryCardImage card = MemoryCardImage.Open(temporary))
            {
                _ = card.ListDirectory();
            }

            File.Move(temporary, imagePath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void Mutate(
        string imagePath,
        Action<IDiskImage, FatxFileSystem, FatxLayout> mutate,
        Action<string> verify)
    {
        string temporary = imagePath + ".xgrid-edit-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(imagePath, temporary, overwrite: false);
            using (var disk = new RawDiskImage(temporary, writable: true, share: FileShare.None))
            {
                FatxFileSystem fileSystem = FatxFileSystem.Open(disk, 0, disk.SectorCount);
                mutate(disk, fileSystem, fileSystem.Layout);
            }

            verify(temporary);

            // Keep the verified previous image only once the new one is ready
            // to commit. A failed edit never replaces the last good backup.
            CreateBackup(imagePath);
            File.Move(temporary, imagePath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void CreateBackup(string imagePath)
    {
        string backup = BackupPath(imagePath);
        string temporary = backup + ".xgrid-backup-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(imagePath, temporary, overwrite: false);
            File.Move(temporary, backup, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>
    /// Caches the FAT for a batch of writes inside one caller-owned
    /// transaction. Directory entries and file data are written to the disk
    /// immediately; the FAT is stored on <see cref="Commit"/>.
    /// </summary>
    internal sealed class Session
    {
        private readonly IDiskImage _disk;
        private readonly FatxLayout _layout;
        private readonly byte[] _fat;

        public Session(IDiskImage disk, FatxFileSystem fileSystem)
        {
            ArgumentNullException.ThrowIfNull(disk);
            ArgumentNullException.ThrowIfNull(fileSystem);
            _disk = disk;
            _layout = fileSystem.Layout;
            _fat = LoadFat(disk, _layout);
        }

        public string EnsureDirectory(string parentPath, string desiredName)
        {
            string name = ValidateName(desiredName);
            string parent = NormalizeDirectory(parentPath);
            uint parentCluster = ResolveDirectoryCached(parent);
            LocatedEntry? existing = FindEntry(_disk, _layout, _fat, parentCluster, name);
            if (existing is { } found)
            {
                string path = string.Equals(parent, "\\", StringComparison.Ordinal)
                    ? "\\" + found.Name
                    : parent + "\\" + found.Name;
                if (!found.IsDirectory)
                {
                    throw new IOException($"A file named '{found.Name}' already exists in that folder.");
                }

                if (found.IsReadOnly)
                {
                    throw new IOException($"The folder '{path}' is read-only.");
                }

                return found.Name;
            }

            uint search = 2;
            uint cluster = FindFreeCluster(_layout, _fat, ref search);
            if (cluster == 0)
            {
                throw new IOException("The FATX volume does not have enough free space.");
            }

            SetFatEntry(_fat, cluster, EndMarker(_layout), _layout.Wide);
            ZeroCluster(_disk, _layout, cluster);
            DirectorySlot slot = FindDirectorySlot(_disk, _layout, _fat, parentCluster);
            WriteEntry(_disk, _layout, slot, name, attributes: 0x10, cluster, 0);
            return name;
        }

        public void ImportBytes(string directoryPath, string name, byte[] data, bool overwrite)
        {
            ArgumentNullException.ThrowIfNull(data);
            string fileName = ValidateName(name);
            string directory = NormalizeDirectory(directoryPath);
            if (data.LongLength > uint.MaxValue)
            {
                throw new IOException("The file is too large for a FATX volume.");
            }

            using var source = new MemoryStream(data, writable: false);
            WriteFile(directory, fileName, source, (uint)data.Length, overwrite);
        }

        public void ImportStream(
            string directoryPath,
            string name,
            Stream source,
            long size,
            bool overwrite)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (!source.CanRead)
            {
                throw new ArgumentException("The source stream is not readable.", nameof(source));
            }

            string fileName = ValidateName(name);
            string directory = NormalizeDirectory(directoryPath);
            if (size < 0 || size > uint.MaxValue)
            {
                throw new IOException("The file is too large for a FATX volume.");
            }

            WriteFile(directory, fileName, source, (uint)size, overwrite);
        }

        public void Commit()
        {
            StoreFat(_disk, _layout, _fat);
        }

        private void WriteFile(
            string directoryPath,
            string name,
            Stream? source,
            uint size,
            bool overwrite)
        {
            uint directoryCluster = ResolveDirectoryCached(directoryPath);
            LocatedEntry? existing = FindEntry(_disk, _layout, _fat, directoryCluster, name);
            if (existing is { } conflict)
            {
                if (!overwrite)
                {
                    throw new IOException($"A file named '{name}' already exists in that folder.");
                }

                if (conflict.IsDirectory)
                {
                    throw new IOException($"A folder named '{name}' already exists in that folder.");
                }

                if (conflict.IsReadOnly)
                {
                    throw new IOException($"The file '{name}' is read-only.");
                }

                FreeChain(_fat, _layout, conflict.StartCluster);
                MarkSlotDeleted(_disk, conflict.Slot);
            }

            uint clusterBytes = _layout.ClusterSectors * 512;
            ulong needed = size == 0
                ? 0
                : (((ulong)size + clusterBytes - 1) / clusterBytes);
            if (needed > _layout.MaxCluster)
            {
                throw new IOException("The FATX volume does not have enough free space.");
            }

            var clusters = new List<uint>((int)needed);
            uint searchFrom = 2;
            for (ulong i = 0; i < needed; i++)
            {
                uint cluster = FindFreeCluster(_layout, _fat, ref searchFrom);
                if (cluster == 0)
                {
                    throw new IOException("The FATX volume does not have enough free space.");
                }

                clusters.Add(cluster);
                SetFatEntry(_fat, cluster, EndMarker(_layout), _layout.Wide);
            }

            for (int i = 0; i < clusters.Count; i++)
            {
                uint next = i + 1 < clusters.Count
                    ? clusters[i + 1]
                    : EndMarker(_layout);
                SetFatEntry(_fat, clusters[i], next, _layout.Wide);
            }

            if (clusters.Count > 0)
            {
                if (source is null)
                {
                    throw new InvalidOperationException("A non-empty file needs a source stream.");
                }

                byte[] buffer = new byte[clusterBytes];
                ulong remaining = size;
                for (int i = 0; i < clusters.Count; i++)
                {
                    int wanted = (int)Math.Min(remaining, clusterBytes);
                    source.ReadExactly(buffer, 0, wanted);
                    if (wanted < clusterBytes)
                    {
                        Array.Clear(buffer, wanted, (int)clusterBytes - wanted);
                    }

                    uint baseLba = _layout.DataStartLba + ((clusters[i] - 1) * _layout.ClusterSectors);
                    for (uint sector = 0; sector < _layout.ClusterSectors; sector++)
                    {
                        _disk.WriteSector(baseLba + sector, buffer.AsSpan((int)(sector * 512), 512));
                    }

                    remaining -= (uint)wanted;
                }
            }

            DirectorySlot slot = FindDirectorySlot(_disk, _layout, _fat, directoryCluster);
            WriteEntry(
                _disk,
                _layout,
                slot,
                name,
                attributes: 0,
                clusters.Count > 0 ? clusters[0] : 0,
                size);
        }

        private uint ResolveDirectoryCached(string directoryPath)
        {
            if (string.Equals(directoryPath, "\\", StringComparison.Ordinal))
            {
                return 1;
            }

            uint cluster = 1;
            string currentPath = "\\";
            foreach (string part in directoryPath.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                LocatedEntry? directory = null;
                foreach (LocatedEntry entry in ReadEntries(_disk, _layout, _fat, cluster))
                {
                    if (entry.IsDirectory
                        && string.Equals(entry.Name, part, StringComparison.OrdinalIgnoreCase))
                    {
                        directory = entry;
                        break;
                    }
                }

                string childPath = string.Equals(currentPath, "\\", StringComparison.Ordinal)
                    ? "\\" + part
                    : currentPath + "\\" + part;
                if (directory is not { } found)
                {
                    throw new DirectoryNotFoundException($"Directory '{directoryPath}' was not found.");
                }

                if (found.IsReadOnly)
                {
                    throw new IOException($"The folder '{childPath}' is read-only.");
                }

                cluster = found.StartCluster;
                currentPath = childPath;
            }

            return cluster;
        }
    }

    private static void WriteFile(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        FatxLayout layout,
        string directoryPath,
        string name,
        string sourcePath,
        uint size,
        bool overwrite)
    {
        if (size > 0)
        {
            using var source = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                128 * 1024,
                FileOptions.SequentialScan);
            WriteFileCore(disk, fileSystem, layout, directoryPath, name, source, size, overwrite);
            return;
        }

        WriteFileCore(disk, fileSystem, layout, directoryPath, name, source: null, size, overwrite);
    }

    private static void WriteFileCore(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        FatxLayout layout,
        string directoryPath,
        string name,
        Stream? source,
        uint size,
        bool overwrite)
    {
        uint directoryCluster = ResolveDirectory(fileSystem, directoryPath);
        byte[] fat = LoadFat(disk, layout);
        LocatedEntry? existing = FindEntry(disk, layout, fat, directoryCluster, name);
        if (existing is { } conflict)
        {
            if (!overwrite)
            {
                throw new IOException($"A file named '{name}' already exists in that folder.");
            }

            if (conflict.IsDirectory)
            {
                throw new IOException($"A folder named '{name}' already exists in that folder.");
            }

            if (conflict.IsReadOnly)
            {
                throw new IOException($"The file '{name}' is read-only.");
            }

            FreeChain(fat, layout, conflict.StartCluster);
            MarkSlotDeleted(disk, conflict.Slot);
        }

        uint clusterBytes = layout.ClusterSectors * 512;
        ulong needed = size == 0
            ? 0
            : (((ulong)size + clusterBytes - 1) / clusterBytes);
        if (needed > layout.MaxCluster)
        {
            throw new IOException("The FATX volume does not have enough free space.");
        }

        var clusters = new List<uint>((int)needed);
        uint searchFrom = 2;
        for (ulong i = 0; i < needed; i++)
        {
            uint cluster = FindFreeCluster(layout, fat, ref searchFrom);
            if (cluster == 0)
            {
                throw new IOException("The FATX volume does not have enough free space.");
            }

            clusters.Add(cluster);
            SetFatEntry(fat, cluster, EndMarker(layout), layout.Wide);
        }

        for (int i = 0; i < clusters.Count; i++)
        {
            uint next = i + 1 < clusters.Count
                ? clusters[i + 1]
                : EndMarker(layout);
            SetFatEntry(fat, clusters[i], next, layout.Wide);
        }

        if (clusters.Count > 0)
        {
            if (source is null)
            {
                throw new InvalidOperationException("A non-empty file needs a source stream.");
            }

            byte[] buffer = new byte[clusterBytes];
            ulong remaining = size;
            for (int i = 0; i < clusters.Count; i++)
            {
                int wanted = (int)Math.Min(remaining, clusterBytes);
                source.ReadExactly(buffer, 0, wanted);
                if (wanted < clusterBytes)
                {
                    Array.Clear(buffer, wanted, (int)clusterBytes - wanted);
                }

                uint baseLba = layout.DataStartLba + ((clusters[i] - 1) * layout.ClusterSectors);
                for (uint sector = 0; sector < layout.ClusterSectors; sector++)
                {
                    disk.WriteSector(baseLba + sector, buffer.AsSpan((int)(sector * 512), 512));
                }

                remaining -= (uint)wanted;
            }
        }

        DirectorySlot slot = FindDirectorySlot(disk, layout, fat, directoryCluster);
        WriteEntry(
            disk,
            layout,
            slot,
            name,
            attributes: 0,
            clusters.Count > 0 ? clusters[0] : 0,
            size);
        StoreFat(disk, layout, fat);
    }

    private static void CreateDirectoryCore(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        FatxLayout layout,
        string directoryPath,
        string name)
    {
        uint parentCluster = ResolveDirectory(fileSystem, directoryPath);
        byte[] fat = LoadFat(disk, layout);
        if (FindEntry(disk, layout, fat, parentCluster, name) is not null)
        {
            throw new IOException($"An entry named '{name}' already exists in that folder.");
        }

        uint search = 2;
        uint cluster = FindFreeCluster(layout, fat, ref search);
        if (cluster == 0)
        {
            throw new IOException("The FATX volume does not have enough free space.");
        }

        SetFatEntry(fat, cluster, EndMarker(layout), layout.Wide);
        ZeroCluster(disk, layout, cluster);
        DirectorySlot slot = FindDirectorySlot(disk, layout, fat, parentCluster);
        WriteEntry(disk, layout, slot, name, attributes: 0x10, cluster, 0);
        StoreFat(disk, layout, fat);
    }

    private static void RenameCore(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        FatxLayout layout,
        string directoryPath,
        string oldName,
        string newName)
    {
        uint directoryCluster = ResolveDirectory(fileSystem, directoryPath);
        byte[] fat = LoadFat(disk, layout);
        LocatedEntry entry = FindEntry(disk, layout, fat, directoryCluster, oldName)
            ?? throw new FileNotFoundException($"'{oldName}' was not found on the card.");
        if (entry.IsReadOnly)
        {
            throw new IOException($"The entry '{oldName}' is read-only.");
        }

        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            return;
        }

        LocatedEntry? conflict = FindEntry(disk, layout, fat, directoryCluster, newName);
        if (conflict is { } other && other.Slot != entry.Slot)
        {
            throw new IOException($"An entry named '{newName}' already exists in that folder.");
        }

        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(entry.Slot.Lba, sector);
        Span<byte> raw = sector.Slice(entry.Slot.Offset, EntrySize);
        raw.Slice(2, MaxNameLength).Clear();
        raw[0] = (byte)newName.Length;
        Encoding.ASCII.GetBytes(newName).CopyTo(raw[2..]);
        disk.WriteSector(entry.Slot.Lba, sector);
    }

    private static void DeleteCore(
        IDiskImage disk,
        FatxFileSystem fileSystem,
        FatxLayout layout,
        string directoryPath,
        string name,
        bool recursive)
    {
        uint directoryCluster = ResolveDirectory(fileSystem, directoryPath);
        byte[] fat = LoadFat(disk, layout);
        LocatedEntry entry = FindEntry(disk, layout, fat, directoryCluster, name)
            ?? throw new FileNotFoundException($"'{name}' was not found on the card.");
        if (entry.IsReadOnly)
        {
            throw new IOException($"The entry '{name}' is read-only.");
        }

        if (entry.IsDirectory)
        {
            List<LocatedEntry> children = ReadEntries(disk, layout, fat, entry.StartCluster);
            if (children.Count > 0 && !recursive)
            {
                throw new IOException("The folder is not empty. Delete its contents first.");
            }

            if (recursive)
            {
                FreeDirectory(disk, layout, fat, entry.StartCluster);
            }
            else
            {
                FreeChain(fat, layout, entry.StartCluster);
            }
        }
        else
        {
            FreeChain(fat, layout, entry.StartCluster);
        }

        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(entry.Slot.Lba, sector);
        Span<byte> raw = sector.Slice(entry.Slot.Offset, EntrySize);
        raw.Clear();
        raw[0] = (byte)DeletedEntry;
        disk.WriteSector(entry.Slot.Lba, sector);
        StoreFat(disk, layout, fat);
    }

    private static void FreeDirectory(
        IDiskImage disk,
        FatxLayout layout,
        byte[] fat,
        uint startCluster)
    {
        var pending = new Stack<(uint Cluster, int Depth)>();
        pending.Push((startCluster, 0));
        while (pending.Count > 0)
        {
            (uint cluster, int depth) = pending.Pop();
            if (depth > MaxDirectoryDepth)
            {
                throw new InvalidDataException("Directory nesting is too deep to delete safely.");
            }

            if (cluster == 0)
            {
                continue;
            }

            foreach (LocatedEntry child in ReadEntries(disk, layout, fat, cluster))
            {
                if (child.IsReadOnly)
                {
                    throw new IOException($"The entry '{child.Name}' is read-only.");
                }

                if (child.IsDirectory)
                {
                    pending.Push((child.StartCluster, depth + 1));
                }
                else
                {
                    FreeChain(fat, layout, child.StartCluster);
                }
            }

            FreeChain(fat, layout, cluster);
        }
    }

    private static void FreeChain(byte[] fat, FatxLayout layout, uint startCluster)
    {
        uint cluster = startCluster;
        uint guard = layout.MaxCluster;
        while (cluster != 0 && cluster < EndMarker(layout))
        {
            if (guard == 0)
            {
                throw new InvalidDataException("FAT chain loops.");
            }

            guard--;
            if (cluster > layout.MaxCluster)
            {
                throw new InvalidDataException($"FAT chain leaves the card at cluster {cluster}.");
            }

            uint next = GetFatEntry(fat, cluster, layout.Wide);
            SetFatEntry(fat, cluster, 0, layout.Wide);
            cluster = next;
        }
    }

    private static List<LocatedEntry> ReadEntries(
        IDiskImage disk,
        FatxLayout layout,
        byte[] fat,
        uint startCluster)
    {
        var entries = new List<LocatedEntry>();
        uint cluster = startCluster;
        uint guard = layout.MaxCluster;
        Span<byte> data = stackalloc byte[512];
        while (cluster != 0 && cluster < EndMarker(layout))
        {
            if (guard == 0)
            {
                throw new InvalidDataException("Directory chain loops.");
            }

            guard--;
            if (cluster > layout.MaxCluster)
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
                    if (data[offset] == EndEntry)
                    {
                        return entries;
                    }

                    if (TryParseEntry(
                            data.Slice(offset, EntrySize),
                            layout,
                            out string name,
                            out byte attributes,
                            out uint start))
                    {
                        entries.Add(new LocatedEntry(
                            new DirectorySlot(baseLba + sector, offset, false),
                            name,
                            attributes,
                            start));
                    }
                }
            }

            cluster = GetFatEntry(fat, cluster, layout.Wide);
        }

        return entries;
    }

    private static LocatedEntry? FindEntry(
        IDiskImage disk,
        FatxLayout layout,
        byte[] fat,
        uint directoryCluster,
        string name)
    {
        foreach (LocatedEntry entry in ReadEntries(disk, layout, fat, directoryCluster))
        {
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private static bool TryParseEntry(
        ReadOnlySpan<byte> raw,
        FatxLayout layout,
        out string name,
        out byte attributes,
        out uint startCluster)
    {
        name = string.Empty;
        attributes = 0;
        startCluster = 0;

        byte length = raw[0];
        if (length == 0 || length == DeletedEntry || length > MaxNameLength)
        {
            return false;
        }

        byte attrs = raw[1];
        if ((attrs & ~0x37u) != 0)
        {
            return false;
        }

        for (int i = 0; i < length; i++)
        {
            byte c = raw[2 + i];
            if (c is < 32 or > 126)
            {
                return false;
            }
        }

        uint start = BinaryPrimitives.ReadUInt32LittleEndian(raw[44..]);
        uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(raw[48..]);
        if (start > layout.MaxCluster || entrySize > 2_000_000_000u)
        {
            return false;
        }

        name = Encoding.ASCII.GetString(raw.Slice(2, length));
        attributes = attrs;
        startCluster = start;
        return true;
    }

    private static uint ResolveDirectory(FatxFileSystem fileSystem, string directoryPath)
    {
        if (string.Equals(directoryPath, "\\", StringComparison.Ordinal))
        {
            return 1;
        }

        uint cluster = 1;
        string currentPath = "\\";
        string[] parts = directoryPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (string part in parts)
        {
            IReadOnlyList<FatxFileSystem.Entry> entries = fileSystem.ListDirectory(currentPath);
            FatxFileSystem.Entry? directory = null;
            foreach (FatxFileSystem.Entry entry in entries)
            {
                if (entry.IsDirectory
                    && string.Equals(entry.Name, part, StringComparison.OrdinalIgnoreCase))
                {
                    directory = entry;
                    break;
                }
            }

            string childPath = string.Equals(currentPath, "\\", StringComparison.Ordinal)
                ? "\\" + part
                : currentPath + "\\" + part;
            if (directory is not { } found)
            {
                throw new DirectoryNotFoundException($"Directory '{directoryPath}' was not found.");
            }

            if (found.IsReadOnly)
            {
                throw new IOException($"The folder '{childPath}' is read-only.");
            }

            cluster = found.StartCluster;
            currentPath = childPath;
        }

        return cluster;
    }

    private static void MarkSlotDeleted(IDiskImage disk, DirectorySlot slot)
    {
        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(slot.Lba, sector);
        Span<byte> raw = sector.Slice(slot.Offset, EntrySize);
        raw.Clear();
        raw[0] = (byte)DeletedEntry;
        disk.WriteSector(slot.Lba, sector);
    }

    private static uint FindFreeCluster(FatxLayout layout, byte[] fat, ref uint searchFrom)
    {
        for (uint cluster = searchFrom; cluster <= layout.MaxCluster; cluster++)
        {
            if (GetFatEntry(fat, cluster, layout.Wide) != FreeEntry)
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
        IDiskImage disk,
        FatxLayout layout,
        byte[] fat,
        uint startCluster)
    {
        uint cluster = startCluster;
        uint previous = 0;
        uint guard = layout.MaxCluster;
        Span<byte> data = stackalloc byte[512];
        while (cluster != 0 && cluster < EndMarker(layout))
        {
            if (guard == 0)
            {
                throw new InvalidDataException("Directory chain loops.");
            }

            guard--;
            if (cluster > layout.MaxCluster)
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
            cluster = GetFatEntry(fat, cluster, layout.Wide);
        }

        // The directory is full (no free slot and no end marker). Link a new
        // zeroed cluster so the entry has room; the reader follows the chain.
        uint search = 2;
        uint newCluster = FindFreeCluster(layout, fat, ref search);
        if (newCluster == 0)
        {
            throw new IOException("The memory card does not have enough free space for another file entry.");
        }

        SetFatEntry(fat, newCluster, EndMarker(layout), layout.Wide);
        if (previous != 0)
        {
            SetFatEntry(fat, previous, newCluster, layout.Wide);
        }

        ZeroCluster(disk, layout, newCluster);
        return new DirectorySlot(
            layout.DataStartLba + ((newCluster - 1) * layout.ClusterSectors),
            0,
            false);
    }

    private static void WriteEntry(
        IDiskImage disk,
        FatxLayout layout,
        DirectorySlot slot,
        string name,
        byte attributes,
        uint startCluster,
        uint size)
    {
        Span<byte> sector = stackalloc byte[512];
        disk.ReadSector(slot.Lba, sector);
        Span<byte> entry = sector.Slice(slot.Offset, EntrySize);
        entry.Clear();
        entry[0] = (byte)name.Length;
        entry[1] = attributes;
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

    internal static string ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new IOException("The name is empty.");
        }

        if (name.Length > MaxNameLength)
        {
            throw new IOException($"The name is longer than {MaxNameLength} characters.");
        }

        foreach (char c in name)
        {
            if (c is < ' ' or > '~' || c is '\\' or '/')
            {
                throw new IOException("The name contains characters FATX cannot store.");
            }
        }

        return name;
    }

    internal static string NormalizeDirectory(string path)
    {
        string[] parts = path.Split(
            ['/', '\\'],
            StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? "\\" : "\\" + string.Join('\\', parts);
    }

    private static void ZeroCluster(IDiskImage disk, FatxLayout layout, uint cluster)
    {
        uint baseLba = layout.DataStartLba + ((cluster - 1) * layout.ClusterSectors);
        Span<byte> zero = stackalloc byte[512];
        zero.Clear();
        for (uint sector = 0; sector < layout.ClusterSectors; sector++)
        {
            disk.WriteSector(baseLba + sector, zero);
        }
    }

    private static byte[] LoadFat(IDiskImage disk, FatxLayout layout)
    {
        uint fatStart = layout.BaseLba + SuperblockSectors;
        uint fatSectors = layout.DataStartLba - fatStart;
        byte[] fat = new byte[fatSectors * 512];
        for (uint sector = 0; sector < fatSectors; sector++)
        {
            disk.ReadSector(fatStart + sector, fat.AsSpan((int)(sector * 512), 512));
        }

        return fat;
    }

    private static void StoreFat(IDiskImage disk, FatxLayout layout, byte[] fat)
    {
        uint fatStart = layout.BaseLba + SuperblockSectors;
        uint fatSectors = layout.DataStartLba - fatStart;
        for (uint sector = 0; sector < fatSectors; sector++)
        {
            disk.WriteSector(fatStart + sector, fat.AsSpan((int)(sector * 512), 512));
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
        IReadOnlyList<FatxFileSystem.Entry> entries = card.ListDirectory(directoryPath);
        FatxFileSystem.Entry? entry = entries
            .Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(item => (FatxFileSystem.Entry?)item)
            .FirstOrDefault();
        if (entry is not { } found || found.IsDirectory || found.Size != size)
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

    private static void VerifyDirectory(string imagePath, string directoryPath, string name)
    {
        using MemoryCardImage card = MemoryCardImage.Open(imagePath);
        bool exists = card.ListDirectory(directoryPath).Any(item =>
            item.IsDirectory && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            throw new InvalidDataException("The folder did not verify on the card.");
        }
    }

    private static void VerifyRenamed(
        string imagePath,
        string directoryPath,
        string oldName,
        string newName)
    {
        using MemoryCardImage card = MemoryCardImage.Open(imagePath);
        IReadOnlyList<FatxFileSystem.Entry> entries = card.ListDirectory(directoryPath);
        if (!entries.Any(item => string.Equals(item.Name, newName, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The renamed entry did not verify on the card.");
        }

        if (!string.Equals(oldName, newName, StringComparison.Ordinal)
            && entries.Any(item => string.Equals(item.Name, oldName, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The old entry name is still on the card.");
        }
    }

    private static void VerifyDeleted(string imagePath, string directoryPath, string name)
    {
        using MemoryCardImage card = MemoryCardImage.Open(imagePath);
        bool exists = card.ListDirectory(directoryPath).Any(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            throw new InvalidDataException("The entry is still on the card.");
        }
    }

    private static uint EndMarker(FatxLayout layout)
    {
        return layout.Wide ? 0xFFFFFFFFu : 0xFFFFu;
    }

    private static uint GetFatEntry(byte[] fat, uint cluster, bool wide)
    {
        uint offset = cluster * (wide ? 4u : 2u);
        return wide
            ? BinaryPrimitives.ReadUInt32LittleEndian(fat.AsSpan((int)offset, 4))
            : BinaryPrimitives.ReadUInt16LittleEndian(fat.AsSpan((int)offset, 2));
    }

    private static void SetFatEntry(byte[] fat, uint cluster, uint value, bool wide)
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

    private readonly record struct LocatedEntry(
        DirectorySlot Slot,
        string Name,
        byte Attributes,
        uint StartCluster)
    {
        public bool IsDirectory => (Attributes & 0x10) != 0;

        public bool IsReadOnly => (Attributes & 0x01) != 0;
    }
}
