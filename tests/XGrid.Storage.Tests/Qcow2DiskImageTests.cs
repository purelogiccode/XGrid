using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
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

    [Fact]
    public void WritableWrite_AllocatesL2TablesDataClustersAndRefcounts()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteWritableTestImage(path, clusterCount: 4);
            byte[] first = Enumerable.Range(0, 512).Select(value => (byte)(value % 251)).ToArray();
            byte[] second = Enumerable.Repeat((byte)0x5A, 512).ToArray();
            byte[] replacement = Enumerable.Repeat((byte)0x33, 512).ToArray();

            long initialLength;
            using (var image = new Qcow2DiskImage(path, writable: true))
            {
                initialLength = new FileInfo(path).Length;
                image.WriteSector(10, first);
                image.WriteSector((3 * ClusterSize / 512) + 9, second);

                byte[] read = new byte[512];
                image.ReadSector(10, read);
                Assert.Equal(first, read);
                image.ReadSector((3 * ClusterSize / 512) + 9, read);
                Assert.Equal(second, read);
                image.ReadSector(11, read);
                Assert.All(read, value => Assert.Equal(0, value));
                long grown = new FileInfo(path).Length;
                Assert.True(grown > initialLength);

                image.WriteSector(10, replacement);
                Assert.Equal(grown, new FileInfo(path).Length);
                image.ReadSector(10, read);
                Assert.Equal(replacement, read);
            }

            using var reopened = new Qcow2DiskImage(path);
            byte[] verify = new byte[512];
            reopened.ReadSector(10, verify);
            Assert.Equal(replacement, verify);
            reopened.ReadSector((3 * ClusterSize / 512) + 9, verify);
            Assert.Equal(second, verify);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WritableOpen_RefusesDirtyCorruptSnapshotsAndBackingFiles()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteWritableTestImage(path, clusterCount: 4, incompatibleFeatures: 1UL);
            Assert.Throws<InvalidDataException>(() => new Qcow2DiskImage(path, writable: true));

            WriteWritableTestImage(path, clusterCount: 4, incompatibleFeatures: 1UL << 1);
            Assert.Throws<InvalidDataException>(() => new Qcow2DiskImage(path, writable: true));

            WriteWritableTestImage(path, clusterCount: 4, snapshots: 1);
            Assert.Throws<InvalidDataException>(() => new Qcow2DiskImage(path, writable: true));

            WriteWritableTestImage(path, clusterCount: 4, backingName: "base.qcow2");
            Assert.Throws<InvalidDataException>(() => new Qcow2DiskImage(path, writable: true));
            using (var readable = new Qcow2DiskImage(path))
            {
                Assert.False(readable.IsWritable);
                Assert.Throws<NotSupportedException>(() => readable.WriteSector(0, new byte[512]));
            }

            WriteWritableTestImage(path, clusterCount: 4);
            using var readOnly = new Qcow2DiskImage(path);
            Assert.False(readOnly.IsWritable);
            Assert.Throws<NotSupportedException>(() => readOnly.WriteSector(0, new byte[512]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WritableImage_DisposeIsIdempotent()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteWritableTestImage(path, clusterCount: 4);
            var image = new Qcow2DiskImage(path, writable: true);
            image.WriteSector(10, new byte[512]);
            image.Dispose();
            image.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MisalignedClusterOffsets_AreRejected()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".qcow2");
        try
        {
            WriteTestImage(path, misalignDataOffset: true);
            using var image = new Qcow2DiskImage(path);
            byte[] sector = new byte[512];
            Assert.Throws<InvalidDataException>(() => image.ReadSector(128, sector));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteWritableTestImage(
        string path,
        int clusterCount,
        ulong incompatibleFeatures = 0,
        uint snapshots = 0,
        string? backingName = null)
    {
        const uint l1Offset = ClusterSize;
        const uint refcountTableOffset = 2 * ClusterSize;
        const uint refcountBlockOffset = 3 * ClusterSize;
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.SetLength(4L * ClusterSize);
        Span<byte> header = stackalloc byte[104];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x514649FBu);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 3);
        BinaryPrimitives.WriteUInt32BigEndian(header[20..], ClusterBits);
        BinaryPrimitives.WriteUInt64BigEndian(header[24..], (ulong)clusterCount * ClusterSize);
        BinaryPrimitives.WriteUInt32BigEndian(header[36..], 1);
        BinaryPrimitives.WriteUInt64BigEndian(header[40..], l1Offset);
        BinaryPrimitives.WriteUInt64BigEndian(header[48..], refcountTableOffset);
        BinaryPrimitives.WriteUInt32BigEndian(header[56..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(header[60..], snapshots);
        BinaryPrimitives.WriteUInt64BigEndian(header[72..], incompatibleFeatures);
        BinaryPrimitives.WriteUInt32BigEndian(header[96..], 4);
        BinaryPrimitives.WriteUInt32BigEndian(header[100..], 104);
        if (backingName is not null)
        {
            BinaryPrimitives.WriteUInt64BigEndian(header[8..], 104);
            BinaryPrimitives.WriteUInt32BigEndian(header[16..], (uint)backingName.Length);
        }

        stream.Write(header);
        Span<byte> entry = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(entry, refcountBlockOffset);
        stream.Position = refcountTableOffset;
        stream.Write(entry);
        Span<byte> refcount = stackalloc byte[2];
        stream.Position = refcountBlockOffset;
        for (int cluster = 0; cluster < 4; cluster++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(refcount, 1);
            stream.Write(refcount);
        }

        if (backingName is not null)
        {
            stream.Position = 104;
            stream.Write(System.Text.Encoding.ASCII.GetBytes(backingName));
        }
    }

    private static void WriteTestImage(
        string path,
        uint version = 2,
        uint l1Size = 1,
        string? backingName = null,
        ulong incompatibleFeatures = 0,
        bool misalignDataOffset = false)
    {
        const ulong l2Offset = ClusterSize;
        ulong dataOffset = 2ul * ClusterSize;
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
        if (misalignDataOffset)
        {
            BinaryPrimitives.WriteUInt64BigEndian(l2Entry, dataOffset + ClusterSize + 512);
        }
        else
        {
            BinaryPrimitives.WriteUInt64BigEndian(l2Entry, dataOffset + ClusterSize);
        }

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
