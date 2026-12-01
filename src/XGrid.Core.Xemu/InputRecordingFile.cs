using System;
using System.Buffers.Binary;
using System.IO;

namespace XGrid.Core.Xemu;

/// <summary>Metadata read from one core input-recording file.</summary>
public sealed class InputRecordingInfo
{
    internal InputRecordingInfo(
        uint titleId,
        ulong startFrame,
        long sampleCount,
        ulong lastOffsetNanoseconds)
    {
        TitleId = titleId;
        StartFrame = startFrame;
        SampleCount = sampleCount;
        LastOffsetNanoseconds = lastOffsetNanoseconds;
    }

    /// <summary>Gets the XBE title ID stored when the recording started, or 0.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the guest frame number at the start of the recording.</summary>
    public ulong StartFrame { get; }

    /// <summary>Gets the number of changed-input samples in the file.</summary>
    public long SampleCount { get; }

    /// <summary>Gets the virtual-time offset of the last sample, in nanoseconds.</summary>
    public ulong LastOffsetNanoseconds { get; }

    /// <summary>Gets the recorded span at the time of the core's virtual clock.</summary>
    public TimeSpan Duration => TimeSpan.FromMilliseconds(LastOffsetNanoseconds / 1_000_000.0);

    /// <summary>Gets the title ID as the usual eight-digit hexadecimal string.</summary>
    public string TitleIdText => TitleId == 0
        ? "unknown"
        : TitleId.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Reads the header and sample range of an XGrid input recording. The core
/// writes the file; the shell only inspects it to describe the recording and
/// reject a damaged file before asking the core to replay it.
/// </summary>
public static class InputRecordingFile
{
    /// <summary>File magic, "XGIR" in little-endian order.</summary>
    public const uint Magic = 0x52494758;

    /// <summary>The only input-recording format version this build reads.</summary>
    public const ushort Version = 1;

    /// <summary>Size of the file header in bytes.</summary>
    public const int HeaderSize = 64;

    /// <summary>Size of one changed-input sample in bytes.</summary>
    public const int SampleSize = 144;

    /// <summary>Number of Xbox pads stored in each sample.</summary>
    public const int PadCount = 4;

    /// <summary>File extension the core uses for input recordings.</summary>
    public const string Extension = "xgin";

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
            Span<byte> header = stackalloc byte[HeaderSize];
            try
            {
                stream.ReadExactly(header);
            }
            catch (EndOfStreamException)
            {
                problem = "The input recording header is truncated.";
                return false;
            }

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
            ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            uint pads = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            uint sampleSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            if (magic != Magic || version != Version || headerSize != HeaderSize
                || pads != PadCount || sampleSize != SampleSize)
            {
                problem = "The file is not an input recording this build can read.";
                return false;
            }

            long length = stream.Length;
            long payload = length - HeaderSize;
            if (payload < SampleSize || payload % SampleSize != 0)
            {
                problem = "The input recording does not contain complete samples.";
                return false;
            }

            long sampleCount = payload / SampleSize;
            Span<byte> first = stackalloc byte[16];
            Span<byte> last = stackalloc byte[16];
            stream.Position = HeaderSize;
            stream.ReadExactly(first);
            stream.Position = HeaderSize + ((sampleCount - 1) * SampleSize);
            stream.ReadExactly(last);

            ulong firstOffset = BinaryPrimitives.ReadUInt64LittleEndian(first);
            ulong lastOffset = BinaryPrimitives.ReadUInt64LittleEndian(last);
            if (lastOffset < firstOffset)
            {
                problem = "The input recording's sample times go backwards.";
                return false;
            }

            uint titleId = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
            ulong startFrame = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
            info = new InputRecordingInfo(titleId, startFrame, sampleCount, lastOffset);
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
}
