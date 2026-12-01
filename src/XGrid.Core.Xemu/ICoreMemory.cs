using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Guest physical RAM access for tools such as trainers, achievement watchers
/// and save editors. The core validates every range against its RAM size and
/// applies the work on its main loop; the shell never touches emulator memory
/// directly.
/// </summary>
/// <remarks>
/// Reads, writes and hashes block until the core's main loop services them, so
/// call them from a background thread rather than the UI thread. A single read
/// or write is limited to 1 MiB; hashing may cover a larger range.
/// </remarks>
public interface ICoreMemory
{
    /// <summary>Gets the guest RAM size in bytes, or 0 when unavailable.</summary>
    uint RamSize { get; }

    /// <summary>
    /// Reads guest physical RAM.
    /// </summary>
    /// <param name="address">Guest physical address.</param>
    /// <param name="destination">Buffer that receives the bytes.</param>
    /// <param name="problem">Receives the reason when the read fails.</param>
    /// <returns>True when the core read the range.</returns>
    bool TryRead(uint address, byte[] destination, out string problem);

    /// <summary>
    /// Writes guest physical RAM.
    /// </summary>
    /// <param name="address">Guest physical address.</param>
    /// <param name="data">Bytes to write.</param>
    /// <param name="problem">Receives the reason when the write fails.</param>
    /// <returns>True when the core wrote the range.</returns>
    bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem);

    /// <summary>
    /// Computes a stable 32-bit hash of a guest RAM range. A caller can poll
    /// this and compare successive values to detect changes.
    /// </summary>
    /// <param name="address">Guest physical address.</param>
    /// <param name="size">Number of bytes to hash.</param>
    /// <param name="hash">Receives the hash on success.</param>
    /// <param name="problem">Receives the reason when hashing fails.</param>
    /// <returns>True when the core hashed the range.</returns>
    bool TryHash(uint address, uint size, out uint hash, out string problem);
}
