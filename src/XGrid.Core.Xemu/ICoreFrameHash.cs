namespace XGrid.Core.Xemu;

/// <summary>
/// Core-owned frame hashing for deterministic replay checks. The core reads
/// its own picture and returns only the hash and geometry; the shell never
/// receives a frame.
/// </summary>
public interface ICoreFrameHash
{
    /// <summary>Requests the hash of the next presented core frame.</summary>
    /// <param name="frame">Receives the frame hash.</param>
    /// <param name="problem">Why the hash failed, if it did.</param>
    /// <returns>True when the core hashed a presented frame.</returns>
    bool TryGetFrameHash(out CoreFrameHash frame, out string problem);
}
