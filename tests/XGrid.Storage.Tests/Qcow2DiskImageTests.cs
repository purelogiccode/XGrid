using System;
using System.Buffers.Binary;
using System.IO;
using Xunit;

namespace XGrid.Storage.Tests;

public sealed class Qcow2DiskImageTests
{
    private const int ClusterBits = 16;
    private const int ClusterSize = 1 << ClusterBits;

    [Fact]
    public void ZeroFlaggedCluster_ReadsAsZeros()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteTestImage(path);
            using var image = new Qcow2DiskImage(path);

            Span<byte> zeroCluster = stackalloc byte[512];
            image.ReadSector(0, zeroCluster);
            Assert.All(zeroCluster.ToArray(), b => Assert.Equal(0, b));

            Span<byte> dataCluster = stackalloc byte[512];
            image.ReadSector(128, dataCluster);
            Assert.All(dataCluster.ToArray(), b => Assert.Equal(0xBB, b));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Version2Image_WithBackingFileNameAtOffset72_IsAccepted()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            // A v2 header ends at offset 72; a backing filename beginning there
            // must not be read as v3 incompatible-feature bits.
            WriteTestImage(path, backingName: "backupxl");
            using var image = new Qcow2DiskImage(path);

            Span<byte> dataCluster = stackalloc byte[512];
            image.ReadSector(128, dataCluster);
            Assert.All(dataCluster.ToArray(), b => Assert.Equal(0xBB, b));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OversizedL1Table_IsAccepted()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteTestImage(path, l1Size: 4);
            using var image = new Qcow2DiskImage(path);

            Span<byte> dataCluster = stackalloc byte[512];
            image.ReadSector(128, dataCluster);
            Assert.All(dataCluster.ToArray(), b => Assert.Equal(0xBB, b));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Version3IncompatibleFeature_IsRejected()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteTestImage(path, version: 3, incompatibleFeatures: 1UL << 3);
            Assert.Throws<InvalidDataException>(() => new Qcow2DiskImage(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteTestImage(
        string path,
        uint version = 2,
        uint l1Size = 1,
        string? backingName = null,
        ulong incompatibleFeatures = 0)
    {
        const ulong l2Offset = ClusterSize;
        const ulong dataOffset = 2ul * ClusterSize;
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Span<byte> header = stackalloc byte[104];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x514649FBu);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], version);
        BinaryPrimitives.WriteUInt32BigEndian(header[20..], ClusterBits);
        BinaryPrimitives.WriteUInt64BigEndian(header[24..], (2 * ClusterSize));
        BinaryPrimitives.WriteUInt32BigEndian(header[36..], l1Size);
        BinaryPrimitives.WriteUInt64BigEndian(header[40..], 104ul);
        if (backingName is not null)
        {
            BinaryPrimitives.WriteUInt64BigEndian(header[8..], 72ul);
            BinaryPrimitives.WriteUInt32BigEndian(header[16..], (uint)backingName.Length);
            System.Text.Encoding.ASCII.GetBytes(backingName, header[72..]);
        }

        if (version >= 3)
        {
            BinaryPrimitives.WriteUInt64BigEndian(header[72..], incompatibleFeatures);
        }

        stream.Write(header);

        Span<byte> entry = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(entry, l2Offset);
        stream.Write(entry);
        for (uint index = 1; index < l1Size; index++)
        {
            entry.Clear();
            stream.Write(entry);
        }

        stream.Position = (long)l2Offset;
        Span<byte> l2Entry = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(l2Entry, dataOffset | 0x01ul);
        stream.Write(l2Entry);
        BinaryPrimitives.WriteUInt64BigEndian(l2Entry, dataOffset + ClusterSize);
        stream.Write(l2Entry);

        stream.Position = (long)dataOffset;
        Span<byte> stale = stackalloc byte[512];
        stale.Fill(0xAA);
        stream.Write(stale);
        Span<byte> data = stackalloc byte[512];
        data.Fill(0xBB);
        stream.Position = (long)(dataOffset + ClusterSize);
        stream.Write(data);
    }
}
