using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using XGrid.Storage;

namespace XGrid.XboxFs;

/// <summary>
/// A read-only view of one Xbox memory unit: an 8 MiB FATX image using the
/// cluster layout xemu creates for an XMU. The core owns the writable device
/// handle while the card is attached; the shell opens the same file for shared
/// reading to list and export saves.
/// </summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed class MemoryCardImage : IDisposable
{
    /// <summary>The standard memory-unit image size in bytes.</summary>
    public const int MemoryUnitBytes = 8 * 1024 * 1024;

    /// <summary>The cluster size xemu uses for memory units, in 512-byte sectors.</summary>
    public const uint ClusterSectors = 4;

    private const uint FatxSignature = 0x58544146u;
    private const int SuperblockBytes = 4096;

    private readonly RawDiskImage _disk;
    private readonly FatxFileSystem _fileSystem;

    private MemoryCardImage(string path, RawDiskImage disk)
    {
        ImagePath = path;
        _disk = disk;
        _fileSystem = FatxFileSystem.Open(disk, 0, disk.SectorCount);
    }

    /// <summary>Gets the image path.</summary>
    public string ImagePath { get; }

    /// <summary>Gets the image size in bytes.</summary>
    public long Size => _disk.SectorCount * 512L;

    /// <summary>Opens a memory-unit image for shared read-only access.</summary>
    /// <param name="path">FATX memory-unit image.</param>
    /// <returns>The opened card.</returns>
    public static MemoryCardImage Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var disk = new RawDiskImage(path, writable: false, FileShare.ReadWrite);
        try
        {
            return new MemoryCardImage(path, disk);
        }
        catch
        {
            disk.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a blank 8 MiB FATX memory unit. The format matches xemu's own
    /// "New Image" action: a 4096-byte superblock, a 16-bit FAT with the root
    /// cluster marked as the end of its chain, and an empty root directory.
    /// </summary>
    /// <param name="path">Destination image path.</param>
    /// <param name="overwrite">True to replace an existing image.</param>
    public static void Create(string path, bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!overwrite && File.Exists(path))
        {
            throw new IOException($"A file already exists at '{path}'.");
        }

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temporary = fullPath + ".xgrid-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteBlankImage(temporary);
            File.Move(temporary, fullPath, overwrite);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Lists a directory on the card (<c>\</c> is the root).</summary>
    /// <param name="path">Directory path.</param>
    public IReadOnlyList<FatxFileSystem.Entry> ListDirectory(string path = "\\")
    {
        return _fileSystem.ListDirectory(path);
    }

    /// <summary>Reads one file from the card.</summary>
    /// <param name="path">File path.</param>
    public byte[] ReadFile(string path)
    {
        return _fileSystem.ReadFile(path);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disk.Dispose();
    }

    private static void WriteBlankImage(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);

        Span<byte> superblock = stackalloc byte[SuperblockBytes];
        superblock.Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock, FatxSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(
            superblock[4..],
            (uint)Random.Shared.NextInt64(0, (long)uint.MaxValue + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[8..], ClusterSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(superblock[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(superblock[16..], 0);

        stream.SetLength(MemoryUnitBytes);
        stream.Position = 0;
        stream.Write(superblock);

        Span<byte> fat = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(fat, 0xFFF8);
        BinaryPrimitives.WriteUInt16LittleEndian(fat[2..], 0xFFFF);
        stream.Write(fat);
        stream.Flush();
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
}
