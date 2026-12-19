using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the input-recording container the core writes and the shell reads.</summary>
public sealed class InputRecordingFileTests : IDisposable
{
    private readonly string _root;

    public InputRecordingFileTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-input-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    [Fact]
    public void ValidRecording_ReportsTitleFrameCountAndSpan()
    {
        string path = WriteRecording(
            0x4D530004,
            1234,
            0,
            16_666_667,
            33_333_334);

        bool read = InputRecordingFile.TryReadInfo(path, out InputRecordingInfo? info, out string problem);

        Assert.True(read, problem);
        Assert.NotNull(info);
        Assert.Equal(InputRecordingFile.Version, info.FormatVersion);
        Assert.Equal(0x4D530004u, info.TitleId);
        Assert.Equal("4D530004", info.TitleIdText);
        Assert.Equal(1234ul, info.StartFrame);
        Assert.Equal(3, info.SampleCount);
        Assert.Equal(33_333_334ul, info.LastOffsetNanoseconds);
        Assert.InRange(info.Duration.TotalMilliseconds, 33.3, 33.4);
    }

    [Fact]
    public void Version2Recording_ReportsStateAndBuildBinding()
    {
        string path = WriteRecording(
            0x4D530004,
            1234,
            InputRecordingFile.Magic,
            InputRecordingFile.Version,
            stateHash: 0xAABBCCDD,
            coreVersion: "0.8.139",
            coreCommit: "aa54c34cae1c09410d74c69a44210a9867fe2d16",
            offsets: [0, 16_666_667]);

        Assert.True(InputRecordingFile.TryReadInfo(path, out InputRecordingInfo? info, out string problem), problem);
        Assert.NotNull(info);
        Assert.Equal(0xAABBCCDDu, info.StateHash);
        Assert.True(info.IsStateBound);
        Assert.Equal("0.8.139", info.CoreVersion);
        Assert.Equal("aa54c34cae1c09410d74c69a44210a9867fe2d16", info.CoreCommit);
        Assert.Null(info.DescribeIncompatibility(
            "0.8.139",
            "aa54c34cae1c09410d74c69a44210a9867fe2d16",
            0x4D530004,
            0xAABBCCDD,
            requireBoundState: true));
    }

    [Fact]
    public void LegacyVersion1Recording_IsStillReadable()
    {
        string path = WriteRecording(
            0x4D530004,
            1234,
            InputRecordingFile.Magic,
            InputRecordingFile.LegacyVersion,
            stateHash: 0,
            coreVersion: string.Empty,
            coreCommit: string.Empty,
            offsets: [0]);

        Assert.True(InputRecordingFile.TryReadInfo(path, out InputRecordingInfo? info, out string problem), problem);
        Assert.NotNull(info);
        Assert.True(info.IsLegacy);
        Assert.False(info.IsStateBound);
        Assert.Contains(
            "legacy",
            info.DescribeIncompatibility("0.8.139", "commit", requireBoundState: true),
            StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherMagic_IsRejected()
    {
        string path = WriteRecording(
            0x4D530004,
            1234,
            0x52494759,
            version: 1);

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.Contains("not an input recording", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherVersion_IsRejected()
    {
        string path = WriteRecording(0x4D530004, 1234, 0, version: 99);

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.Contains("not an input recording", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedHeader_IsRejected()
    {
        string path = Path.Combine(_root, "short.xgin");
        Span<byte> partial = stackalloc byte[InputRecordingFile.HeaderSize - 1];
        partial.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(partial, InputRecordingFile.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(partial[4..], InputRecordingFile.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(partial[6..], InputRecordingFile.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(partial[8..], InputRecordingFile.PadCount);
        BinaryPrimitives.WriteUInt32LittleEndian(partial[12..], InputRecordingFile.SampleSize);
        File.WriteAllBytes(path, partial.ToArray());

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.Contains("truncated", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IncompleteSample_IsRejected()
    {
        string path = WriteRecording(0x4D530004, 1234, 0);
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write))
        {
            stream.WriteByte(0);
        }

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.Contains("complete samples", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void BackwardsSampleTimes_AreRejected()
    {
        string path = WriteRecording(0x4D530004, 1234, offsets: new ulong[] { 20, 10 });

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.Contains("backwards", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingFile_IsReportedWithoutThrowing()
    {
        string path = Path.Combine(_root, "missing.xgin");

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
    }

    private string WriteRecording(
        uint titleId,
        ulong startFrame,
        params ulong[] offsets)
    {
        return WriteRecording(
            titleId,
            startFrame,
            InputRecordingFile.Magic,
            version: InputRecordingFile.Version,
            offsets: offsets);
    }

    private string WriteRecording(
        uint titleId,
        ulong startFrame,
        uint magic,
        ushort version,
        params ulong[] offsets)
    {
        return WriteRecording(
            titleId,
            startFrame,
            magic,
            version,
            0,
            string.Empty,
            string.Empty,
            offsets);
    }

    private string WriteRecording(
        uint titleId,
        ulong startFrame,
        uint magic,
        ushort version,
        uint stateHash,
        string coreVersion,
        string coreCommit,
        params ulong[] offsets)
    {
        int headerSize = version == InputRecordingFile.Version
            ? InputRecordingFile.HeaderSize
            : InputRecordingFile.LegacyHeaderSize;
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".xgin");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream);
        Span<byte> header = stackalloc byte[headerSize];
        header.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(header, magic);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], version);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], InputRecordingFile.PadCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], InputRecordingFile.SampleSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], startFrame);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], titleId);
        if (version == InputRecordingFile.Version)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header[32..], stateHash);
            WriteFixed(header[40..56], coreVersion);
            WriteFixed(header[56..104], coreCommit);
            ulong endOffset = offsets.Length > 0 ? offsets[^1] : 0;
            ulong endFrame = offsets.Length > 0 ? startFrame + (ulong)offsets.Length - 1 : startFrame;
            BinaryPrimitives.WriteUInt64LittleEndian(header[104..], endFrame);
            BinaryPrimitives.WriteUInt64LittleEndian(header[112..], endOffset);
        }

        writer.Write(header);

        for (int index = 0; index < offsets.Length; index++)
        {
            writer.Write(offsets[index]);
            writer.Write(startFrame + (ulong)index);
            writer.Write(new byte[InputRecordingFile.PadCount * 32]);
        }

        return path;
    }

    private static void WriteFixed(Span<byte> destination, string value)
    {
        destination.Clear();
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        int count = Math.Min(bytes.Length, destination.Length - 1);
        bytes.AsSpan(0, count).CopyTo(destination);
    }
}
