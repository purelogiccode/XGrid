using System;
using System.Buffers.Binary;
using System.IO;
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
        Assert.Equal(0x4D530004u, info.TitleId);
        Assert.Equal("4D530004", info.TitleIdText);
        Assert.Equal(1234ul, info.StartFrame);
        Assert.Equal(3, info.SampleCount);
        Assert.InRange(info.Duration.TotalMilliseconds, 33.3, 33.4);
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
        string path = WriteRecording(0x4D530004, 1234, 0, version: 2);

        Assert.False(InputRecordingFile.TryReadInfo(path, out _, out string problem));
        Assert.Contains("not an input recording", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedHeader_IsRejected()
    {
        string path = Path.Combine(_root, "short.xgin");
        File.WriteAllBytes(path, new byte[InputRecordingFile.HeaderSize - 1]);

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
            version: 1,
            offsets: offsets);
    }

    private string WriteRecording(
        uint titleId,
        ulong startFrame,
        uint magic,
        ushort version,
        params ulong[] offsets)
    {
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".xgin");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream);
        Span<byte> header = stackalloc byte[InputRecordingFile.HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, magic);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], version);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], InputRecordingFile.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], InputRecordingFile.PadCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], InputRecordingFile.SampleSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], startFrame);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], titleId);
        writer.Write(header);

        for (int index = 0; index < offsets.Length; index++)
        {
            writer.Write(offsets[index]);
            writer.Write(startFrame + (ulong)index);
            writer.Write(new byte[InputRecordingFile.PadCount * 32]);
        }

        return path;
    }
}
