using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// Size and count guards applied before importing files or folders into an Xbox
/// hard-disk partition. The defaults match FATX's 32-bit file-size field and
/// keep a single bulk install bounded.
/// </summary>
public sealed record XboxHddLimits
{
    /// <summary>Largest single file that may be imported, in bytes.</summary>
    public const long DefaultMaxFileBytes = uint.MaxValue;

    /// <summary>Largest total size of one folder import, in bytes.</summary>
    public const long DefaultMaxFolderBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>Largest number of files in one folder import.</summary>
    public const int DefaultMaxFolderFiles = 10_000;

    /// <summary>Creates a custom set of import guards.</summary>
    /// <param name="maxFileBytes">Largest single file in bytes.</param>
    /// <param name="maxFolderBytes">Largest total size of one folder import in bytes.</param>
    /// <param name="maxFolderFiles">Largest number of files in one folder import.</param>
    public XboxHddLimits(long maxFileBytes, long maxFolderBytes, int maxFolderFiles)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFolderBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFolderFiles);
        MaxFileBytes = maxFileBytes;
        MaxFolderBytes = maxFolderBytes;
        MaxFolderFiles = maxFolderFiles;
    }

    /// <summary>Gets the default import guards.</summary>
    public static XboxHddLimits Default { get; } = new(
        DefaultMaxFileBytes,
        DefaultMaxFolderBytes,
        DefaultMaxFolderFiles);

    /// <summary>Gets the largest single file in bytes.</summary>
    public long MaxFileBytes { get; }

    /// <summary>Gets the largest total size of one folder import in bytes.</summary>
    public long MaxFolderBytes { get; }

    /// <summary>Gets the largest number of files in one folder import.</summary>
    public int MaxFolderFiles { get; }
}

/// <summary>
/// Transactional editor for original Xbox hard-disk images. Every operation
/// copies the image to a temporary file, edits the copy, validates the affected
/// partition's FATX tree, verifies the requested change and only then commits
/// it over the original while keeping the previous image as a <c>.bak</c>
/// sidecar. A failed or interrupted edit leaves the original image untouched.
/// The image must not be mounted by a running core while an edit runs.
/// </summary>
public static partial class XboxHddWriter
{
    private const int MaxImportFolderDepth = 28;

    internal static string ValidateImportName(string name)
    {
        return MemoryCardWriter.ValidateName(name);
    }

    /// <summary>Gets the backup path used for a hard-disk image.</summary>
    /// <param name="imagePath">Hard-disk image path.</param>
    /// <returns>The sidecar path holding the previous image.</returns>
    public static string BackupPath(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return imagePath + ".bak";
    }

    /// <summary>Returns true when an edit backup exists for a hard-disk image.</summary>
    /// <param name="imagePath">Hard-disk image path.</param>
    public static bool HasBackup(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return File.Exists(BackupPath(imagePath));
    }

    /// <summary>Copies one host file into a folder on a hard-disk partition.</summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">Drive letter without a colon, such as <c>E</c>.</param>
    /// <param name="directoryPath">FATX directory, <c>\</c> for the partition root.</param>
    /// <param name="sourcePath">Host file to import.</param>
    /// <param name="overwrite">True to replace an existing file with the same name.</param>
    /// <param name="limits">Optional import size guards; defaults to <see cref="XboxHddLimits.Default"/>.</param>
    public static void ImportFile(
        string imagePath,
        string partitionLetter,
        string directoryPath,
        string sourcePath,
        bool overwrite = false,
        XboxHddLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        MemoryCardWriter.EnsureImportSource(sourcePath);
        limits ??= XboxHddLimits.Default;
        string name = MemoryCardWriter.ValidateName(Path.GetFileName(sourcePath));
        string directory = MemoryCardWriter.NormalizeDirectory(directoryPath);
        long size = new FileInfo(sourcePath).Length;
        if (size > limits.MaxFileBytes || size > uint.MaxValue)
        {
            throw new IOException(
                $"The file is larger than the {FormatBytes(limits.MaxFileBytes)} import limit.");
        }

        Mutate(
            imagePath,
            partitionLetter,
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                MemoryCardWriter.Import(image.Disk, volume, directory, sourcePath, overwrite);
            },
            (image, partition) => VerifyFile(
                image,
                partition,
                directory,
                name,
                sourcePath,
                (uint)size));
    }

    /// <summary>
    /// Copies the files and subfolders of one host folder into a FATX folder on
    /// a hard-disk partition. The host folder's contents land directly in
    /// <paramref name="directoryPath"/>; its own name is not added.
    /// </summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">Drive letter without a colon, such as <c>E</c>.</param>
    /// <param name="directoryPath">Destination FATX directory, <c>\</c> for the partition root.</param>
    /// <param name="sourceFolderPath">Host folder whose contents are imported.</param>
    /// <param name="overwrite">True to replace existing files with the same names.</param>
    /// <param name="limits">Optional import size guards; defaults to <see cref="XboxHddLimits.Default"/>.</param>
    public static void ImportFolder(
        string imagePath,
        string partitionLetter,
        string directoryPath,
        string sourceFolderPath,
        bool overwrite = false,
        XboxHddLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        if (!Directory.Exists(sourceFolderPath))
        {
            throw new DirectoryNotFoundException("The folder to import was not found.");
        }

        limits ??= XboxHddLimits.Default;
        string directory = MemoryCardWriter.NormalizeDirectory(directoryPath);
        MeasureFolder(sourceFolderPath, limits);

        Mutate(
            imagePath,
            partitionLetter,
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                ImportFolderContents(
                    image.Disk,
                    volume,
                    directory,
                    sourceFolderPath,
                    overwrite);
            },
            (image, partition) => VerifyFolder(
                image.OpenVolume(partition),
                directory,
                sourceFolderPath));
    }

    /// <summary>Creates an empty folder on a hard-disk partition.</summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">Drive letter without a colon.</param>
    /// <param name="directoryPath">Parent FATX directory, <c>\</c> for the root.</param>
    /// <param name="name">New folder name.</param>
    public static void CreateDirectory(
        string imagePath,
        string partitionLetter,
        string directoryPath,
        string name)
    {
        string folder = MemoryCardWriter.ValidateName(name);
        string directory = MemoryCardWriter.NormalizeDirectory(directoryPath);
        Mutate(
            imagePath,
            partitionLetter,
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                MemoryCardWriter.CreateDirectory(image.Disk, volume, directory, folder);
            },
            (image, partition) => VerifyDirectory(image.OpenVolume(partition), directory, folder));
    }

    /// <summary>Renames one file or folder on a hard-disk partition.</summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">Drive letter without a colon.</param>
    /// <param name="directoryPath">Directory holding the entry.</param>
    /// <param name="oldName">Current name.</param>
    /// <param name="newName">New name.</param>
    public static void Rename(
        string imagePath,
        string partitionLetter,
        string directoryPath,
        string oldName,
        string newName)
    {
        string current = MemoryCardWriter.ValidateName(oldName);
        string replacement = MemoryCardWriter.ValidateName(newName);
        string directory = MemoryCardWriter.NormalizeDirectory(directoryPath);
        Mutate(
            imagePath,
            partitionLetter,
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                MemoryCardWriter.Rename(image.Disk, volume, directory, current, replacement);
            },
            (image, partition) => VerifyRenamed(
                image.OpenVolume(partition),
                directory,
                current,
                replacement));
    }

    /// <summary>Deletes one file or folder on a hard-disk partition.</summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">Drive letter without a colon.</param>
    /// <param name="directoryPath">Directory holding the entry.</param>
    /// <param name="name">Entry to delete.</param>
    /// <param name="recursive">True to delete a folder's contents too.</param>
    public static void Delete(
        string imagePath,
        string partitionLetter,
        string directoryPath,
        string name,
        bool recursive)
    {
        string entryName = MemoryCardWriter.ValidateName(name);
        string directory = MemoryCardWriter.NormalizeDirectory(directoryPath);
        Mutate(
            imagePath,
            partitionLetter,
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                MemoryCardWriter.Delete(
                    image.Disk,
                    volume,
                    directory,
                    entryName,
                    recursive);
            },
            (image, partition) => VerifyDeleted(image.OpenVolume(partition), directory, entryName));
    }

    /// <summary>
    /// Formats one of the X, Y or Z game-cache partitions as an empty FATX
    /// volume, removing every cached file on it.
    /// </summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">One of <c>X</c>, <c>Y</c> or <c>Z</c>.</param>
    public static void ClearCachePartition(string imagePath, string partitionLetter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionLetter);
        string letter = partitionLetter.Trim().TrimEnd(':').ToUpperInvariant();
        if (letter is not ("X" or "Y" or "Z"))
        {
            throw new InvalidOperationException(
                "Only the X, Y and Z game-cache partitions can be cleared.");
        }

        Mutate(
            imagePath,
            letter,
            (image, partition) =>
                MemoryCardWriter.Format(image.Disk, partition.StartLba, partition.SectorCount),
            (image, partition) =>
            {
                FatxFileSystem volume = image.OpenVolume(partition);
                if (volume.ListDirectory("\\").Count != 0)
                {
                    throw new InvalidDataException(
                        $"The {partition.DriveLabel} cache partition is not empty after formatting.");
                }
            });
    }

    /// <summary>Exports one file from a hard-disk partition to the host.</summary>
    /// <param name="imagePath">Raw or qcow2 hard-disk image.</param>
    /// <param name="partitionLetter">Drive letter without a colon.</param>
    /// <param name="path">FATX path of the file.</param>
    /// <param name="destinationPath">Host destination path.</param>
    public static void ExportFile(
        string imagePath,
        string partitionLetter,
        string path,
        string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionLetter);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        using XboxHddImage image = XboxHddImage.Open(imagePath);
        XboxHddPartition partition = RequirePartition(image, partitionLetter);
        image.ExportFile(partition, path, destinationPath);
    }

    /// <summary>
    /// Replaces a hard-disk image with its <c>.bak</c> backup. The backup is
    /// copied to a temporary file, validated (partition table and every
    /// formatted FATX tree) and moved over the live image. The backup itself is
    /// kept so a restore can be repeated; a failed restore leaves the live
    /// image untouched.
    /// </summary>
    /// <param name="imagePath">Hard-disk image to restore.</param>
    /// <exception cref="FileNotFoundException">No backup exists for the image.</exception>
    /// <exception cref="InvalidDataException">The backup is not a valid Xbox hard-disk image.</exception>
    public static void Restore(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        string backup = BackupPath(imagePath);
        if (!File.Exists(backup))
        {
            throw new FileNotFoundException("No backup exists for this hard-disk image.", backup);
        }

        EnsureWritableImagePath(imagePath);
        string temporary = imagePath + ".xgrid-hdd-restore-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ImageFileCopier.Copy(backup, temporary);
            using (XboxHddImage verify = XboxHddImage.Open(temporary))
            {
                verify.ValidateFormattedPartitions();
            }

            File.Move(temporary, imagePath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    internal static void Mutate(
        string imagePath,
        string partitionLetter,
        Action<XboxHddImage, XboxHddPartition> mutate,
        Action<XboxHddImage, XboxHddPartition> verify)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionLetter);
        EnsureWritableImagePath(imagePath);

        string temporary = imagePath + ".xgrid-hdd-edit-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ImageFileCopier.Copy(imagePath, temporary);
            using (XboxHddImage image = XboxHddImage.Open(temporary, writable: true))
            {
                XboxHddPartition partition = RequirePartition(image, partitionLetter);
                mutate(image, partition);
            }

            using (XboxHddImage verifyImage = XboxHddImage.Open(temporary))
            {
                XboxHddPartition partition = RequirePartition(verifyImage, partitionLetter);
                verifyImage.ValidatePartition(partition);
                verify(verifyImage, partition);
            }

            CommitWithBackup(temporary, imagePath);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void CommitWithBackup(string temporaryPath, string imagePath)
    {
        string backup = BackupPath(imagePath);
        try
        {
            File.Replace(temporaryPath, imagePath, backup, ignoreMetadataErrors: true);
            return;
        }
        catch (PlatformNotSupportedException)
        {
            // Fall through to the portable copy-then-rename commit.
        }
        catch (NotSupportedException)
        {
            // Fall through to the portable copy-then-rename commit.
        }

        string backupTemporary = backup + ".xgrid-backup-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ImageFileCopier.Copy(imagePath, backupTemporary);
            File.Move(backupTemporary, backup, overwrite: true);
        }
        catch
        {
            TryDelete(backupTemporary);
            throw;
        }

        File.Move(temporaryPath, imagePath, overwrite: true);
    }

    private static void EnsureWritableImagePath(string imagePath)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("The hard-disk image was not found.", imagePath);
        }

        FileAttributes attributes = File.GetAttributes(imagePath);
        if (attributes.HasFlag(FileAttributes.Directory))
        {
            throw new IOException("The hard-disk image path is a directory.");
        }

        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            throw new IOException("The hard-disk image is read-only.");
        }
    }

    private static XboxHddPartition RequirePartition(XboxHddImage image, string partitionLetter)
    {
        string letter = partitionLetter.Trim().TrimEnd(':').ToUpperInvariant();
        XboxHddPartition partition = image.FindPartition(letter)
            ?? throw new InvalidDataException(
                $"The hard-disk image has no {letter}: partition.");
        return partition;
    }

    private static void VerifyFile(
        XboxHddImage image,
        XboxHddPartition partition,
        string directoryPath,
        string name,
        string sourcePath,
        uint size)
    {
        FatxFileSystem volume = image.OpenVolume(partition);
        string path = CombinePath(directoryPath, name);
        FatxFileSystem.Entry entry = volume.GetFileEntry(path);
        if (entry.IsDirectory || entry.Size != size)
        {
            throw new InvalidDataException("The imported file did not verify on the hard disk.");
        }

        using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        var comparing = new ComparingStream(source);
        volume.CopyFileTo(entry, comparing);
        comparing.EnsureComplete(size);
    }

    private static void VerifyDirectory(
        FatxFileSystem volume,
        string directoryPath,
        string name)
    {
        FatxFileSystem.Entry? entry = FindEntry(volume, directoryPath, name);
        if (entry is not { IsDirectory: true })
        {
            throw new InvalidDataException("The folder did not verify on the hard disk.");
        }
    }

    private static void VerifyRenamed(
        FatxFileSystem volume,
        string directoryPath,
        string oldName,
        string newName)
    {
        IReadOnlyList<FatxFileSystem.Entry> entries = volume.ListDirectory(directoryPath);
        if (!entries.Any(entry => string.Equals(entry.Name, newName, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The renamed entry did not verify on the hard disk.");
        }

        if (!string.Equals(oldName, newName, StringComparison.Ordinal)
            && entries.Any(entry => string.Equals(entry.Name, oldName, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The old entry name is still on the hard disk.");
        }
    }

    private static void VerifyDeleted(
        FatxFileSystem volume,
        string directoryPath,
        string name)
    {
        bool exists = volume.ListDirectory(directoryPath).Any(entry =>
            string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            throw new InvalidDataException("The entry is still on the hard disk.");
        }
    }

    private static void VerifyFolder(
        FatxFileSystem volume,
        string directoryPath,
        string hostPath)
    {
        var directory = new DirectoryInfo(hostPath);
        foreach (FileSystemInfo hostEntry in directory.EnumerateFileSystemInfos())
        {
            if (hostEntry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException(
                    "Symbolic links and junctions cannot be imported into a hard-disk image.");
            }

            string name = MemoryCardWriter.ValidateName(hostEntry.Name);
            FatxFileSystem.Entry? entry = FindEntry(volume, directoryPath, name);
            if (entry is not { } found)
            {
                throw new InvalidDataException(
                    $"The imported entry '{name}' did not verify on the hard disk.");
            }

            string fatxPath = CombinePath(directoryPath, name);
            if (hostEntry is DirectoryInfo subdirectory)
            {
                if (!found.IsDirectory)
                {
                    throw new InvalidDataException(
                        $"The imported folder '{name}' did not verify as a folder.");
                }

                VerifyFolder(volume, fatxPath, subdirectory.FullName);
            }
            else if (hostEntry is FileInfo file)
            {
                if (found.IsDirectory || found.Size != (uint)file.Length)
                {
                    throw new InvalidDataException(
                        $"The imported file '{name}' did not verify on the hard disk.");
                }

                using var source = new FileStream(
                    file.FullName,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                var comparing = new ComparingStream(source);
                volume.CopyFileTo(found, comparing);
                comparing.EnsureComplete((uint)file.Length);
            }
        }
    }

    private static FatxFileSystem.Entry? FindEntry(
        FatxFileSystem volume,
        string directoryPath,
        string name)
    {
        foreach (FatxFileSystem.Entry entry in volume.ListDirectory(directoryPath))
        {
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private static void MeasureFolder(string rootPath, XboxHddLimits limits)
    {
        long totalBytes = 0;
        int fileCount = 0;
        var pending = new Stack<(DirectoryInfo Directory, int Depth)>();
        pending.Push((new DirectoryInfo(rootPath), 0));
        while (pending.Count > 0)
        {
            (DirectoryInfo directory, int depth) = pending.Pop();
            if (depth > MaxImportFolderDepth)
            {
                throw new IOException("The folder is nested too deeply for FATX.");
            }

            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException(
                        "Symbolic links and junctions cannot be imported into a hard-disk image.");
                }

                if (entry is DirectoryInfo subdirectory)
                {
                    MemoryCardWriter.ValidateName(subdirectory.Name);
                    pending.Push((subdirectory, depth + 1));
                }
                else if (entry is FileInfo file)
                {
                    MemoryCardWriter.ValidateName(file.Name);
                    if (file.Length > limits.MaxFileBytes)
                    {
                        throw new IOException(
                            $"The file '{file.Name}' is larger than the {FormatBytes(limits.MaxFileBytes)} import limit.");
                    }

                    fileCount++;
                    if (fileCount > limits.MaxFolderFiles)
                    {
                        throw new IOException(
                            $"The folder has more than {limits.MaxFolderFiles:N0} files.");
                    }

                    totalBytes += file.Length;
                    if (totalBytes > limits.MaxFolderBytes)
                    {
                        throw new IOException(
                            $"The folder is larger than the {FormatBytes(limits.MaxFolderBytes)} import limit.");
                    }
                }
            }
        }
    }

    private static void ImportFolderContents(
        IDiskImage disk,
        FatxFileSystem volume,
        string directoryPath,
        string hostPath,
        bool overwrite)
    {
        var directory = new DirectoryInfo(hostPath);
        FileSystemInfo[] entries = directory
            .EnumerateFileSystemInfos()
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (FileSystemInfo hostEntry in entries)
        {
            if (hostEntry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException(
                    "Symbolic links and junctions cannot be imported into a hard-disk image.");
            }

            string name = MemoryCardWriter.ValidateName(hostEntry.Name);
            if (hostEntry is DirectoryInfo subdirectory)
            {
                FatxFileSystem.Entry? existing = FindEntry(volume, directoryPath, name);
                if (existing is { } found)
                {
                    if (!found.IsDirectory)
                    {
                        throw new IOException(
                            $"A file named '{name}' already exists in that folder.");
                    }

                    if (found.IsReadOnly)
                    {
                        string path = CombinePath(directoryPath, name);
                        throw new IOException($"The folder '{path}' is read-only.");
                    }
                }
                else
                {
                    MemoryCardWriter.CreateDirectory(disk, volume, directoryPath, name);
                }

                ImportFolderContents(
                    disk,
                    volume,
                    CombinePath(directoryPath, name),
                    subdirectory.FullName,
                    overwrite);
            }
            else if (hostEntry is FileInfo file)
            {
                MemoryCardWriter.Import(disk, volume, directoryPath, file.FullName, overwrite);
            }
        }
    }

    private static string CombinePath(string directoryPath, string name)
    {
        return string.Equals(directoryPath, "\\", StringComparison.Ordinal)
            ? "\\" + name
            : directoryPath + "\\" + name;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB";
        }

        if (bytes >= 1024L * 1024)
        {
            return (bytes / (1024.0 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }

        if (bytes >= 1024)
        {
            return (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB";
        }

        return bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B";
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file must not hide the original error.
        }
    }

    /// <summary>Compares bytes written by the FATX reader with the host source file.</summary>
    private sealed class ComparingStream(Stream source) : Stream
    {
        private long _total;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _total;

        public override long Position
        {
            get => _total;
            set => throw new NotSupportedException();
        }

        public void EnsureComplete(uint expected)
        {
            if (_total != expected || source.Position != expected)
            {
                throw new InvalidDataException(
                    "The imported file did not read back the expected length.");
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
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
            byte[] expected = new byte[count];
            int read = 0;
            while (read < count)
            {
                int got = source.Read(expected, read, count - read);
                if (got == 0)
                {
                    throw new InvalidDataException(
                        "The imported file is shorter than expected after writing.");
                }

                read += got;
            }

            if (!expected.AsSpan().SequenceEqual(buffer.AsSpan(offset, count)))
            {
                throw new InvalidDataException(
                    "The imported file did not read back correctly.");
            }

            _total += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            byte[] copy = buffer.ToArray();
            Write(copy, 0, copy.Length);
        }
    }
}
