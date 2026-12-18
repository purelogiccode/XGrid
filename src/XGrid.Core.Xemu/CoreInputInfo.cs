using System;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>Live input-recording and replay status from the core.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct CoreInputInfo : IEquatable<CoreInputInfo>
{
    /// <summary>Creates an input status snapshot.</summary>
    /// <param name="playState">Replay state.</param>
    /// <param name="isRecording">True while input recording is active.</param>
    /// <param name="playElapsedNanoseconds">Virtual time since replay started.</param>
    /// <param name="playFrame">Guest frame of the last applied sample.</param>
    /// <param name="playOffsetNanoseconds">Offset of the last applied sample.</param>
    /// <param name="recordEntries">Number of recorded samples.</param>
    public CoreInputInfo(
        CoreInputPlayState playState,
        bool isRecording,
        ulong playElapsedNanoseconds,
        ulong playFrame,
        ulong playOffsetNanoseconds,
        ulong recordEntries)
    {
        PlayState = playState;
        IsRecording = isRecording;
        PlayElapsedNanoseconds = playElapsedNanoseconds;
        PlayFrame = playFrame;
        PlayOffsetNanoseconds = playOffsetNanoseconds;
        RecordEntries = recordEntries;
    }

    /// <summary>Gets the replay state.</summary>
    public CoreInputPlayState PlayState { get; }

    /// <summary>Gets a value indicating whether input recording is active.</summary>
    public bool IsRecording { get; }

    /// <summary>Gets the virtual time elapsed since replay started.</summary>
    public ulong PlayElapsedNanoseconds { get; }

    /// <summary>Gets the guest frame of the last applied sample.</summary>
    public ulong PlayFrame { get; }

    /// <summary>Gets the virtual-time offset of the last applied sample.</summary>
    public ulong PlayOffsetNanoseconds { get; }

    /// <summary>Gets the number of samples in the active or last recording.</summary>
    public ulong RecordEntries { get; }

    /// <inheritdoc />
    public bool Equals(CoreInputInfo other)
    {
        return PlayState == other.PlayState
               && IsRecording == other.IsRecording
               && PlayElapsedNanoseconds == other.PlayElapsedNanoseconds
               && PlayFrame == other.PlayFrame
               && PlayOffsetNanoseconds == other.PlayOffsetNanoseconds
               && RecordEntries == other.RecordEntries;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
    {
        return obj is CoreInputInfo other && Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        return HashCode.Combine(
            PlayState,
            IsRecording,
            PlayElapsedNanoseconds,
            PlayFrame,
            PlayOffsetNanoseconds,
            RecordEntries);
    }

    /// <summary>Compares two status snapshots.</summary>
    /// <param name="left">First snapshot.</param>
    /// <param name="right">Second snapshot.</param>
    /// <returns>True when every field is equal.</returns>
    public static bool operator ==(CoreInputInfo left, CoreInputInfo right)
    {
        return left.Equals(right);
    }

    /// <summary>Compares two status snapshots.</summary>
    /// <param name="left">First snapshot.</param>
    /// <param name="right">Second snapshot.</param>
    /// <returns>True when any field differs.</returns>
    public static bool operator !=(CoreInputInfo left, CoreInputInfo right)
    {
        return !left.Equals(right);
    }
}

/// <summary>Hash of one presented core frame.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct CoreFrameHash : IEquatable<CoreFrameHash>
{
    /// <summary>Creates a frame hash.</summary>
    /// <param name="frameCount">Guest frame counter when the frame was hashed.</param>
    /// <param name="hash">FNV-1a hash of the RGB picture.</param>
    /// <param name="width">Picture width in pixels.</param>
    /// <param name="height">Picture height in pixels.</param>
    public CoreFrameHash(ulong frameCount, uint hash, uint width, uint height)
    {
        FrameCount = frameCount;
        Hash = hash;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the guest frame counter when the frame was hashed.</summary>
    public ulong FrameCount { get; }

    /// <summary>Gets the FNV-1a hash of the core frame's RGB pixels.</summary>
    public uint Hash { get; }

    /// <summary>Gets the picture width in pixels.</summary>
    public uint Width { get; }

    /// <summary>Gets the picture height in pixels.</summary>
    public uint Height { get; }

    /// <inheritdoc />
    public bool Equals(CoreFrameHash other)
    {
        return FrameCount == other.FrameCount
               && Hash == other.Hash
               && Width == other.Width
               && Height == other.Height;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
    {
        return obj is CoreFrameHash other && Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        return HashCode.Combine(FrameCount, Hash, Width, Height);
    }

    /// <summary>Compares two frame hashes.</summary>
    /// <param name="left">First hash.</param>
    /// <param name="right">Second hash.</param>
    /// <returns>True when every field is equal.</returns>
    public static bool operator ==(CoreFrameHash left, CoreFrameHash right)
    {
        return left.Equals(right);
    }

    /// <summary>Compares two frame hashes.</summary>
    /// <param name="left">First hash.</param>
    /// <param name="right">Second hash.</param>
    /// <returns>True when any field differs.</returns>
    public static bool operator !=(CoreFrameHash left, CoreFrameHash right)
    {
        return !left.Equals(right);
    }
}
