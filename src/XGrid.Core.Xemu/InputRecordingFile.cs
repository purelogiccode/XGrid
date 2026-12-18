using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace XGrid.Core.Xemu;

/// <summary>Metadata read from one core input-recording file.</summary>
public sealed class InputRecordingInfo
{
    internal InputRecordingInfo(
        ushort formatVersion,
        uint flags,
        uint titleId,
        ulong startFrame,
        ulong endFrame,
        ulong endOffsetNanoseconds,
        long sampleCount,
        ulong lastOffsetNanoseconds,
        ulong lastFrame,
        uint stateHash,
        string coreVersion,
        string coreCommit)
    {
        FormatVersion = formatVersion;
        Flags = flags;
        TitleId = titleId;
        StartFrame = startFrame;
        EndFrame = endFrame;
        EndOffsetNanoseconds = endOffsetNanoseconds;
        SampleCount = sampleCount;
        LastOffsetNanoseconds = lastOffsetNanoseconds;
        LastFrame = lastFrame;
        StateHash = stateHash;
        CoreVersion = coreVersion;
        CoreCommit = coreCommit;
    }

    /// <summary>Gets the container format version (1 legacy, 2 current).</summary>
    public ushort FormatVersion { get; }

    /// <summary>Gets the header flags.</summary>
    public uint Flags { get; }

    /// <summary>Gets the XBE title ID stored when the recording started, or 0.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the guest frame number at the start of the recording.</summary>
    public ulong StartFrame { get; }

    /// <summary>Gets the guest frame number at the end of the recording.</summary>
    public ulong EndFrame { get; }

    /// <summary>Gets the virtual-time offset at the end of the recording, in nanoseconds.</summary>
    public ulong EndOffsetNanoseconds { get; }

    /// <summary>Gets the number of changed-input samples in the file.</summary>
    public long SampleCount { get; }

    /// <summary>Gets the virtual-time offset of the last sample, in nanoseconds.</summary>
    public ulong LastOffsetNanoseconds { get; }

    /// <summary>Gets the guest frame number of the last sample.</summary>
    public ulong LastFrame { get; }

    /// <summary>Gets the guest RAM hash recorded at the start, or 0 when unbound.</summary>
    public uint StateHash { get; }

    /// <summary>Gets the core version that wrote the recording, or an empty string.</summary>
    public string CoreVersion { get; }

    /// <summary>Gets the core commit that wrote the recording, or an empty string.</summary>
    public string CoreCommit { get; }

    /// <summary>Gets the core build identity (the core commit).</summary>
    public string CoreBuild => CoreCommit;

    /// <summary>Gets a value indicating whether this is a legacy version 1 file.</summary>
    public bool IsLegacy => FormatVersion == InputRecordingFile.LegacyVersion;

    /// <summary>Gets a value indicating whether the recording is bound to a save state.</summary>
    public bool IsStateBound => StateHash != 0;

    /// <summary>Gets the recorded span at the core's virtual clock.</summary>
    public TimeSpan Duration =>
        TimeSpan.FromMilliseconds(
            Math.Max(LastOffsetNanoseconds, EndOffsetNanoseconds) / 1_000_000.0);

    /// <summary>Gets the recorded timeline length in guest frames.</summary>
    public ulong FrameCount
    {
        get
        {
            ulong last = EndFrame > StartFrame ? EndFrame
                : LastFrame > StartFrame ? LastFrame
                : StartFrame;
            return last - StartFrame + 1;
        }
    }

    /// <summary>Gets the title ID as the usual eight-digit hexadecimal string.</summary>
    public string TitleIdText => TitleId == 0
        ? "unknown"
        : TitleId.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Explains why this recording cannot be replayed on a launch, or returns
    /// null when it is compatible.
    /// </summary>
    /// <param name="coreVersion">Core version of the current launch, or an empty string.</param>
    /// <param name="coreCommit">Core commit of the current launch, or an empty string.</param>
    /// <param name="titleId">Running title ID, or 0 when unknown.</param>
    /// <param name="stateHash">Current guest RAM hash, or null when not checked.</param>
    /// <param name="requireBoundState">Require a version 2 recording bound to a state.</param>
    /// <returns>A readable mismatch description, or null when compatible.</returns>
    public string? DescribeIncompatibility(
        string coreVersion,
        string coreCommit,
        uint titleId = 0,
        uint? stateHash = null,
        bool requireBoundState = false)
    {
        if (requireBoundState && (IsLegacy || StateHash == 0))
        {
            return IsLegacy
                ? "the recording uses the legacy format and is not bound to a core build or save state"
                : "the recording is not bound to a save state";
        }

        if (!string.IsNullOrWhiteSpace(CoreVersion)
            && !string.IsNullOrWhiteSpace(coreVersion)
            && !string.Equals(CoreVersion, coreVersion, StringComparison.Ordinal))
        {
            return $"the recording was written by core {CoreVersion}, this launch uses {coreVersion}";
        }

        if (!string.IsNullOrWhiteSpace(CoreCommit)
            && !string.IsNullOrWhiteSpace(coreCommit)
            && !string.Equals(CoreCommit, coreCommit, StringComparison.Ordinal))
        {
            return $"the recording was written by core build {ShortBuild(CoreCommit)}, this launch uses {ShortBuild(coreCommit)}";
        }

        if (StateHash != 0 && titleId != 0 && TitleId != 0 && TitleId != titleId)
        {
            return $"the recording belongs to title {TitleIdText}, the running title is {titleId:X8}";
        }

        if (StateHash != 0 && stateHash.HasValue && stateHash.Value != StateHash)
        {
            return "the current machine state does not match the recording's save state";
        }

        return null;
    }

    private static string ShortBuild(string build)
    {
        return build.Length <= 12 ? build : build[..12];
    }
}

internal sealed class InputRecordingHeader
{
    internal InputRecordingHeader(
        ushort version,
        int headerSize,
        uint titleId,
        uint flags,
        ulong startFrame,
        ulong endFrame,
        ulong endOffsetNanoseconds,
        uint stateHash,
        string coreVersion,
        string coreCommit)
    {
        Version = version;
        HeaderSize = headerSize;
        TitleId = titleId;
        Flags = flags;
        StartFrame = startFrame;
        EndFrame = endFrame;
        EndOffsetNanoseconds = endOffsetNanoseconds;
        StateHash = stateHash;
        CoreVersion = coreVersion;
        CoreCommit = coreCommit;
    }

    internal ushort Version { get; }

    internal int HeaderSize { get; }

    internal uint TitleId { get; }

    internal uint Flags { get; }

    internal ulong StartFrame { get; }

    internal ulong EndFrame { get; }

    internal ulong EndOffsetNanoseconds { get; }

    internal uint StateHash { get; }

    internal string CoreVersion { get; }

    internal string CoreCommit { get; }
}

/// <summary>
/// Reads and writes XGrid input recordings. The core writes <c>.xgin</c> v2
/// files that bind the input stream to the core build and guest state hash;
/// legacy v1 files remain readable. The shell inspects and edits the recording
/// and sends only files or offsets to the core.
/// </summary>
public static class InputRecordingFile
{
    /// <summary>File magic, "XGIR" in little-endian order.</summary>
    public const uint Magic = 0x52494758;

    /// <summary>The current input-recording format version.</summary>
    public const ushort Version = 2;

    /// <summary>The legacy input-recording format version.</summary>
    public const ushort LegacyVersion = 1;

    /// <summary>Size of the current file header in bytes.</summary>
    public const int HeaderSize = 128;

    /// <summary>Size of a legacy version 1 header in bytes.</summary>
    public const int LegacyHeaderSize = 64;

    /// <summary>Size of one changed-input sample in bytes.</summary>
    public const int SampleSize = 144;

    /// <summary>Number of Xbox pads stored in each sample.</summary>
    public const int PadCount = 4;

    /// <summary>File extension the core uses for input recordings.</summary>
    public const string Extension = "xgin";

    private const int CoreVersionOffset = 40;
    private const int CoreVersionLength = 16;
    private const int CoreCommitOffset = 56;
    private const int CoreCommitLength = 48;
    private const int EndFrameOffset = 104;
    private const int EndOffsetOffset = 112;

    /// <summary>
    /// Reads a recording's metadata without loading its samples.
    /// </summary>
    /// <param name="path">Input-recording file.</param>
    /// <param name="info">Receives the metadata when it is valid.</param>
    /// <param name="problem">Why the file was rejected, if it was.</param>
    /// <returns>True when the header and sample range are valid.</returns>
    public static bool TryReadInfo(string path, out InputRecordingInfo? info, out string problem)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "Choose an input recording file.";
            return false;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!TryReadHeader(stream, out InputRecordingHeader? header, out problem))
            {
                return false;
            }

            long length = stream.Length;
            long payload = length - header!.HeaderSize;
            if (payload < SampleSize || payload % SampleSize != 0)
            {
                problem = "The input recording does not contain complete samples.";
                return false;
            }

            long sampleCount = payload / SampleSize;
            Span<byte> first = stackalloc byte[16];
            Span<byte> last = stackalloc byte[16];
            stream.Position = header.HeaderSize;
            stream.ReadExactly(first);
            stream.Position = header.HeaderSize + ((sampleCount - 1) * SampleSize);
            stream.ReadExactly(last);

            ulong firstOffset = BinaryPrimitives.ReadUInt64LittleEndian(first);
            ulong lastOffset = BinaryPrimitives.ReadUInt64LittleEndian(last);
            if (lastOffset < firstOffset)
            {
                problem = "The input recording's sample times go backwards.";
                return false;
            }

            ulong lastFrame = BinaryPrimitives.ReadUInt64LittleEndian(last[8..]);
            info = new InputRecordingInfo(
                header.Version,
                header.Flags,
                header.TitleId,
                header.StartFrame,
                header.EndFrame,
                header.EndOffsetNanoseconds,
                sampleCount,
                lastOffset,
                lastFrame,
                header.StateHash,
                header.CoreVersion,
                header.CoreCommit);
            problem = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            problem = "The input recording could not be read: " + exception.Message;
            return false;
        }
    }

    internal static bool TryReadHeader(
        Stream stream,
        out InputRecordingHeader? header,
        out string problem)
    {
        header = null;
        Span<byte> prefix = stackalloc byte[16];
        try
        {
            stream.ReadExactly(prefix);
        }
        catch (EndOfStreamException)
        {
            problem = "The input recording header is truncated.";
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(prefix[4..]);
        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(prefix[6..]);
        uint pads = BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]);
        uint sampleSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]);
        bool validShape = version switch
        {
            LegacyVersion => headerSize == LegacyHeaderSize,
            Version => headerSize == HeaderSize,
            _ => false,
        };
        if (magic != Magic || !validShape || pads != PadCount || sampleSize != SampleSize)
        {
            problem = "The file is not an input recording this build can read.";
            return false;
        }

        byte[] full = new byte[headerSize];
        prefix.CopyTo(full);
        try
        {
            stream.ReadExactly(full.AsSpan(16));
        }
        catch (EndOfStreamException)
        {
            problem = "The input recording header is truncated.";
            return false;
        }

        ulong startFrame = BinaryPrimitives.ReadUInt64LittleEndian(full.AsSpan(16));
        uint titleId = BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(24));
        if (version == LegacyVersion)
        {
            header = new InputRecordingHeader(
                version,
                headerSize,
                titleId,
                0,
                startFrame,
                startFrame,
                0,
                0,
                string.Empty,
                string.Empty);
            problem = string.Empty;
            return true;
        }

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(28));
        uint stateHash = BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(32));
        string coreVersion = ReadFixedString(full, CoreVersionOffset, CoreVersionLength);
        string coreCommit = ReadFixedString(full, CoreCommitOffset, CoreCommitLength);
        ulong endFrame = BinaryPrimitives.ReadUInt64LittleEndian(full.AsSpan(EndFrameOffset));
        ulong endOffset = BinaryPrimitives.ReadUInt64LittleEndian(full.AsSpan(EndOffsetOffset));
        if (endFrame == 0)
        {
            endFrame = startFrame;
        }

        header = new InputRecordingHeader(
            version,
            headerSize,
            titleId,
            flags,
            startFrame,
            endFrame,
            endOffset,
            stateHash,
            coreVersion,
            coreCommit);
        problem = string.Empty;
        return true;
    }

    internal static string ReadFixedString(byte[] source, int offset, int length)
    {
        ReadOnlySpan<byte> field = source.AsSpan(offset, length);
        int terminator = field.IndexOf((byte)0);
        if (terminator >= 0)
        {
            field = field[..terminator];
        }

        return field.IsEmpty ? string.Empty : Encoding.UTF8.GetString(field);
    }

    internal static void WriteFixedString(Span<byte> destination, string value)
    {
        destination.Clear();
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(value);
        int count = Math.Min(bytes.Length, destination.Length - 1);
        bytes.AsSpan(0, count).CopyTo(destination);
    }

    internal static byte[] Encode(InputRecordingDocument document)
    {
        using var stream = new MemoryStream(HeaderSize + (document.Samples.Count * SampleSize));
        Span<byte> header = stackalloc byte[HeaderSize];
        header.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(header, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], PadCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], SampleSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], document.StartFrame);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], document.TitleId);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], document.Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header[32..], document.StateHash);
        WriteFixedString(header[CoreVersionOffset..], document.CoreVersion);
        WriteFixedString(header[CoreCommitOffset..], document.CoreCommit);
        BinaryPrimitives.WriteUInt64LittleEndian(header[EndFrameOffset..], document.EndFrame);
        BinaryPrimitives.WriteUInt64LittleEndian(header[EndOffsetOffset..], document.EndOffsetNanoseconds);
        stream.Write(header);

        Span<byte> entry = stackalloc byte[SampleSize];
        foreach (InputRecordingSample sample in document.Samples)
        {
            entry.Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(entry, sample.OffsetNanoseconds);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], sample.Frame);
            for (int pad = 0; pad < PadCount; pad++)
            {
                sample.GetPad(pad).Write(entry[(16 + (pad * 32))..]);
            }

            stream.Write(entry);
        }

        return stream.ToArray();
    }
}
