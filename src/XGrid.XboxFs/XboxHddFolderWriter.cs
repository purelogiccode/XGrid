using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace XGrid.XboxFs;

/// <summary>One file or folder in a folder-backed Core2 hard-disk partition.</summary>
/// <param name="Name">Entry name.</param>
/// <param name="IsDirectory">True when the entry is a directory.</param>
/// <param name="Size">File size in bytes, or zero for a directory.</param>
/// <param name="IsReadOnly">True when the host entry is read-only.</param>
public sealed record XboxHddFolderEntry(string Name, bool IsDirectory, long Size, bool IsReadOnly);

/// <summary>
/// Browses and edits the two user-visible partitions of a folder-backed Xbox
/// hard disk such as Core2's <c>xemu/hdd</c>: <c>Partition1</c> (E:) and
/// <c>Partition2</c> (C:). Names are validated as FATX names, case-insensitive
/// lookup matches the emulated console, and file writes and overwrites use
/// staged temporary files verified before replacing the destination with
/// rollback on failure. Callers must stop the core before editing.
/// </summary>
public static class XboxHddFolderWriter
{
    /// <summary>The game-saves and data partition name (E:).</summary>
    public const string GameDataPartition = "Partition1";

    /// <summary>The system-files partition name (C:).</summary>
    public const string SystemPartition = "Partition2";

    private const int MaxDepth = 28;
    private const int BufferSize = 64 * 1024;
    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>Lists one directory of a folder-backed hard disk.</summary>
    /// <param name="hddFolderPath">Folder-backed hard-disk root.</param>
    /// <param name="partitionName"><c>Partition1</c> or <c>Partition2</c>.</param>
    /// <param name="directoryPath">Directory path from the partition root, using backslashes or slashes.</param>
    /// <returns>Entries sorted with directories first, then by name.</returns>
    public static IReadOnlyList<XboxHddFolderEntry> ListDirectory(
        string hddFolderPath,
        string partitionName,
        string directoryPath)
    {
        string root = ResolvePartitionRoot(hddFolderPath, partitionName);
        string? directory = ResolveDirectory(root, directoryPath, allowMissing: true);
        if (directory is null)
        {
            return [];
        }

        var entries = new List<XboxHddFolderEntry>();
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            FileAttributes attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            bool isDirectory = attributes.HasFlag(FileAttributes.Directory);
            long size = isDirectory ? 0 : new FileInfo(path).Length;
            entries.Add(new XboxHddFolderEntry(
                Path.GetFileName(path),
                isDirectory,
                size,
                attributes.HasFlag(FileAttributes.ReadOnly)));
        }

        return entries
            .OrderByDescending(static entry => entry.IsDirectory)
            .ThenBy(static entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Copies a host file into a folder-backed hard-disk directory.</summary>
    /// <param name="hddFolderPath">Folder-backed hard-disk root.</param>
    /// <param name="partitionName"><c>Partition1</c> or <c>Partition2</c>.</param>
    /// <param name="directoryPath">Destination directory from the partition root.</param>
    /// <param name="sourcePath">Host file to copy.</param>
    /// <param name="overwrite">True to replace an existing file with the same name.</param>
    public static void ImportFile(
        string hddFolderPath,
        string partitionName,
        string directoryPath,
        string sourcePath,
        bool overwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        string source = Path.GetFullPath(sourcePath);
        var sourceInfo = new FileInfo(source);
        if (!sourceInfo.Exists)
        {
            throw new FileNotFoundException("The file to import was not found.", source);
        }

        if (sourceInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("Symbolic links and junctions cannot be imported into a hard-disk folder.");
        }

        if (sourceInfo.Length > uint.MaxValue)
        {
            throw new IOException("The file is too large for an Xbox hard disk.");
        }

        string root = ResolvePartitionRoot(hddFolderPath, partitionName);
        EnsurePartitionRoot(root);
        string directory = RequireDirectory(root, directoryPath);
        string name = ValidateName(Path.GetFileName(source));
        XboxHddFolderEntry? existing = FindEntry(directory, name);
        string actualName = name;
        string? existingPath = null;
        if (existing is not null)
        {
            if (existing.IsDirectory)
            {
                throw new IOException($"A folder named '{existing.Name}' already exists in that folder.");
            }

            if (!overwrite)
            {
                throw new IOException($"The file '{existing.Name}' already exists in that folder.");
            }

            if (existing.IsReadOnly)
            {
                throw new IOException($"The file '{existing.Name}' is read-only.");
            }

            actualName = existing.Name;
            existingPath = Path.Combine(directory, actualName);
        }

        string stage = Path.Combine(
            directory,
            ".xgrid-import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            CopySourceToStage(source, stage, out long size, out byte[] hash);
            ApplyStagedFile(
                stage,
                Path.Combine(directory, actualName),
                existingPath,
                size,
                hash);
        }
        finally
        {
            TryDeleteFile(stage);
        }
    }

    /// <summary>Creates a folder in a folder-backed hard-disk directory.</summary>
    /// <param name="hddFolderPath">Folder-backed hard-disk root.</param>
    /// <param name="partitionName"><c>Partition1</c> or <c>Partition2</c>.</param>
    /// <param name="directoryPath">Parent directory from the partition root.</param>
    /// <param name="name">New folder name.</param>
    public static void CreateDirectory(
        string hddFolderPath,
        string partitionName,
        string directoryPath,
        string name)
    {
        string validated = ValidateName(name);
        string root = ResolvePartitionRoot(hddFolderPath, partitionName);
        EnsurePartitionRoot(root);
        string directory = RequireDirectory(root, directoryPath);
        XboxHddFolderEntry? existing = FindEntry(directory, validated);
        if (existing is not null)
        {
            throw new IOException(
                (existing.IsDirectory ? "A folder" : "A file")
                + $" named '{existing.Name}' already exists in that folder.");
        }

        string target = Path.Combine(directory, validated);
        try
        {
            Directory.CreateDirectory(target);
            if (!Directory.Exists(target))
            {
                throw new IOException("The folder could not be created.");
            }
        }
        catch
        {
            if (Directory.Exists(target) && !Directory.EnumerateFileSystemEntries(target).Any())
            {
                try
                {
                    Directory.Delete(target, recursive: false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep the original error.
                }
            }

            throw;
        }
    }

    /// <summary>Renames a file or folder in a folder-backed hard-disk directory.</summary>
    /// <param name="hddFolderPath">Folder-backed hard-disk root.</param>
    /// <param name="partitionName"><c>Partition1</c> or <c>Partition2</c>.</param>
    /// <param name="directoryPath">Parent directory from the partition root.</param>
    /// <param name="oldName">Current entry name.</param>
    /// <param name="newName">New entry name.</param>
    public static void Rename(
        string hddFolderPath,
        string partitionName,
        string directoryPath,
        string oldName,
        string newName)
    {
        string oldValidated = ValidateName(oldName);
        string newValidated = ValidateName(newName);
        string root = ResolvePartitionRoot(hddFolderPath, partitionName);
        string directory = RequireDirectory(root, directoryPath);
        XboxHddFolderEntry entry = FindEntry(directory, oldValidated)
            ?? throw new IOException($"The entry '{oldValidated}' was not found.");
        if (entry.IsReadOnly)
        {
            throw new IOException($"The entry '{entry.Name}' is read-only.");
        }

        string source = Path.Combine(directory, entry.Name);
        if (string.Equals(entry.Name, newValidated, StringComparison.Ordinal))
        {
            return;
        }

        XboxHddFolderEntry? target = FindEntry(directory, newValidated);
        bool caseOnly = target is not null
            && string.Equals(target.Name, entry.Name, StringComparison.OrdinalIgnoreCase);
        if (target is not null && !caseOnly)
        {
            throw new IOException($"An entry named '{target.Name}' already exists in that folder.");
        }

        string destination = Path.Combine(directory, newValidated);
        if (caseOnly)
        {
            string temporary = Path.Combine(directory, ".xgrid-rename-" + Guid.NewGuid().ToString("N") + ".tmp");
            MoveEntry(source, temporary, entry.IsDirectory);
            try
            {
                MoveEntry(temporary, destination, entry.IsDirectory);
            }
            catch
            {
                try
                {
                    if (!Directory.Exists(source) && !File.Exists(source))
                    {
                        MoveEntry(temporary, source, entry.IsDirectory);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep the original rename error.
                }

                throw;
            }

            return;
        }

        MoveEntry(source, destination, entry.IsDirectory);
    }

    /// <summary>Deletes a file or folder from a folder-backed hard-disk directory.</summary>
    /// <param name="hddFolderPath">Folder-backed hard-disk root.</param>
    /// <param name="partitionName"><c>Partition1</c> or <c>Partition2</c>.</param>
    /// <param name="directoryPath">Parent directory from the partition root.</param>
    /// <param name="name">Entry name.</param>
    /// <param name="recursive">True to delete a non-empty folder and its contents.</param>
    public static void Delete(
        string hddFolderPath,
        string partitionName,
        string directoryPath,
        string name,
        bool recursive)
    {
        string validated = ValidateName(name);
        string root = ResolvePartitionRoot(hddFolderPath, partitionName);
        string directory = RequireDirectory(root, directoryPath);
        XboxHddFolderEntry entry = FindEntry(directory, validated)
            ?? throw new IOException($"The entry '{validated}' was not found.");
        if (entry.IsReadOnly)
        {
            throw new IOException($"The entry '{entry.Name}' is read-only.");
        }

        string source = Path.Combine(directory, entry.Name);
        if (entry.IsDirectory
            && !recursive
            && Directory.EnumerateFileSystemEntries(source).Any())
        {
            throw new IOException("The folder is not empty.");
        }

        string temporary = Path.Combine(directory, ".xgrid-delete-" + Guid.NewGuid().ToString("N") + ".tmp");
        MoveEntry(source, temporary, entry.IsDirectory);
        try
        {
            if (entry.IsDirectory)
            {
                Directory.Delete(temporary, recursive: true);
            }
            else
            {
                File.Delete(temporary);
            }
        }
        catch
        {
            try
            {
                if (!Directory.Exists(source) && !File.Exists(source) && (Directory.Exists(temporary) || File.Exists(temporary)))
                {
                    MoveEntry(temporary, source, entry.IsDirectory);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Keep the original delete error.
            }

            throw;
        }
    }

    /// <summary>Exports a file from a folder-backed hard disk to the host.</summary>
    /// <param name="hddFolderPath">Folder-backed hard-disk root.</param>
    /// <param name="partitionName"><c>Partition1</c> or <c>Partition2</c>.</param>
    /// <param name="filePath">File path from the partition root.</param>
    /// <param name="destinationPath">Host destination file path.</param>
    public static void ExportFile(
        string hddFolderPath,
        string partitionName,
        string filePath,
        string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string[] parts = ParsePath(filePath);
        if (parts.Length == 0)
        {
            throw new IOException("Choose a file to export.");
        }

        string fileName = ValidateName(parts[^1]);
        string directoryPath = parts.Length == 1
            ? "\\"
            : "\\" + string.Join('\\', parts[..^1]);
        string root = ResolvePartitionRoot(hddFolderPath, partitionName);
        string directory = RequireDirectory(root, directoryPath);
        XboxHddFolderEntry entry = FindEntry(directory, fileName)
            ?? throw new IOException($"The file '{fileName}' was not found.");
        if (entry.IsDirectory)
        {
            throw new IOException("A folder cannot be exported as a file.");
        }

        string source = Path.Combine(directory, entry.Name);
        string destination = Path.GetFullPath(destinationPath);
        if (SamePath(source, destination))
        {
            throw new IOException("The source and destination files must be different.");
        }

        if (Directory.Exists(destination))
        {
            throw new IOException("A folder already exists at the export destination.");
        }

        string? destinationDirectory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(destinationDirectory) || !Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException("The export destination folder was not found.");
        }

        string stage = Path.Combine(
            destinationDirectory,
            ".xgrid-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            CopySourceToStage(source, stage, out long size, out byte[] hash);
            ApplyStagedFile(
                stage,
                destination,
                File.Exists(destination) ? destination : null,
                size,
                hash);
        }
        finally
        {
            TryDeleteFile(stage);
        }
    }

    private static string ResolvePartitionRoot(string hddFolderPath, string partitionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hddFolderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionName);
        string partition;
        if (string.Equals(partitionName, GameDataPartition, StringComparison.OrdinalIgnoreCase))
        {
            partition = GameDataPartition;
        }
        else if (string.Equals(partitionName, SystemPartition, StringComparison.OrdinalIgnoreCase))
        {
            partition = SystemPartition;
        }
        else
        {
            throw new ArgumentException(
                "Only Partition1 (E:) and Partition2 (C:) can be browsed.",
                nameof(partitionName));
        }

        return Path.Combine(Path.GetFullPath(hddFolderPath), partition);
    }

    private static string[] ParsePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return [];
        }

        string[] parts = path.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        foreach (string part in parts)
        {
            _ = ValidateName(part);
        }

        if (parts.Length > MaxDepth)
        {
            throw new IOException("The folder is nested too deeply for FATX.");
        }

        return parts;
    }

    private static string ValidateName(string name)
    {
        string validated = MemoryCardWriter.ValidateName(name);
        if (validated is "." or "..")
        {
            throw new IOException("The name is reserved.");
        }

        return validated;
    }

    private static string? ResolveDirectory(string root, string directoryPath, bool allowMissing)
    {
        if (!Directory.Exists(root))
        {
            if (allowMissing)
            {
                return null;
            }

            throw new DirectoryNotFoundException("The partition folder was not found.");
        }

        string current = root;
        foreach (string part in ParsePath(directoryPath))
        {
            XboxHddFolderEntry? child = FindEntry(current, part);
            if (child is null || !child.IsDirectory)
            {
                if (allowMissing)
                {
                    return null;
                }

                throw new DirectoryNotFoundException($"The folder '{directoryPath}' was not found.");
            }

            current = Path.Combine(current, child.Name);
        }

        return current;
    }

    private static string RequireDirectory(string root, string directoryPath)
    {
        return ResolveDirectory(root, directoryPath, allowMissing: false)
            ?? throw new DirectoryNotFoundException($"The folder '{directoryPath}' was not found.");
    }

    private static void EnsurePartitionRoot(string root)
    {
        if (!Directory.Exists(root))
        {
            Directory.CreateDirectory(root);
        }
    }

    private static XboxHddFolderEntry? FindEntry(string directory, string name)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            string leaf = Path.GetFileName(path);
            if (!string.Equals(leaf, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FileAttributes attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("Symbolic links and junctions cannot be edited.");
            }

            bool isDirectory = attributes.HasFlag(FileAttributes.Directory);
            long size = isDirectory ? 0 : new FileInfo(path).Length;
            return new XboxHddFolderEntry(
                leaf,
                isDirectory,
                size,
                attributes.HasFlag(FileAttributes.ReadOnly));
        }

        return null;
    }

    private static void CopySourceToStage(
        string sourcePath,
        string stagePath,
        out long size,
        out byte[] hash)
    {
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        using (var input = new FileStream(
                   sourcePath,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.Read,
                   BufferSize,
                   FileOptions.SequentialScan))
        using (var output = new FileStream(
                   stagePath,
                   FileMode.CreateNew,
                   FileAccess.Write,
                   FileShare.None,
                   BufferSize))
        {
            byte[] buffer = new byte[BufferSize];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > uint.MaxValue)
                {
                    throw new IOException("The file is too large for an Xbox hard disk.");
                }

                output.Write(buffer, 0, read);
                hasher.AppendData(buffer, 0, read);
            }
        }

        size = total;
        hash = hasher.GetHashAndReset();
        VerifyFile(stagePath, size, hash);
        try
        {
            File.SetLastWriteTimeUtc(stagePath, File.GetLastWriteTimeUtc(sourcePath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The timestamp is cosmetic; the imported bytes are verified.
        }
    }

    private static void ApplyStagedFile(
        string stagePath,
        string destinationPath,
        string? existingPath,
        long size,
        byte[] hash)
    {
        string? backupPath = null;
        bool placed = false;
        bool success = false;
        try
        {
            if (existingPath is not null)
            {
                string directory = Path.GetDirectoryName(existingPath)
                    ?? throw new IOException("The destination folder was not found.");
                backupPath = Path.Combine(
                    directory,
                    ".xgrid-backup-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.Move(existingPath, backupPath);
            }

            File.Move(stagePath, destinationPath);
            placed = true;
            VerifyFile(destinationPath, size, hash);
            success = true;
            if (backupPath is not null)
            {
                TryDeleteFile(backupPath);
            }
        }
        catch
        {
            try
            {
                if (placed && File.Exists(destinationPath))
                {
                    File.Delete(destinationPath);
                }

                if (backupPath is not null && File.Exists(backupPath) && existingPath is not null)
                {
                    if (File.Exists(existingPath))
                    {
                        File.Delete(existingPath);
                    }

                    File.Move(backupPath, existingPath);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Keep the original error; a surviving backup stays in place.
            }

            throw;
        }
        finally
        {
            TryDeleteFile(stagePath);
            if (success && backupPath is not null)
            {
                TryDeleteFile(backupPath);
            }
        }
    }

    private static void VerifyFile(string path, long size, byte[] hash)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != size)
        {
            throw new InvalidDataException("The written file did not verify on the host.");
        }

        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var stream = new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.Read,
                   BufferSize,
                   FileOptions.SequentialScan))
        {
            byte[] buffer = new byte[BufferSize];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
            }
        }

        if (!hasher.GetHashAndReset().AsSpan().SequenceEqual(hash))
        {
            throw new InvalidDataException("The written file did not read back correctly.");
        }
    }

    private static void MoveEntry(string source, string destination, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }

    private static bool SamePath(string left, string right)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file must not hide the operation result.
        }
    }
}
