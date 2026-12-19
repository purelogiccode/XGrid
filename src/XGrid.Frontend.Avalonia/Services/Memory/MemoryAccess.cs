using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services.Memory;

/// <summary>
/// Validated guest-RAM transfers used by the memory workbench. Every call
/// talks to the separate core over <see cref="ICoreMemory"/> and enforces the
/// core's RAM-only address window and 1 MiB per-transfer limit. The methods
/// block on the core main loop, so callers must run them off the UI thread.
/// </summary>
internal static class MemoryAccess
{
    /// <summary>Largest single read or write the core accepts.</summary>
    public const int MaxTransferBytes = 1024 * 1024;

    /// <summary>Largest direct write accepted from the workbench UI.</summary>
    public const int MaxDirectWriteBytes = MaxTransferBytes;

    /// <summary>Maximum number of entries kept in one watch list.</summary>
    public const int MaxWatchEntries = 64;

    /// <summary>Interval between polling writes for frozen entries.</summary>
    public const int FreezePollIntervalMs = 200;

    /// <summary>Interval between watch-value reads.</summary>
    public const int WatchReadIntervalMs = 600;

    /// <summary>Interval between live hex-viewer refreshes.</summary>
    public const int HexRefreshIntervalMs = 350;

    /// <summary>Number of bytes shown on one hex-viewer page.</summary>
    public const int HexViewBytes = 256;

    /// <summary>
    /// Validates a guest physical range against the core-reported RAM size.
    /// Device and MMIO windows are never reachable through these commands.
    /// </summary>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="address">Guest physical address.</param>
    /// <param name="size">Number of bytes.</param>
    /// <param name="problem">Receives the refusal reason.</param>
    /// <returns>True when the complete range lies inside guest RAM.</returns>
    public static bool ValidateRange(
        uint ramSize,
        uint address,
        uint size,
        out string problem)
    {
        if (ramSize == 0)
        {
            problem = "The core did not report a guest RAM size.";
            return false;
        }

        if (size == 0)
        {
            problem = "The memory range is empty.";
            return false;
        }

        ulong end = (ulong)address + size;
        if (address >= ramSize || end > ramSize)
        {
            problem = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"Address 0x{address:X8} with length {size} is outside guest RAM (0x{ramSize:X8} bytes); MMIO and device windows are not accessible.");
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>
    /// Reads guest RAM in chunks of at most 1 MiB and copies them into
    /// <paramref name="destination"/>.
    /// </summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="address">Guest physical address.</param>
    /// <param name="destination">Destination buffer.</param>
    /// <param name="problem">Receives the refusal or core failure reason.</param>
    /// <returns>True when the complete range was read.</returns>
    public static bool TryReadRange(
        ICoreMemory memory,
        uint ramSize,
        uint address,
        byte[] destination,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length == 0)
        {
            problem = string.Empty;
            return true;
        }

        if (!ValidateRange(ramSize, address, (uint)destination.Length, out problem))
        {
            return false;
        }

        if (destination.Length <= MaxTransferBytes)
        {
            return memory.TryRead(address, destination, out problem);
        }

        for (int offset = 0; offset < destination.Length; offset += MaxTransferBytes)
        {
            int length = Math.Min(MaxTransferBytes, destination.Length - offset);
            uint chunkAddress = unchecked(address + (uint)offset);
            byte[] chunk = new byte[length];
            if (!memory.TryRead(chunkAddress, chunk, out problem))
            {
                return false;
            }

            Buffer.BlockCopy(chunk, 0, destination, offset, length);
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>
    /// Writes guest RAM in chunks of at most 1 MiB.
    /// </summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="address">Guest physical address.</param>
    /// <param name="data">Bytes to write.</param>
    /// <param name="problem">Receives the refusal or core failure reason.</param>
    /// <returns>True when every chunk was accepted by the core.</returns>
    public static bool TryWriteRange(
        ICoreMemory memory,
        uint ramSize,
        uint address,
        ReadOnlySpan<byte> data,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (data.Length == 0)
        {
            problem = string.Empty;
            return true;
        }

        if (!ValidateRange(ramSize, address, (uint)data.Length, out problem))
        {
            return false;
        }

        for (int offset = 0; offset < data.Length; offset += MaxTransferBytes)
        {
            int length = Math.Min(MaxTransferBytes, data.Length - offset);
            uint chunkAddress = unchecked(address + (uint)offset);
            if (!memory.TryWrite(chunkAddress, data.Slice(offset, length), out problem))
            {
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>Reads one watch value from guest RAM.</summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="address">Guest physical address.</param>
    /// <param name="width">Value width in bytes: 1, 2 or 4.</param>
    /// <param name="value">Receives the little-endian value bytes.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when the value was read.</returns>
    public static bool TryReadValue(
        ICoreMemory memory,
        uint ramSize,
        uint address,
        int width,
        out byte[] value,
        out string problem)
    {
        value = [];
        if (!MemoryValue.IsSupportedWidth(width))
        {
            problem = "Watch values must be 1, 2 or 4 bytes wide.";
            return false;
        }

        byte[] buffer = new byte[width];
        if (!TryReadRange(memory, ramSize, address, buffer, out problem))
        {
            return false;
        }

        value = buffer;
        return true;
    }
}

/// <summary>A frozen or observed watch entry captured for one background poll.</summary>
internal sealed class MemoryWatchSnapshot
{
    /// <summary>Gets the guest physical address.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the value width in bytes.</summary>
    public required int Width { get; init; }

    /// <summary>Gets a value indicating whether the entry is frozen.</summary>
    public required bool Frozen { get; init; }

    /// <summary>Gets the bytes written when the entry is frozen.</summary>
    public required byte[] FrozenValue { get; init; }
}

/// <summary>The result of reading one watch value.</summary>
internal sealed class MemoryWatchReadResult
{
    /// <summary>Gets the guest physical address.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the value width in bytes.</summary>
    public required int Width { get; init; }

    /// <summary>Gets the current bytes, or an empty array when the read failed.</summary>
    public required byte[] Value { get; init; }

    /// <summary>Gets the core failure reason, or an empty string.</summary>
    public required string Problem { get; init; }
}

/// <summary>A frozen watch whose polling write was refused by the core.</summary>
internal sealed class MemoryWatchFreezeFailure
{
    /// <summary>Gets the guest physical address.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the value width in bytes.</summary>
    public required int Width { get; init; }

    /// <summary>Gets the core failure reason.</summary>
    public required string Problem { get; init; }
}

/// <summary>The writes and reads produced by one polling pass.</summary>
internal sealed class MemoryWatchPollResult
{
    /// <summary>Gets a batch-level problem, or an empty string.</summary>
    public string Problem { get; set; } = string.Empty;

    /// <summary>Gets the values read during the pass.</summary>
    public List<MemoryWatchReadResult> Values { get; } = [];

    /// <summary>Gets the frozen entries whose writes the core refused.</summary>
    public List<MemoryWatchFreezeFailure> FreezeFailures { get; } = [];
}

/// <summary>
/// Pure background work for watch-list polling and freeze writes. The shell
/// uses polling writes as the first version: each frozen entry is re-written
/// every 200 ms, and the channel cost is bounded by the 64-entry watch limit.
/// </summary>
internal static class MemoryWatchOperations
{
    /// <summary>Re-writes frozen entries and optionally reads watch values.</summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="watches">Watch snapshots captured on the UI thread.</param>
    /// <param name="writeFreezes">True to write frozen entries.</param>
    /// <param name="readWatches">True to read current watch values.</param>
    /// <param name="shouldContinue">Optional cancellation check between entries.</param>
    /// <returns>The poll result.</returns>
    public static MemoryWatchPollResult Poll(
        ICoreMemory memory,
        IReadOnlyList<MemoryWatchSnapshot> watches,
        bool writeFreezes,
        bool readWatches,
        Func<bool>? shouldContinue = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(watches);
        var result = new MemoryWatchPollResult();
        if (!writeFreezes && !readWatches)
        {
            return result;
        }

        uint ramSize = memory.RamSize;
        if (ramSize == 0)
        {
            result.Problem = "The core did not report a guest RAM size.";
            return result;
        }

        if (writeFreezes)
        {
            foreach (MemoryWatchSnapshot watch in watches)
            {
                if (!watch.Frozen || !MemoryValue.IsSupportedWidth(watch.Width))
                {
                    continue;
                }

                if (shouldContinue is not null && !shouldContinue())
                {
                    break;
                }

                if (!MemoryAccess.TryWriteRange(
                        memory,
                        ramSize,
                        watch.Address,
                        watch.FrozenValue,
                        out string problem))
                {
                    result.FreezeFailures.Add(new MemoryWatchFreezeFailure
                    {
                        Address = watch.Address,
                        Width = watch.Width,
                        Problem = problem,
                    });
                }
            }
        }

        if (readWatches)
        {
            foreach (MemoryWatchSnapshot watch in watches)
            {
                if (shouldContinue is not null && !shouldContinue())
                {
                    break;
                }

                if (MemoryAccess.TryReadValue(
                        memory,
                        ramSize,
                        watch.Address,
                        watch.Width,
                        out byte[] value,
                        out string problem))
                {
                    result.Values.Add(new MemoryWatchReadResult
                    {
                        Address = watch.Address,
                        Width = watch.Width,
                        Value = value,
                        Problem = string.Empty,
                    });
                }
                else
                {
                    result.Values.Add(new MemoryWatchReadResult
                    {
                        Address = watch.Address,
                        Width = watch.Width,
                        Value = [],
                        Problem = problem,
                    });
                }
            }
        }

        return result;
    }
}
