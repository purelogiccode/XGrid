using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Hashes captured at the same replayed timeline point. Comparing two checks
/// pins deterministic replay: the guest RAM hash and the core frame hash must
/// both match.
/// </summary>
public sealed class TasDeterminismCheck
{
    /// <summary>Creates a deterministic replay hash pair.</summary>
    /// <param name="timelineFrame">Relative timeline frame where it was captured.</param>
    /// <param name="memoryHash">FNV-1a hash of guest RAM.</param>
    /// <param name="frameHash">Core-side picture hash.</param>
    public TasDeterminismCheck(
        ulong timelineFrame,
        uint memoryHash,
        CoreFrameHash frameHash)
    {
        TimelineFrame = timelineFrame;
        MemoryHash = memoryHash;
        FrameHash = frameHash;
    }

    /// <summary>Gets the relative timeline frame where the hashes were captured.</summary>
    public ulong TimelineFrame { get; }

    /// <summary>Gets the guest RAM hash.</summary>
    public uint MemoryHash { get; }

    /// <summary>Gets the core-side picture hash.</summary>
    public CoreFrameHash FrameHash { get; }

    /// <summary>Explains why two replay checks differ, or returns null when equal.</summary>
    /// <param name="other">The other replay check.</param>
    /// <returns>A mismatch description, or null when deterministic.</returns>
    public string? DescribeMatch(TasDeterminismCheck other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (TimelineFrame != other.TimelineFrame)
        {
            return $"the checks were taken at different frames ({TimelineFrame} and {other.TimelineFrame})";
        }

        if (MemoryHash != other.MemoryHash)
        {
            return $"the guest RAM hashes differ (0x{MemoryHash:X8} and 0x{other.MemoryHash:X8})";
        }

        if (FrameHash.Hash != other.FrameHash.Hash
            || FrameHash.Width != other.FrameHash.Width
            || FrameHash.Height != other.FrameHash.Height)
        {
            return $"the core frame hashes differ (0x{FrameHash.Hash:X8} {FrameHash.Width}x{FrameHash.Height} and 0x{other.FrameHash.Hash:X8} {other.FrameHash.Width}x{other.FrameHash.Height})";
        }

        /*
         * FrameHash.FrameCount is the core's monotonic flip counter, not part
         * of the saved machine state; it differs between two replays from the
         * same state. The frame content hash and geometry are what must match.
         */

        return null;
    }
}
