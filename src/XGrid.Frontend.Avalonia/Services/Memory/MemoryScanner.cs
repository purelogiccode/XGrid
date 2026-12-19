using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services.Memory;

/// <summary>One candidate address returned by a value scan.</summary>
internal sealed class MemoryScanCandidate
{
    /// <summary>Gets the guest physical address.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the value bytes observed at the address.</summary>
    public required byte[] Value { get; init; }
}

/// <summary>Kind of pattern search held by a scan state.</summary>
internal enum MemoryScanKind
{
    /// <summary>1, 2 or 4 byte little-endian values.</summary>
    Values,

    /// <summary>UTF-8 / ASCII text.</summary>
    TextUtf8,

    /// <summary>UTF-16 little-endian text.</summary>
    TextUtf16Le,
}

/// <summary>
/// The retained result of the most recent scan: candidate addresses, their
/// previously observed values and the hash of each chunk that holds them.
/// </summary>
internal sealed class MemoryScanState
{
    /// <summary>Gets the pattern kind.</summary>
    public MemoryScanKind Kind { get; init; } = MemoryScanKind.Values;

    /// <summary>Gets a value indicating whether this is a text scan.</summary>
    public bool IsText => Kind != MemoryScanKind.Values;

    /// <summary>Gets the pattern width in bytes.</summary>
    public int Width { get; init; }

    /// <summary>Gets the candidates in ascending address order.</summary>
    public required IReadOnlyList<MemoryScanCandidate> Candidates { get; init; }

    /// <summary>Gets the hash last observed for each chunk that has candidates.</summary>
    public required IReadOnlyDictionary<uint, uint> ChunkHashes { get; init; }

    /// <summary>Gets a value indicating whether the candidate list reached its cap.</summary>
    public bool Capped { get; init; }
}

/// <summary>Progress of one scan, measured in bytes for first scans or chunks for next scans.</summary>
/// <param name="Completed">Completed bytes or chunks.</param>
/// <param name="Total">Total bytes or chunks.</param>
internal sealed record MemoryScanProgress(long Completed, long Total)
{
    /// <summary>Gets the completion percentage, 0 to 100.</summary>
    public int Percent => Total <= 0
        ? 100
        : (int)Math.Clamp((Completed * 100) / Total, 0, 100);
}

/// <summary>The outcome of one scan or filter pass.</summary>
internal sealed class MemoryScanResult
{
    /// <summary>Gets a value indicating whether the scan completed.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>Gets the failure reason, or an empty string.</summary>
    public string Problem { get; init; } = string.Empty;

    /// <summary>Gets the retained scan state, or null on failure.</summary>
    public MemoryScanState? State { get; init; }
}

/// <summary>
/// Scans guest RAM for 1, 2 or 4 byte values or for UTF-8/UTF-16LE text in
/// chunks of at most 1 MiB. First scans find exact matches; next scans filter
/// candidates by an exact value or by a value change. Next scans hash each
/// candidate chunk first and skip unchanged chunks instead of reading them
/// again, using the core's polling hash command as intended.
/// </summary>
internal static class MemoryScanner
{
    /// <summary>Maximum candidates retained in one scan.</summary>
    public const int MaxCandidates = 4096;

    /// <summary>Largest numeric value pattern supported by a scan.</summary>
    public const int MaxPatternBytes = 4;

    /// <summary>
    /// Chunk stride leaves room for the pattern overlap, so every read and hash
    /// stays at or below the core's 1 MiB transfer limit even across boundaries.
    /// </summary>
    private static int StrideForWidth(int width)
    {
        int overlap = Math.Max(MaxPatternBytes, width - 1);
        return MemoryAccess.MaxTransferBytes - overlap;
    }

    private static bool IsSupportedPattern(MemoryScanKind kind, int width)
    {
        return kind == MemoryScanKind.Values
            ? width is >= 1 and <= MaxPatternBytes
            : width is >= 1 and <= MemoryValue.MaxStringBytes;
    }

    /// <summary>Starts a new scan for every address holding the exact value.</summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="pattern">Little-endian value bytes, 1 to 4 bytes long.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <returns>The scan result.</returns>
    public static MemoryScanResult FirstExact(
        ICoreMemory memory,
        uint ramSize,
        ReadOnlySpan<byte> pattern,
        CancellationToken cancellationToken,
        Action<MemoryScanProgress>? progress = null)
    {
        return FirstPattern(
            memory,
            ramSize,
            MemoryScanKind.Values,
            pattern,
            progress,
            cancellationToken);
    }

    /// <summary>Starts a new scan for every address holding the exact text bytes.</summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="kind">Text encoding: UTF-8 or UTF-16LE.</param>
    /// <param name="pattern">Encoded text bytes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <returns>The scan result.</returns>
    public static MemoryScanResult FirstText(
        ICoreMemory memory,
        uint ramSize,
        MemoryScanKind kind,
        ReadOnlySpan<byte> pattern,
        CancellationToken cancellationToken,
        Action<MemoryScanProgress>? progress = null)
    {
        if (kind == MemoryScanKind.Values)
        {
            return Failure("Text scans must use UTF-8 or UTF-16LE.");
        }

        return FirstPattern(memory, ramSize, kind, pattern, progress, cancellationToken);
    }

    private static MemoryScanResult FirstPattern(
        ICoreMemory memory,
        uint ramSize,
        MemoryScanKind kind,
        ReadOnlySpan<byte> pattern,
        Action<MemoryScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memory);
        int width = pattern.Length;
        if (!IsSupportedPattern(kind, width))
        {
            return Failure(kind == MemoryScanKind.Values
                ? "Scan values must be 1, 2 or 4 bytes wide."
                : "Text scan patterns must be 1 to 256 bytes long.");
        }

        if (ramSize == 0)
        {
            return Failure("The core did not report a guest RAM size.");
        }

        if (ramSize < (uint)width)
        {
            return new MemoryScanResult
            {
                Succeeded = true,
                State = new MemoryScanState
                {
                    Kind = kind,
                    Width = width,
                    Candidates = [],
                    ChunkHashes = new Dictionary<uint, uint>(),
                },
            };
        }

        int stride = StrideForWidth(width);
        var candidates = new List<MemoryScanCandidate>();
        var hashes = new Dictionary<uint, uint>();
        bool capped = false;
        byte[] patternBytes = pattern.ToArray();
        uint lastStartExclusive = ramSize - (uint)width + 1;
        byte[]? buffer = null;
        uint chunkStart = 0;
        while (chunkStart < ramSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong available = (ulong)ramSize - chunkStart;
            int readLength = (int)Math.Min(
                (ulong)stride + (uint)(width - 1),
                available);
            buffer = EnsureBuffer(buffer, readLength);

            if (!memory.TryHash(chunkStart, (uint)readLength, out uint hash, out string problem))
            {
                return Failure(problem);
            }

            if (!memory.TryRead(chunkStart, buffer, out problem))
            {
                return Failure(problem);
            }

            ulong nextChunk = (ulong)chunkStart + (uint)stride;
            ulong maxStartExclusive = Math.Min(nextChunk, lastStartExclusive);
            bool chunkHasCandidate = false;
            if (chunkStart < maxStartExclusive)
            {
                int endOffset = (int)(maxStartExclusive - chunkStart);
                for (int offset = 0; offset < endOffset; offset++)
                {
                    if ((offset & 0xFFFF) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (!buffer.AsSpan(offset, width).SequenceEqual(pattern))
                    {
                        continue;
                    }

                    chunkHasCandidate = true;
                    candidates.Add(new MemoryScanCandidate
                    {
                        Address = chunkStart + (uint)offset,
                        Value = patternBytes,
                    });
                    if (candidates.Count >= MaxCandidates)
                    {
                        capped = true;
                        break;
                    }
                }
            }

            if (chunkHasCandidate)
            {
                hashes[chunkStart] = hash;
            }

            progress?.Invoke(new MemoryScanProgress(
                Math.Min(ramSize, (long)nextChunk),
                ramSize));
            if (capped || nextChunk >= ramSize)
            {
                break;
            }

            chunkStart = (uint)nextChunk;
        }

        return new MemoryScanResult
        {
            Succeeded = true,
            State = new MemoryScanState
            {
                Kind = kind,
                Width = width,
                Candidates = candidates,
                ChunkHashes = hashes,
                Capped = capped,
            },
        };
    }

    /// <summary>Filters candidates to those that still hold the exact value.</summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="previous">State returned by the previous scan.</param>
    /// <param name="pattern">Little-endian value bytes of the same width.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <returns>The filtered scan result.</returns>
    public static MemoryScanResult NextExact(
        ICoreMemory memory,
        uint ramSize,
        MemoryScanState previous,
        ReadOnlySpan<byte> pattern,
        CancellationToken cancellationToken,
        Action<MemoryScanProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(previous);
        if (pattern.Length != previous.Width)
        {
            return Failure(previous.IsText
                ? "The next scan must use the same text length as the first scan."
                : "The next scan must use the same value width as the first scan.");
        }

        return Filter(
            memory,
            ramSize,
            previous,
            pattern.ToArray(),
            exact: true,
            progress,
            cancellationToken);
    }

    /// <summary>Filters candidates to those whose value changed since the previous scan.</summary>
    /// <param name="memory">Running core memory channel.</param>
    /// <param name="ramSize">Guest RAM size reported by the core.</param>
    /// <param name="previous">State returned by the previous scan.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <returns>The filtered scan result.</returns>
    public static MemoryScanResult NextChanged(
        ICoreMemory memory,
        uint ramSize,
        MemoryScanState previous,
        CancellationToken cancellationToken,
        Action<MemoryScanProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(previous);
        return Filter(
            memory,
            ramSize,
            previous,
            pattern: [],
            exact: false,
            progress,
            cancellationToken);
    }

    private static MemoryScanResult Filter(
        ICoreMemory memory,
        uint ramSize,
        MemoryScanState previous,
        byte[] pattern,
        bool exact,
        Action<MemoryScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (ramSize == 0)
        {
            return Failure("The core did not report a guest RAM size.");
        }

        int width = previous.Width;
        if (!IsSupportedPattern(previous.Kind, width))
        {
            return Failure(previous.IsText
                ? "Text scan patterns must be 1 to 256 bytes long."
                : "Scan values must be 1, 2 or 4 bytes wide.");
        }

        if (previous.Candidates.Count == 0)
        {
            return new MemoryScanResult
            {
                Succeeded = true,
                State = new MemoryScanState
                {
                    Kind = previous.Kind,
                    Width = width,
                    Candidates = [],
                    ChunkHashes = new Dictionary<uint, uint>(),
                    Capped = previous.Capped,
                },
            };
        }

        int stride = StrideForWidth(width);
        ulong strideValue = (uint)stride;
        var groups = new Dictionary<uint, List<MemoryScanCandidate>>();
        foreach (MemoryScanCandidate candidate in previous.Candidates)
        {
            uint chunkStart = (uint)((candidate.Address / strideValue) * strideValue);
            if (!groups.TryGetValue(chunkStart, out List<MemoryScanCandidate>? list))
            {
                list = [];
                groups[chunkStart] = list;
            }

            list.Add(candidate);
        }

        uint[] chunkStarts = groups.Keys.OrderBy(static key => key).ToArray();
        var kept = new List<MemoryScanCandidate>(previous.Candidates.Count);
        var hashes = new Dictionary<uint, uint>();
        byte[]? buffer = null;
        long completedChunks = 0;
        foreach (uint chunkStart in chunkStarts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong available = (ulong)ramSize - chunkStart;
            int readLength = (int)Math.Min(
                (ulong)stride + (uint)(width - 1),
                available);
            if (!memory.TryHash(chunkStart, (uint)readLength, out uint newHash, out string problem))
            {
                return Failure(problem);
            }

            List<MemoryScanCandidate> chunkCandidates = groups[chunkStart];
            bool hashUnchanged = previous.ChunkHashes.TryGetValue(chunkStart, out uint oldHash)
                                 && oldHash == newHash;
            bool chunkKeptAny = false;
            if (hashUnchanged)
            {
                if (exact)
                {
                    foreach (MemoryScanCandidate candidate in chunkCandidates)
                    {
                        if (!candidate.Value.AsSpan().SequenceEqual(pattern))
                        {
                            continue;
                        }

                        kept.Add(new MemoryScanCandidate
                        {
                            Address = candidate.Address,
                            Value = pattern,
                        });
                        chunkKeptAny = true;
                    }
                }
            }
            else
            {
                buffer = EnsureBuffer(buffer, readLength);
                if (!memory.TryRead(chunkStart, buffer, out problem))
                {
                    return Failure(problem);
                }

                foreach (MemoryScanCandidate candidate in chunkCandidates)
                {
                    int offset = (int)(candidate.Address - chunkStart);
                    ReadOnlySpan<byte> current = buffer.AsSpan(offset, width);
                    if (exact)
                    {
                        if (!current.SequenceEqual(pattern))
                        {
                            continue;
                        }

                        kept.Add(new MemoryScanCandidate
                        {
                            Address = candidate.Address,
                            Value = pattern,
                        });
                        chunkKeptAny = true;
                    }
                    else
                    {
                        if (current.SequenceEqual(candidate.Value))
                        {
                            continue;
                        }

                        kept.Add(new MemoryScanCandidate
                        {
                            Address = candidate.Address,
                            Value = current.ToArray(),
                        });
                        chunkKeptAny = true;
                    }
                }
            }

            if (chunkKeptAny)
            {
                hashes[chunkStart] = newHash;
            }

            completedChunks++;
            progress?.Invoke(new MemoryScanProgress(completedChunks, chunkStarts.Length));
        }

        return new MemoryScanResult
        {
            Succeeded = true,
            State = new MemoryScanState
            {
                Kind = previous.Kind,
                Width = width,
                Candidates = kept,
                ChunkHashes = hashes,
                Capped = previous.Capped,
            },
        };
    }

    private static byte[] EnsureBuffer(byte[]? buffer, int length)
    {
        return buffer is not null && buffer.Length == length ? buffer : new byte[length];
    }

    private static MemoryScanResult Failure(string problem)
    {
        return new MemoryScanResult
        {
            Succeeded = false,
            Problem = problem,
        };
    }
}
