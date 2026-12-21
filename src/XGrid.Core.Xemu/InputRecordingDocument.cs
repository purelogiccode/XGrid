using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XGrid.Core.Xemu;

/// <summary>One sparse changed-input sample in a recording.</summary>
public sealed class InputRecordingSample
{
    private readonly InputPadState[] _pads;
    private readonly ReadOnlyCollection<InputPadState> _readOnlyPads;

    /// <summary>Creates a sample from four pad states.</summary>
    /// <param name="offsetNanoseconds">Virtual-time offset from recording start.</param>
    /// <param name="frame">Guest frame number.</param>
    /// <param name="pad1">Player 1 state.</param>
    /// <param name="pad2">Player 2 state.</param>
    /// <param name="pad3">Player 3 state.</param>
    /// <param name="pad4">Player 4 state.</param>
    public InputRecordingSample(
        ulong offsetNanoseconds,
        ulong frame,
        InputPadState pad1,
        InputPadState pad2,
        InputPadState pad3,
        InputPadState pad4)
        : this(offsetNanoseconds, frame, [pad1, pad2, pad3, pad4])
    {
    }

    /// <summary>Creates a sample from the four pad states.</summary>
    /// <param name="offsetNanoseconds">Virtual-time offset from recording start.</param>
    /// <param name="frame">Guest frame number.</param>
    /// <param name="pads">Four pad states.</param>
    public InputRecordingSample(
        ulong offsetNanoseconds,
        ulong frame,
        IReadOnlyList<InputPadState> pads)
    {
        ArgumentNullException.ThrowIfNull(pads);
        if (pads.Count != InputRecordingFile.PadCount)
        {
            throw new ArgumentException("A sample needs four pad states.", nameof(pads));
        }

        _pads = [pads[0], pads[1], pads[2], pads[3]];
        _readOnlyPads = Array.AsReadOnly(_pads);
        OffsetNanoseconds = offsetNanoseconds;
        Frame = frame;
    }

    /// <summary>Gets the virtual-time offset from recording start, in nanoseconds.</summary>
    public ulong OffsetNanoseconds { get; }

    /// <summary>Gets the guest frame number.</summary>
    public ulong Frame { get; }

    /// <summary>Gets player 1's state.</summary>
    public InputPadState Pad1 => _pads[0];

    /// <summary>Gets player 2's state.</summary>
    public InputPadState Pad2 => _pads[1];

    /// <summary>Gets player 3's state.</summary>
    public InputPadState Pad3 => _pads[2];

    /// <summary>Gets player 4's state.</summary>
    public InputPadState Pad4 => _pads[3];

    /// <summary>Gets the four pad states.</summary>
    public IReadOnlyList<InputPadState> Pads => _readOnlyPads;

    /// <summary>Reads one pad state.</summary>
    /// <param name="pad">Pad index, 0 to 3.</param>
    /// <returns>The pad state.</returns>
    public InputPadState GetPad(int pad)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pad);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pad, InputRecordingFile.PadCount);
        return _pads[pad];
    }

    internal InputRecordingSample WithPad(int pad, InputPadState state)
    {
        InputPadState[] pads = [.. _pads];
        pads[pad] = state;
        return new InputRecordingSample(OffsetNanoseconds, Frame, pads);
    }

    internal static InputRecordingSample Read(ReadOnlySpan<byte> entry)
    {
        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(entry);
        ulong frame = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
        return new InputRecordingSample(
            offset,
            frame,
            InputPadState.Read(entry.Slice(16, 32)),
            InputPadState.Read(entry.Slice(48, 32)),
            InputPadState.Read(entry.Slice(80, 32)),
            InputPadState.Read(entry.Slice(112, 32)));
    }
}

/// <summary>One named timeline marker.</summary>
public sealed class InputRecordingMarker
{
    /// <summary>Creates a marker.</summary>
    /// <param name="frame">Relative timeline frame.</param>
    /// <param name="label">Marker label.</param>
    public InputRecordingMarker(ulong frame, string label)
    {
        Frame = frame;
        Label = label;
    }

    /// <summary>Gets or sets the relative timeline frame.</summary>
    public ulong Frame { get; set; }

    /// <summary>Gets or sets the marker label.</summary>
    public string Label { get; set; }
}

/// <summary>
/// An editable input recording: its header metadata, sparse samples and shell
/// timeline markers. Editing, segment export and rerecord splicing stay in the
/// shell's copy of the movie; the core replays or records the resulting file.
/// </summary>
public sealed class InputRecordingDocument
{
    private const long MaxSampleCount = 4_000_000;

    private readonly List<InputRecordingSample> _samples;
    private readonly ReadOnlyCollection<InputRecordingSample> _readOnlySamples;
    private readonly List<InputRecordingMarker> _markers = [];
    private readonly ReadOnlyCollection<InputRecordingMarker> _readOnlyMarkers;

    /// <summary>Creates an editable recording document.</summary>
    /// <param name="titleId">XBE title ID, or 0.</param>
    /// <param name="startFrame">Absolute guest frame at the start.</param>
    /// <param name="samples">Changed-input samples.</param>
    /// <param name="endFrame">Absolute guest frame at the end, or 0 to derive it.</param>
    /// <param name="endOffsetNanoseconds">Virtual-time offset at the end.</param>
    /// <param name="stateHash">Guest RAM hash bound to the recording, or 0.</param>
    /// <param name="coreVersion">Core version that wrote the recording.</param>
    /// <param name="coreCommit">Core commit that wrote the recording.</param>
    public InputRecordingDocument(
        uint titleId,
        ulong startFrame,
        IEnumerable<InputRecordingSample> samples,
        ulong endFrame = 0,
        ulong endOffsetNanoseconds = 0,
        uint stateHash = 0,
        string coreVersion = "",
        string coreCommit = "")
    {
        ArgumentNullException.ThrowIfNull(samples);
        _samples = [.. samples];
        _samples.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
        _readOnlySamples = _samples.AsReadOnly();
        _readOnlyMarkers = _markers.AsReadOnly();
        FormatVersion = InputRecordingFile.Version;
        TitleId = titleId;
        StartFrame = startFrame;
        EndFrame = endFrame == 0 ? startFrame : endFrame;
        EndOffsetNanoseconds = endOffsetNanoseconds;
        StateHash = stateHash;
        CoreVersion = coreVersion;
        CoreCommit = coreCommit;
    }

    private InputRecordingDocument(
        InputRecordingHeader header,
        List<InputRecordingSample> samples)
    {
        _samples = samples;
        _samples.Sort(static (left, right) =>
        {
            int frame = left.Frame.CompareTo(right.Frame);
            return frame != 0 ? frame : left.OffsetNanoseconds.CompareTo(right.OffsetNanoseconds);
        });
        _readOnlySamples = _samples.AsReadOnly();
        _readOnlyMarkers = _markers.AsReadOnly();
        FormatVersion = header.Version;
        Flags = header.Flags;
        TitleId = header.TitleId;
        StartFrame = header.StartFrame;
        EndFrame = header.EndFrame;
        EndOffsetNanoseconds = header.EndOffsetNanoseconds;
        StateHash = header.StateHash;
        CoreVersion = header.CoreVersion;
        CoreCommit = header.CoreCommit;
    }

    /// <summary>Gets the file format version this document was loaded from.</summary>
    public ushort FormatVersion { get; }

    /// <summary>Gets the header flags.</summary>
    public uint Flags { get; private set; }

    /// <summary>Gets the XBE title ID, or 0 when unknown.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the absolute guest frame at the start of the recording.</summary>
    public ulong StartFrame { get; }

    /// <summary>Gets the absolute guest frame at the end of the recording.</summary>
    public ulong EndFrame { get; private set; }

    /// <summary>Gets the virtual-time offset at the end of the recording, in nanoseconds.</summary>
    public ulong EndOffsetNanoseconds { get; private set; }

    /// <summary>Gets the guest RAM hash bound to the recording, or 0 when unbound.</summary>
    public uint StateHash { get; }

    /// <summary>Gets the core version that wrote the recording, or an empty string.</summary>
    public string CoreVersion { get; }

    /// <summary>Gets the core commit that wrote the recording, or an empty string.</summary>
    public string CoreCommit { get; }

    /// <summary>Gets the core build identity (the core commit).</summary>
    public string CoreBuild => CoreCommit;

    /// <summary>Gets or sets the save-state snapshot bound to the recording, if any.</summary>
    public string StateSnapshotName { get; set; } = string.Empty;

    /// <summary>Gets the samples in frame order.</summary>
    public IReadOnlyList<InputRecordingSample> Samples => _readOnlySamples;

    /// <summary>Gets the timeline markers in insertion order.</summary>
    public IReadOnlyList<InputRecordingMarker> Markers => _readOnlyMarkers;

    /// <summary>Gets the number of samples.</summary>
    public int SampleCount => _samples.Count;

    /// <summary>Gets the virtual-time offset of the last sample, in nanoseconds.</summary>
    public ulong LastOffsetNanoseconds => _samples.Count == 0 ? 0 : _samples[^1].OffsetNanoseconds;

    /// <summary>Gets the virtual-time span of the recording.</summary>
    public TimeSpan Duration => TimeSpan.FromMilliseconds(
        Math.Max(LastOffsetNanoseconds, EndOffsetNanoseconds) / 1_000_000.0);

    /// <summary>Gets the timeline length in guest frames.</summary>
    public ulong FrameCount
    {
        get
        {
            ulong last = EndFrame > StartFrame ? EndFrame
                : _samples.Count > 0 && _samples[^1].Frame > StartFrame ? _samples[^1].Frame
                : StartFrame;
            return last - StartFrame + 1;
        }
    }

    /// <summary>Gets the sidecar path used for markers and the bound snapshot.</summary>
    /// <param name="path">Recording path.</param>
    /// <returns>The sidecar JSON path.</returns>
    public static string SidecarPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return path + ".tas.json";
    }

    /// <summary>Loads a recording and its optional timeline sidecar.</summary>
    /// <param name="path">Input-recording file.</param>
    /// <param name="document">Receives the loaded document.</param>
    /// <param name="problem">Why the file was rejected, if it was.</param>
    /// <returns>True when the file is a valid recording.</returns>
    public static bool TryLoad(
        string path,
        out InputRecordingDocument? document,
        out string problem)
    {
        document = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "Choose an input recording file.";
            return false;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!InputRecordingFile.TryReadHeader(stream, out InputRecordingHeader? header, out problem))
            {
                return false;
            }

            long payload = stream.Length - header!.HeaderSize;
            if (payload < InputRecordingFile.SampleSize
                || payload % InputRecordingFile.SampleSize != 0)
            {
                problem = "The input recording does not contain complete samples.";
                return false;
            }

            long sampleCount = payload / InputRecordingFile.SampleSize;
            if (sampleCount > MaxSampleCount)
            {
                problem = "The input recording contains too many samples.";
                return false;
            }

            int count = (int)sampleCount;
            var samples = new List<InputRecordingSample>(count);
            byte[] entry = new byte[InputRecordingFile.SampleSize];
            ulong previousOffset = 0;
            ulong previousFrame = 0;
            bool first = true;
            for (int index = 0; index < count; index++)
            {
                stream.ReadExactly(entry);
                InputRecordingSample sample = InputRecordingSample.Read(entry);
                if (!first && sample.OffsetNanoseconds < previousOffset)
                {
                    problem = "The input recording's sample times go backwards.";
                    return false;
                }

                if (!first && sample.Frame < previousFrame)
                {
                    problem = "The input recording's sample frames go backwards.";
                    return false;
                }

                first = false;
                previousOffset = sample.OffsetNanoseconds;
                previousFrame = sample.Frame;
                samples.Add(sample);
            }

            var loaded = new InputRecordingDocument(header, samples);
            LoadSidecar(path, loaded);
            document = loaded;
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

    /// <summary>Explains why this recording cannot replay on a launch.</summary>
    /// <param name="coreVersion">Current core version, or an empty string.</param>
    /// <param name="coreCommit">Current core commit, or an empty string.</param>
    /// <param name="titleId">Running title ID, or 0.</param>
    /// <param name="stateHash">Current guest RAM hash, or null to skip.</param>
    /// <param name="requireBoundState">Require a bound v2 recording.</param>
    /// <returns>The mismatch, or null when compatible.</returns>
    public string? DescribeIncompatibility(
        string coreVersion,
        string coreCommit,
        uint titleId = 0,
        uint? stateHash = null,
        bool requireBoundState = false)
    {
        if (requireBoundState && (FormatVersion == InputRecordingFile.LegacyVersion || StateHash == 0))
        {
            return FormatVersion == InputRecordingFile.LegacyVersion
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
            string saved = CoreCommit.Length <= 12 ? CoreCommit : CoreCommit[..12];
            string current = coreCommit.Length <= 12 ? coreCommit : coreCommit[..12];
            return $"the recording was written by core build {saved}, this launch uses {current}";
        }

        if (titleId != 0 && TitleId != 0 && TitleId != titleId)
        {
            return $"the recording belongs to title {TitleId:X8}, the running title is {titleId:X8}";
        }

        if (StateHash != 0 && stateHash.HasValue && stateHash.Value != StateHash)
        {
            return "the current machine state does not match the recording's save state";
        }

        return null;
    }

    /// <summary>Gets the virtual-time offset for a relative frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <returns>The offset in nanoseconds.</returns>
    public ulong OffsetAtFrame(ulong relativeFrame)
    {
        ulong absolute = AbsoluteFrame(relativeFrame);
        if (_samples.Count == 0)
        {
            return 0;
        }

        InputRecordingSample? previous = null;
        InputRecordingSample? next = null;
        foreach (InputRecordingSample sample in _samples)
        {
            if (sample.Frame == absolute)
            {
                return sample.OffsetNanoseconds;
            }

            if (sample.Frame < absolute)
            {
                previous = sample;
            }
            else if (next is null)
            {
                next = sample;
            }
        }

        if (previous is not null && next is not null)
        {
            ulong frameSpan = next.Frame - previous.Frame;
            if (frameSpan == 0 || next.OffsetNanoseconds <= previous.OffsetNanoseconds)
            {
                return previous.OffsetNanoseconds;
            }

            ulong delta = absolute - previous.Frame;
            ulong offsetSpan = next.OffsetNanoseconds - previous.OffsetNanoseconds;
            return previous.OffsetNanoseconds
                   + (ulong)((UInt128)offsetSpan * delta / frameSpan);
        }

        if (previous is not null)
        {
            ulong delta = absolute - previous.Frame;
            ulong extra = delta > (ulong.MaxValue / 16_666_667UL)
                ? ulong.MaxValue - previous.OffsetNanoseconds
                : delta * 16_666_667UL;
            return previous.OffsetNanoseconds > ulong.MaxValue - extra
                ? ulong.MaxValue
                : previous.OffsetNanoseconds + extra;
        }

        return 0;
    }

    /// <summary>Gets the four pad states active at a relative frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <returns>A copy of the active pad states.</returns>
    public InputPadState[] StateAtFrame(ulong relativeFrame)
    {
        ulong absolute = AbsoluteFrame(relativeFrame);
        InputRecordingSample? active = null;
        foreach (InputRecordingSample sample in _samples)
        {
            if (sample.Frame <= absolute)
            {
                active = sample;
            }
            else
            {
                break;
            }
        }

        if (active is null)
        {
            return [InputPadState.Neutral, InputPadState.Neutral, InputPadState.Neutral, InputPadState.Neutral];
        }

        return [active.Pad1, active.Pad2, active.Pad3, active.Pad4];
    }

    /// <summary>Gets one pad's state active at a relative frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <param name="pad">Pad index, 0 to 3.</param>
    /// <returns>The active pad state.</returns>
    public InputPadState PadAtFrame(ulong relativeFrame, int pad)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pad);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pad, InputRecordingFile.PadCount);
        return StateAtFrame(relativeFrame)[pad];
    }

    /// <summary>Inserts or replaces one pad's input starting at a frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <param name="pad">Pad index, 0 to 3.</param>
    /// <param name="state">New pad state.</param>
    /// <returns>True when the document changed.</returns>
    public bool InsertInput(ulong relativeFrame, int pad, InputPadState state)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pad);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pad, InputRecordingFile.PadCount);
        ulong absolute = AbsoluteFrame(relativeFrame);
        int index = FindSampleIndex(absolute);
        if (index >= 0)
        {
            InputRecordingSample existing = _samples[index];
            if (existing.GetPad(pad) == state)
            {
                return false;
            }

            _samples[index] = existing.WithPad(pad, state);
            ExtendEnd(relativeFrame);
            return true;
        }

        InputPadState[] pads = StateAtFrame(relativeFrame);
        pads[pad] = state;
        var sample = new InputRecordingSample(
            OffsetAtFrame(relativeFrame),
            absolute,
            pads[0],
            pads[1],
            pads[2],
            pads[3]);
        InsertSample(sample);
        ExtendEnd(relativeFrame);
        return true;
    }

    /// <summary>Deletes the input change one pad introduced at a frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <param name="pad">Pad index, 0 to 3.</param>
    /// <returns>True when the document changed.</returns>
    public bool DeleteInput(ulong relativeFrame, int pad)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pad);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pad, InputRecordingFile.PadCount);
        ulong absolute = AbsoluteFrame(relativeFrame);
        int index = FindSampleIndex(absolute);
        if (index < 0)
        {
            return false;
        }

        int previousIndex = FindPreviousSampleIndex(index, absolute);
        InputPadState previous = previousIndex >= 0
            ? _samples[previousIndex].GetPad(pad)
            : InputPadState.Neutral;
        InputRecordingSample updated = _samples[index].WithPad(pad, previous);
        if (previousIndex >= 0 && updated.Pads.SequenceEqual(_samples[previousIndex].Pads))
        {
            _samples.RemoveAt(index);
        }
        else if (updated.Pads.SequenceEqual(_samples[index].Pads))
        {
            return false;
        }
        else
        {
            _samples[index] = updated;
        }

        return true;
    }

    /// <summary>Deletes all input changes introduced at a frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <returns>True when the document changed.</returns>
    public bool DeleteInput(ulong relativeFrame)
    {
        ulong absolute = AbsoluteFrame(relativeFrame);
        int index = FindSampleIndex(absolute);
        if (index < 0)
        {
            return false;
        }

        int previousIndex = FindPreviousSampleIndex(index, absolute);
        if (previousIndex >= 0
            && _samples[index].Pads.SequenceEqual(_samples[previousIndex].Pads))
        {
            _samples.RemoveAt(index);
        }
        else if (previousIndex >= 0)
        {
            InputRecordingSample previous = _samples[previousIndex];
            _samples[index] = new InputRecordingSample(
                _samples[index].OffsetNanoseconds,
                _samples[index].Frame,
                previous.Pad1,
                previous.Pad2,
                previous.Pad3,
                previous.Pad4);
        }
        else
        {
            _samples[index] = new InputRecordingSample(
                _samples[index].OffsetNanoseconds,
                _samples[index].Frame,
                InputPadState.Neutral,
                InputPadState.Neutral,
                InputPadState.Neutral,
                InputPadState.Neutral);
        }

        return true;
    }

    /// <summary>Clears all pad input across an inclusive frame range.</summary>
    /// <param name="startFrame">First relative frame to neutralize.</param>
    /// <param name="endFrame">Last relative frame to neutralize.</param>
    public void ClearInput(ulong startFrame, ulong endFrame)
    {
        if (endFrame < startFrame)
        {
            throw new ArgumentException("The frame range ends before it starts.", nameof(endFrame));
        }

        ulong startAbsolute = AbsoluteFrame(startFrame);
        ulong endAbsolute = AbsoluteFrame(endFrame);
        bool hasStateAfter = endAbsolute < EndFrame;
        InputPadState[] after = hasStateAfter
            ? StateAtFrame(endFrame + 1)
            : [
                InputPadState.Neutral,
                InputPadState.Neutral,
                InputPadState.Neutral,
                InputPadState.Neutral,
            ];
        ulong restoreOffset = hasStateAfter && after.Any(static state => state.IsActive)
            ? OffsetAtFrame(endFrame + 1)
            : 0;
        InsertInput(startFrame, 0, InputPadState.Neutral);
        for (int pad = 1; pad < InputRecordingFile.PadCount; pad++)
        {
            InsertInput(startFrame, pad, InputPadState.Neutral);
        }

        _samples.RemoveAll(sample => sample.Frame > startAbsolute && sample.Frame <= endAbsolute);
        if (hasStateAfter && after.Any(static state => state.IsActive))
        {
            ulong restore = AbsoluteFrame(endFrame + 1);
            InsertSample(new InputRecordingSample(
                restoreOffset,
                restore,
                after[0],
                after[1],
                after[2],
                after[3]));
        }

        ExtendEnd(endFrame);
    }

    /// <summary>Adds a timeline marker.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <param name="label">Marker label.</param>
    /// <returns>The added marker.</returns>
    public InputRecordingMarker AddMarker(ulong relativeFrame, string label)
    {
        var marker = new InputRecordingMarker(relativeFrame, label);
        _markers.Add(marker);
        _markers.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
        return marker;
    }

    /// <summary>Removes a marker.</summary>
    /// <param name="marker">Marker to remove.</param>
    /// <returns>True when the marker was present.</returns>
    public bool RemoveMarker(InputRecordingMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        return _markers.Remove(marker);
    }

    /// <summary>Removes every marker at one relative frame.</summary>
    /// <param name="relativeFrame">Frame relative to the recording start.</param>
    /// <returns>The number of markers removed.</returns>
    public int RemoveMarkersAt(ulong relativeFrame)
    {
        return _markers.RemoveAll(marker => marker.Frame == relativeFrame);
    }

    /// <summary>Builds a standalone recording for an inclusive frame segment.</summary>
    /// <param name="startFrame">First relative frame.</param>
    /// <param name="endFrame">Last relative frame.</param>
    /// <param name="stateHash">Bound state hash for the segment start, or 0.</param>
    /// <param name="stateSnapshotName">Save-state snapshot bound to the segment start.</param>
    /// <returns>A new document containing the segment.</returns>
    public InputRecordingDocument CreateSegment(
        ulong startFrame,
        ulong endFrame,
        uint stateHash = 0,
        string stateSnapshotName = "")
    {
        ulong totalFrames = FrameCount;
        if (startFrame >= totalFrames || endFrame < startFrame || endFrame >= totalFrames)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endFrame),
                "The segment must stay inside the recording's frame range.");
        }

        ulong startAbsolute = AbsoluteFrame(startFrame);
        ulong endAbsolute = AbsoluteFrame(endFrame);
        ulong startOffset = OffsetAtFrame(startFrame);
        InputPadState[] baseline = StateAtFrame(startFrame);
        var samples = new List<InputRecordingSample>
        {
            new(0, startAbsolute, baseline[0], baseline[1], baseline[2], baseline[3]),
        };

        foreach (InputRecordingSample sample in _samples)
        {
            if (sample.Frame <= startAbsolute || sample.Frame > endAbsolute)
            {
                continue;
            }

            ulong offset = sample.OffsetNanoseconds > startOffset
                ? sample.OffsetNanoseconds - startOffset
                : 0;
            samples.Add(new InputRecordingSample(
                offset,
                sample.Frame,
                sample.Pad1,
                sample.Pad2,
                sample.Pad3,
                sample.Pad4));
        }

        ulong endOffset = endFrame + 1 >= totalFrames
            ? Math.Max(EndOffsetNanoseconds, LastOffsetNanoseconds)
            : OffsetAtFrame(endFrame + 1);
        endOffset = endOffset > startOffset ? endOffset - startOffset : 0;

        var segment = new InputRecordingDocument(
            TitleId,
            startAbsolute,
            samples,
            endAbsolute,
            endOffset,
            stateHash,
            CoreVersion,
            CoreCommit)
        {
            Flags = Flags,
            StateSnapshotName = stateSnapshotName,
        };
        foreach (InputRecordingMarker marker in _markers)
        {
            if (marker.Frame >= startFrame && marker.Frame <= endFrame)
            {
                segment.AddMarker(marker.Frame - startFrame, marker.Label);
            }
        }

        return segment;
    }

    /// <summary>Writes an inclusive frame segment as a standalone recording.</summary>
    /// <param name="startFrame">First relative frame.</param>
    /// <param name="endFrame">Last relative frame.</param>
    /// <param name="path">Destination <c>.xgin</c> path.</param>
    /// <param name="stateHash">Bound state hash for the segment start, or 0.</param>
    /// <param name="stateSnapshotName">Save-state snapshot bound to the segment start.</param>
    public void ExportSegment(
        ulong startFrame,
        ulong endFrame,
        string path,
        uint stateHash = 0,
        string stateSnapshotName = "")
    {
        InputRecordingDocument segment = CreateSegment(
            startFrame,
            endFrame,
            stateHash,
            stateSnapshotName);
        segment.Save(path);
    }

    /// <summary>
    /// Replaces everything from a relative frame onward with a tail recording
    /// captured after the same point, shifting the tail's time base.
    /// </summary>
    /// <param name="relativeFrame">Frame where the rerecord started.</param>
    /// <param name="tail">New tail recording captured there.</param>
    public void SpliceRerecord(ulong relativeFrame, InputRecordingDocument tail)
    {
        ArgumentNullException.ThrowIfNull(tail);
        if (ReferenceEquals(tail, this))
        {
            throw new ArgumentException("A recording cannot be spliced with itself.", nameof(tail));
        }

        if (tail._samples.Count == 0)
        {
            throw new ArgumentException("The rerecord tail has no samples.", nameof(tail));
        }

        ulong cutAbsolute = AbsoluteFrame(relativeFrame);
        ulong offsetShift = OffsetAtFrame(relativeFrame);
        ulong firstTailOffset = tail._samples[0].OffsetNanoseconds;
        ulong tailStart = tail.StartFrame;
        ulong tailEnd = tail.EndFrame > tailStart
            ? tail.EndFrame
            : tail._samples[^1].Frame > tailStart ? tail._samples[^1].Frame : tailStart;
        ulong tailSpan = tailEnd - tailStart;
        if (tailSpan > ulong.MaxValue - cutAbsolute)
        {
            throw new ArgumentException("The rerecord tail extends past the maximum frame.", nameof(tail));
        }

        foreach (InputRecordingMarker marker in tail._markers)
        {
            if (marker.Frame > ulong.MaxValue - relativeFrame)
            {
                throw new ArgumentException("A rerecord marker extends past the maximum frame.", nameof(tail));
            }
        }

        _samples.RemoveAll(sample => sample.Frame >= cutAbsolute);
        foreach (InputRecordingSample source in tail._samples)
        {
            ulong relativeTailFrame = source.Frame >= tailStart ? source.Frame - tailStart : 0;
            ulong targetFrame = cutAbsolute + relativeTailFrame;
            ulong tailOffset = source.OffsetNanoseconds > firstTailOffset
                ? source.OffsetNanoseconds - firstTailOffset
                : 0;
            ulong targetOffset = offsetShift > ulong.MaxValue - tailOffset
                ? ulong.MaxValue
                : offsetShift + tailOffset;
            InputRecordingSample sample = new(
                targetOffset,
                targetFrame,
                source.Pad1,
                source.Pad2,
                source.Pad3,
                source.Pad4);
            int index = FindSampleIndex(targetFrame);
            if (index >= 0)
            {
                _samples[index] = sample;
            }
            else
            {
                InsertSample(sample);
            }
        }

        ulong tailDuration = Math.Max(tail.EndOffsetNanoseconds, tail.LastOffsetNanoseconds);
        ulong tailEndOffset = tailDuration > firstTailOffset
            ? tailDuration - firstTailOffset
            : 0;
        EndFrame = cutAbsolute + tailSpan;
        EndOffsetNanoseconds = offsetShift > ulong.MaxValue - tailEndOffset
            ? ulong.MaxValue
            : offsetShift + tailEndOffset;

        _markers.RemoveAll(marker => marker.Frame >= relativeFrame);
        foreach (InputRecordingMarker marker in tail._markers)
        {
            _markers.Add(new InputRecordingMarker(relativeFrame + marker.Frame, marker.Label));
        }

        _markers.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
    }

    /// <summary>Writes the recording and its timeline sidecar.</summary>
    /// <param name="path">Destination <c>.xgin</c> path.</param>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath) ?? ".";
        _ = Directory.CreateDirectory(directory);
        string mainTemporary = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        string sidecarPath = SidecarPath(fullPath);
        string sidecarTemporary = sidecarPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            byte[] encoded = InputRecordingFile.Encode(this);
            using (var stream = new FileStream(
                       mainTemporary,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                stream.Write(encoded);
            }

            SaveSidecar(sidecarTemporary);
            File.Move(mainTemporary, fullPath, overwrite: true);
            File.Move(sidecarTemporary, sidecarPath, overwrite: true);
        }
        finally
        {
            TryDelete(mainTemporary);
            TryDelete(sidecarTemporary);
        }
    }

    private static void TryDelete(string path)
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
            // Best-effort cleanup of a failed temporary file.
        }
    }

    /// <summary>Writes the recording and reports I/O failures without throwing.</summary>
    /// <param name="path">Destination <c>.xgin</c> path.</param>
    /// <param name="problem">Why the save failed, if it did.</param>
    /// <returns>True when the recording was written.</returns>
    public bool TrySave(string path, out string problem)
    {
        try
        {
            Save(path);
            problem = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            problem = "The input recording could not be written: " + exception.Message;
            return false;
        }
    }

    private ulong AbsoluteFrame(ulong relativeFrame)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            relativeFrame,
            ulong.MaxValue - StartFrame);
        return StartFrame + relativeFrame;
    }

    private void ExtendEnd(ulong relativeFrame)
    {
        ulong absolute = AbsoluteFrame(relativeFrame);
        if (absolute > EndFrame)
        {
            EndFrame = absolute;
        }

        ulong offset = OffsetAtFrame(relativeFrame);
        if (offset > EndOffsetNanoseconds)
        {
            EndOffsetNanoseconds = offset;
        }
    }

    private int FindSampleIndex(ulong absoluteFrame)
    {
        int low = 0;
        int high = _samples.Count - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int comparison = _samples[middle].Frame.CompareTo(absoluteFrame);
            if (comparison == 0)
            {
                return middle;
            }

            if (comparison < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return -1;
    }

    private int FindPreviousSampleIndex(int index, ulong absoluteFrame)
    {
        for (int candidate = index - 1; candidate >= 0; candidate--)
        {
            if (_samples[candidate].Frame < absoluteFrame)
            {
                return candidate;
            }
        }

        return -1;
    }

    private void InsertSample(InputRecordingSample sample)
    {
        int index = 0;
        while (index < _samples.Count && _samples[index].Frame < sample.Frame)
        {
            index++;
        }

        if (index < _samples.Count && _samples[index].Frame == sample.Frame)
        {
            _samples[index] = sample;
        }
        else
        {
            _samples.Insert(index, sample);
        }
    }

    private void SaveSidecar(string temporaryPath)
    {
        var data = new InputRecordingSidecarData
        {
            StateSnapshot = StateSnapshotName,
            Markers = [.. _markers.Select(static marker => new InputRecordingSidecarMarker
            {
                Frame = marker.Frame,
                Label = marker.Label,
            })],
        };
        string json = JsonSerializer.Serialize(
            data,
            InputRecordingJsonContext.Default.InputRecordingSidecarData);
        using var stream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(json);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static void LoadSidecar(string path, InputRecordingDocument document)
    {
        string sidecarPath = SidecarPath(path);
        if (!File.Exists(sidecarPath))
        {
            return;
        }

        try
        {
            InputRecordingSidecarData? data = JsonSerializer.Deserialize(
                File.ReadAllText(sidecarPath),
                InputRecordingJsonContext.Default.InputRecordingSidecarData);
            if (data is null)
            {
                return;
            }

            document.StateSnapshotName = data.StateSnapshot ?? string.Empty;
            if (data.Markers is null)
            {
                return;
            }

            foreach (InputRecordingSidecarMarker? marker in data.Markers)
            {
                if (marker is null)
                {
                    continue;
                }

                document._markers.Add(new InputRecordingMarker(marker.Frame, marker.Label ?? string.Empty));
            }

            document._markers.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            // A damaged optional sidecar must not make the recording unusable.
        }
    }
}

internal sealed class InputRecordingSidecarData
{
    public int SchemaVersion { get; set; } = 1;

    public string? StateSnapshot { get; set; }

    public List<InputRecordingSidecarMarker?>? Markers { get; set; }
}

internal sealed class InputRecordingSidecarMarker
{
    public ulong Frame { get; set; }

    public string? Label { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(InputRecordingSidecarData))]
internal sealed partial class InputRecordingJsonContext : JsonSerializerContext
{
}
