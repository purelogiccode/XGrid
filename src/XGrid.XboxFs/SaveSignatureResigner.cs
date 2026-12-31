using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace XGrid.XboxFs;

/// <summary>One in-memory save or metadata file of a single save directory.</summary>
/// <param name="Name">File name without a directory.</param>
/// <param name="Data">Mutable file bytes.</param>
internal sealed record SaveSigningFile(string Name, byte[] Data);

/// <summary>Signature work performed on one directory of signed save files.</summary>
internal sealed class SaveSigningOutcome
{
    public int Resigned { get; set; }

    public int ContentMetaResigned { get; set; }

    public int UnsignedFiles { get; set; }

    public int ReencryptedFiles { get; set; }
}

/// <summary>
/// Finds and replaces the save signatures of one directory group. The file
/// layouts and signature positions follow the documented Xbox save-system
/// behaviour: roaming signatures use a title key, console-locked signatures
/// add the HD key, and ContentMeta.xbx carries its own HD-key signature.
/// </summary>
internal static class SaveSignatureResigner
{
    internal const int MaxSignedFileBytes = 128 * 1024 * 1024;
    private const int SignatureBytes = 20;
    private const int MaxSidecarBytes = 4096;
    private const int DeepFileBytes = 1024 * 1024;
    private const ulong DeepByteBudget = 2UL << 30;

    private static readonly string[] MetadataNames =
    [
        "titlemeta.xbx",
        "titleimage.xbx",
        "savemeta.xbx",
        "saveimage.xbx",
    ];

    public static SaveSigningOutcome ResignDirectory(
        IReadOnlyList<SaveSigningFile> files,
        uint titleId,
        XboxHmacKey? sourceTitleKey,
        XboxHmacKey? destinationTitleKey,
        XboxHmacKey? sourceHdKey,
        XboxHmacKey destinationHdKey,
        bool recryptMacBoundSave = false,
        byte[]? sourceMac = null,
        byte[]? destinationMac = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(destinationHdKey);
        var outcome = new SaveSigningOutcome();
        var hits = new List<SignatureHit>();
        ulong deepBudget = DeepByteBudget;

        for (int fileIndex = 0; fileIndex < files.Count; fileIndex++)
        {
            SaveSigningFile file = files[fileIndex];
            string baseName = file.Name;
            if (baseName.Equals("ContentMeta.xbx", StringComparison.OrdinalIgnoreCase))
            {
                if (ResignContentMeta(file.Data, destinationHdKey, markInstalled: false))
                {
                    outcome.ContentMetaResigned++;
                }

                continue;
            }

            if (IsMetadataName(baseName) || file.Data.Length <= SignatureBytes)
            {
                continue;
            }

            if (sourceTitleKey is null || destinationTitleKey is null)
            {
                continue;
            }

            if (file.Data.Length > MaxSignedFileBytes)
            {
                outcome.UnsignedFiles++;
                continue;
            }

            byte[] data = file.Data;
            int headerStart = hits.Count;
            bool found = FindPrimary(
                files,
                fileIndex,
                data,
                sourceTitleKey,
                sourceHdKey,
                out SignatureHit primary);

            int headerCount = AddHeaderSignatures(
                fileIndex,
                data,
                sourceTitleKey,
                sourceHdKey,
                found ? primary : null,
                hits);

            int left = 3;
            for (int i = headerStart; i < headerStart + headerCount; i++)
            {
                int added = AddBlockSignatures(
                    fileIndex,
                    data,
                    sourceTitleKey,
                    sourceHdKey,
                    hits[i].Offset,
                    hits,
                    left);
                left -= added;
            }

            int specialCount = 0;
            if (!found && headerCount == 0)
            {
                specialCount = AddErfSignatures(
                    files,
                    fileIndex,
                    data,
                    sourceTitleKey,
                    sourceHdKey,
                    hits);
            }

            if (!found && headerCount == 0 && specialCount == 0)
            {
                int blocks = AddBlockChain(fileIndex, data, sourceTitleKey, sourceHdKey, hits);
                specialCount += blocks;
            }

            int chainCount = 0;
            for (int i = 0; i < headerCount && chainCount == 0; i++)
            {
                chainCount = AddHeaderChain(
                    fileIndex,
                    data,
                    sourceTitleKey,
                    sourceHdKey,
                    hits[headerStart + i].Offset,
                    hits);
            }

            _ = chainCount;

            if (!found && headerCount == 0 && specialCount == 0)
            {
                found = FindZeroed(fileIndex, data, sourceTitleKey, sourceHdKey, out primary)
                        || FindWide(fileIndex, data, sourceTitleKey, sourceHdKey, out primary);
            }

            if (!found && specialCount == 0 && hits.Count == headerStart + headerCount)
            {
                specialCount += AddDeepSignatures(
                    fileIndex,
                    data,
                    sourceTitleKey,
                    sourceHdKey,
                    hits,
                    max: 4,
                    ref deepBudget);
            }

            if (found)
            {
                hits.Add(primary);
            }
            else if (headerCount == 0 && specialCount == 0)
            {
                outcome.UnsignedFiles++;
                continue;
            }

            if (found
                && recryptMacBoundSave
                && IsMacBoundSave(titleId, baseName)
                && sourceMac is { Length: 6 }
                && destinationMac is { Length: 6 })
            {
                if (SaveMacCrypto.Recrypt(titleId, baseName, data, sourceMac, destinationMac))
                {
                    outcome.ReencryptedFiles++;
                }
            }
        }

        if (hits.Count > 0)
        {
            outcome.Resigned += ApplyHits(
                files,
                destinationTitleKey!,
                destinationHdKey,
                hits);
        }

        return outcome;
    }

    private static bool IsMetadataName(string name)
    {
        foreach (string metadata in MetadataNames)
        {
            if (name.Equals(metadata, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMacBoundSave(uint titleId, string baseName)
    {
        return titleId == 0x54430006u
               && baseName.Equals("ups.dat", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ResignContentMetaFile(
        byte[] data,
        XboxHmacKey destinationHdKey,
        bool markInstalled = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(destinationHdKey);
        return ResignContentMeta(data, destinationHdKey, markInstalled);
    }

    private static bool ResignContentMeta(
        byte[] data,
        XboxHmacKey destinationHdKey,
        bool markInstalled)
    {
        if (data.Length < 0x28)
        {
            return false;
        }

        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x18, 4));
        if (headerSize <= 0x14 || headerSize > data.Length)
        {
            return false;
        }

        bool changed = false;
        if (markInstalled && data.AsSpan(0x14, 4).SequenceEqual("XCSF"u8))
        {
            if ((data[0x20] & 1) == 0)
            {
                data[0x20] |= 1;
                changed = true;
            }
        }

        byte[] titleId = data.AsSpan(0x24, 4).ToArray();
        byte[] contentKey = destinationHdKey.Compute(titleId);
        XboxHmacKey key = XboxHmacKey.FromKey(contentKey);
        byte[] signature = key.Compute(data.AsSpan(0x14, (int)headerSize - 0x14));
        if (data.AsSpan(0, SignatureBytes).SequenceEqual(signature))
        {
            return changed;
        }

        signature.CopyTo(data, 0);
        return true;
    }

    private static bool FindPrimary(
        IReadOnlyList<SaveSigningFile> files,
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        out SignatureHit hit)
    {
        hit = default!;
        uint n = (uint)data.Length;
        uint[] lengths =
        [
            n,
            Unpadded(data, n, 0),
            Unpadded(data, n, 0x20),
        ];
        for (int mi = 0; mi < lengths.Length; mi++)
        {
            uint m = lengths[mi];
            if (m <= SignatureBytes
                || (mi >= 1 && m == lengths[0])
                || (mi == 2 && m == lengths[1]))
            {
                continue;
            }

            long[] ends = [m - 24L, m - 20L, m - 4L, m];
            uint[] starts = [0, 4, 20, 24];
            foreach (uint a in starts)
            {
                foreach (long end in ends)
                {
                    if (end <= a)
                    {
                        continue;
                    }

                    uint b = (uint)end;
                    byte[] roaming = sourceTitleKey.Compute(data.AsSpan((int)a, (int)(b - a)));
                    byte[]? locked = sourceHdKey?.Compute(roaming);

                    long[] positions = [0, 4, m - 24L, m - 20L];
                    foreach (long position in positions)
                    {
                        if (position < 0 || position + SignatureBytes > m
                            || (position + SignatureBytes > a && position < b))
                        {
                            continue;
                        }

                        if (Matches(data, (int)position, roaming))
                        {
                            hit = new SignatureHit(
                                fileIndex,
                                a,
                                b,
                                SignatureKind.Roaming,
                                -1,
                                (uint)position);
                            return true;
                        }

                        if (locked is not null && Matches(data, (int)position, locked))
                        {
                            hit = new SignatureHit(
                                fileIndex,
                                a,
                                b,
                                SignatureKind.ConsoleLocked,
                                -1,
                                (uint)position);
                            return true;
                        }
                    }

                    if (a == 0 && b == n)
                    {
                        for (int sidecar = 0; sidecar < files.Count; sidecar++)
                        {
                            if (sidecar == fileIndex)
                            {
                                continue;
                            }

                            byte[] sidecarData = files[sidecar].Data;
                            if (sidecarData.Length < SignatureBytes || sidecarData.Length > MaxSidecarBytes)
                            {
                                continue;
                            }

                            int found = FindBytes(sidecarData, roaming);
                            if (found >= 0)
                            {
                                hit = new SignatureHit(
                                    fileIndex,
                                    a,
                                    b,
                                    SignatureKind.Roaming,
                                    sidecar,
                                    (uint)found);
                                return true;
                            }

                            if (locked is not null)
                            {
                                found = FindBytes(sidecarData, locked);
                                if (found >= 0)
                                {
                                    hit = new SignatureHit(
                                        fileIndex,
                                        a,
                                        b,
                                        SignatureKind.ConsoleLocked,
                                        sidecar,
                                        (uint)found);
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
        }

        return false;
    }

    private static int AddHeaderSignatures(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        SignatureHit? primary,
        List<SignatureHit> hits)
    {
        int added = 0;
        uint n = (uint)data.Length;
        for (uint p = 4; p <= 64 && p + SignatureBytes <= n; p += 4)
        {
            if (primary is not null
                && primary.Holder < 0
                && p + SignatureBytes > primary.Offset
                && p < primary.Offset + SignatureBytes)
            {
                continue;
            }

            byte[] roaming = sourceTitleKey.Compute(data.AsSpan(0, (int)p));
            byte[]? locked = sourceHdKey?.Compute(roaming);
            if (Matches(data, (int)p, roaming))
            {
                hits.Add(new SignatureHit(
                    fileIndex,
                    0,
                    p,
                    SignatureKind.Roaming,
                    -1,
                    p));
                added++;
            }
            else if (locked is not null && Matches(data, (int)p, locked))
            {
                hits.Add(new SignatureHit(
                    fileIndex,
                    0,
                    p,
                    SignatureKind.ConsoleLocked,
                    -1,
                    p));
                added++;
            }

            if (added == 2)
            {
                break;
            }
        }

        return added;
    }

    private static int AddBlockSignatures(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        uint headerOffset,
        List<SignatureHit> hits,
        int max)
    {
        uint n = (uint)data.Length;
        uint start = headerOffset + SignatureBytes;
        if (headerOffset < 24 || start >= n || max <= 0)
        {
            return 0;
        }

        var values = new List<uint>(14);
        for (uint o = 0; o + 4 <= headerOffset && values.Count < 14; o += 4)
        {
            uint value = ReadU32(data, o);
            if (value >= 4 && value <= n - start)
            {
                values.Add(value);
            }
        }

        var spans = new List<(uint Start, uint End)>(1 + (14 * 16))
        {
            (start, n),
        };
        foreach (uint value in values)
        {
            uint s1 = start + value;
            spans.Add((start, s1));
            if (s1 < n)
            {
                spans.Add((s1, n));
                foreach (uint next in values)
                {
                    if (next <= n - s1)
                    {
                        spans.Add((s1, s1 + next));
                    }
                }
            }
        }

        int added = 0;
        uint taken = 0;
        ulong hashed = 0;
        for (int i = 0; i < spans.Count && added < max && hashed < (256UL << 20); i++)
        {
            bool duplicate = false;
            for (int j = 0; j < i; j++)
            {
                if (spans[j].Start == spans[i].Start && spans[j].End == spans[i].End)
                {
                    duplicate = true;
                    break;
                }
            }

            if (duplicate)
            {
                continue;
            }

            uint length = spans[i].End - spans[i].Start;
            hashed += length;
            byte[] roaming = sourceTitleKey.Compute(data.AsSpan((int)spans[i].Start, (int)length));
            byte[]? locked = sourceHdKey?.Compute(roaming);
            for (uint q = 0; q + SignatureBytes <= headerOffset && q / 4 < 32 && added < max; q += 4)
            {
                uint bit = 1u << (int)(q / 4);
                if ((taken & bit) != 0)
                {
                    continue;
                }

                if (Matches(data, (int)q, roaming))
                {
                    hits.Add(new SignatureHit(
                        fileIndex,
                        spans[i].Start,
                        spans[i].End,
                        SignatureKind.Roaming,
                        -1,
                        q));
                    taken |= bit;
                    added++;
                }
                else if (locked is not null && Matches(data, (int)q, locked))
                {
                    hits.Add(new SignatureHit(
                        fileIndex,
                        spans[i].Start,
                        spans[i].End,
                        SignatureKind.ConsoleLocked,
                        -1,
                        q));
                    taken |= bit;
                    added++;
                }
            }
        }

        return added;
    }

    private static int AddErfSignatures(
        IReadOnlyList<SaveSigningFile> files,
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        List<SignatureHit> hits)
    {
        uint n = (uint)data.Length;
        if (n < 0xA0)
        {
            return 0;
        }

        string header = System.Text.Encoding.ASCII.GetString(data, 0, 8);
        bool erf = header is "MOD V1.0" or "ERF V1.0" or "SAV V1.0" or "HAK V1.0";
        if (!erf)
        {
            return 0;
        }

        uint count = ReadU32(data, 0x10);
        uint resources = ReadU32(data, 0x1C);
        if (resources < 0xA0 || resources > n || count > (n - resources) / 8)
        {
            return 0;
        }

        uint content = resources + (count * 8);
        (uint Start, uint End, bool WithLength)[] wanted =
        [
            (0, 0xA0, true),
            (0, 0xA0, false),
            (0xA0, content, false),
            (content, n, false),
        ];

        var signatures = new byte[4][];
        var lockedSignatures = new byte[4][];
        byte[] lengthBytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lengthBytes, n);
        for (int i = 0; i < wanted.Length; i++)
        {
            ReadOnlySpan<byte> first = data.AsSpan((int)wanted[i].Start, (int)(wanted[i].End - wanted[i].Start));
            signatures[i] = wanted[i].WithLength
                ? sourceTitleKey.Compute(first, lengthBytes)
                : sourceTitleKey.Compute(first);
            lockedSignatures[i] = sourceHdKey is null ? [] : sourceHdKey.Compute(signatures[i]);
        }

        bool[] got = new bool[4];
        int added = 0;
        for (int sidecar = 0; sidecar < files.Count && added < 3; sidecar++)
        {
            if (sidecar == fileIndex)
            {
                continue;
            }

            byte[] sidecarData = files[sidecar].Data;
            if (sidecarData.Length < SignatureBytes || sidecarData.Length > MaxSidecarBytes)
            {
                continue;
            }

            for (int w = 0; w < wanted.Length && added < 3; w++)
            {
                if (got[w] || (w < 2 && got[1 - w]))
                {
                    continue;
                }

                for (int kind = 0; kind < 2; kind++)
                {
                    if (kind == 1 && sourceHdKey is null)
                    {
                        continue;
                    }

                    byte[] signature = kind == 0 ? signatures[w] : lockedSignatures[w];
                    int position = FindBytes(sidecarData, signature);
                    if (position < 0)
                    {
                        continue;
                    }

                    hits.Add(new SignatureHit(
                        fileIndex,
                        wanted[w].Start,
                        wanted[w].End,
                        (SignatureKind)kind,
                        sidecar,
                        (uint)position,
                        withLength: wanted[w].WithLength));
                    got[w] = true;
                    added++;
                    break;
                }
            }
        }

        return added;
    }

    private static bool FindZeroed(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        out SignatureHit hit)
    {
        hit = default!;
        byte[] copy = (byte[])data.Clone();
        uint n = (uint)data.Length;
        uint[] lengths = [n, Unpadded(data, n, 0), Unpadded(data, n, 0x20)];
        for (int mi = 0; mi < lengths.Length; mi++)
        {
            uint m = lengths[mi];
            if (m <= 40 || (mi >= 1 && m == lengths[0]) || (mi == 2 && m == lengths[1]))
            {
                continue;
            }

            long[] candidates =
            [
                0, 4, 8, 12, 16, 20, 24, 28, 32, m - 24L, m - 20L,
            ];
            foreach (long candidate in candidates)
            {
                if (candidate < 0 || candidate + SignatureBytes > m)
                {
                    continue;
                }

                int position = (int)candidate;
                Array.Clear(copy, position, SignatureBytes);
                byte[] roaming = sourceTitleKey.Compute(copy.AsSpan(0, (int)m));
                byte[]? locked = sourceHdKey?.Compute(roaming);
                Array.Copy(data, position, copy, position, SignatureBytes);
                if (Matches(data, position, roaming))
                {
                    hit = new SignatureHit(
                        fileIndex,
                        0,
                        m,
                        SignatureKind.Roaming,
                        -1,
                        (uint)position,
                        zeroed: true);
                    return true;
                }

                if (locked is not null && Matches(data, position, locked))
                {
                    hit = new SignatureHit(
                        fileIndex,
                        0,
                        m,
                        SignatureKind.ConsoleLocked,
                        -1,
                        (uint)position,
                        zeroed: true);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool FindWide(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        out SignatureHit hit)
    {
        hit = default!;
        uint n = (uint)data.Length;
        if (n > DeepFileBytes)
        {
            return false;
        }

        uint[] lengths = [n, Unpadded(data, n, 0), Unpadded(data, n, 0x20)];
        for (int ei = 0; ei < lengths.Length; ei++)
        {
            uint m = lengths[ei];
            if (m <= 40 || (ei >= 1 && m == lengths[0]) || (ei == 2 && m == lengths[1]))
            {
                continue;
            }

            for (int side = 0; side < 2; side++)
            {
                for (uint k = 0; k <= 512; k += 4)
                {
                    uint steps = side == 0 && k < 64 && n <= 65536 ? 4u : 1u;
                    for (uint step = 0; step < steps; step++)
                    {
                        long positionLong = side == 0
                            ? k + step
                            : (long)m - SignatureBytes - k;
                        if (positionLong < 0 || positionLong + SignatureBytes > m)
                        {
                            break;
                        }

                        uint position = (uint)positionLong;
                        uint a = side == 0 ? position + SignatureBytes : 0;
                        uint b = side == 0 ? m : position;
                        if (b <= a + 4)
                        {
                            continue;
                        }

                        byte[] roaming = sourceTitleKey.Compute(data.AsSpan((int)a, (int)(b - a)));
                        byte[]? locked = sourceHdKey?.Compute(roaming);
                        if (Matches(data, (int)position, roaming))
                        {
                            hit = new SignatureHit(
                                fileIndex,
                                a,
                                b,
                                SignatureKind.Roaming,
                                -1,
                                position);
                            return true;
                        }

                        if (locked is not null && Matches(data, (int)position, locked))
                        {
                            hit = new SignatureHit(
                                fileIndex,
                                a,
                                b,
                                SignatureKind.ConsoleLocked,
                                -1,
                                position);
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static int AddBlockChain(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        List<SignatureHit> hits)
    {
        uint n = (uint)data.Length;
        for (uint blockSize = 256; blockSize <= 65536 && blockSize < n; blockSize <<= 1)
        {
            int added = AddBlocksAt(
                fileIndex,
                data,
                sourceTitleKey,
                sourceHdKey,
                at: 0,
                blockSize - SignatureBytes,
                hits);
            if (added > 0)
            {
                return added;
            }
        }

        return 0;
    }

    private static int AddHeaderChain(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        uint headerOffset,
        List<SignatureHit> hits)
    {
        for (uint o = 0; o + 4 <= headerOffset; o += 4)
        {
            uint value = ReadU32(data, o);
            if (value < 64)
            {
                continue;
            }

            int added = AddBlocksAt(
                fileIndex,
                data,
                sourceTitleKey,
                sourceHdKey,
                headerOffset + SignatureBytes,
                value,
                hits);
            if (added > 0)
            {
                return added;
            }
        }

        return 0;
    }

    private static int AddBlocksAt(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        uint at,
        uint length,
        List<SignatureHit> hits)
    {
        uint n = (uint)data.Length;
        if (at >= n || length < 4 || length > n - at || n - at - length < SignatureBytes)
        {
            return 0;
        }

        byte[] firstRoaming = sourceTitleKey.Compute(data.AsSpan((int)at, (int)length));
        byte[]? firstLocked = sourceHdKey?.Compute(firstRoaming);
        if (!Matches(data, (int)(at + length), firstRoaming)
            && (firstLocked is null || !Matches(data, (int)(at + length), firstLocked)))
        {
            return 0;
        }

        uint block = length + SignatureBytes;
        int added = 0;
        for (uint start = at; start < n;)
        {
            uint end = n - start > block ? start + block : n;
            if (end - start <= SignatureBytes)
            {
                break;
            }

            uint dataEnd = end - SignatureBytes;
            byte[] roaming = sourceTitleKey.Compute(data.AsSpan((int)start, (int)(dataEnd - start)));
            byte[]? locked = sourceHdKey?.Compute(roaming);
            if (Matches(data, (int)dataEnd, roaming))
            {
                hits.Add(new SignatureHit(
                    fileIndex,
                    start,
                    dataEnd,
                    SignatureKind.Roaming,
                    -1,
                    dataEnd));
                added++;
            }
            else if (locked is not null && Matches(data, (int)dataEnd, locked))
            {
                hits.Add(new SignatureHit(
                    fileIndex,
                    start,
                    dataEnd,
                    SignatureKind.ConsoleLocked,
                    -1,
                    dataEnd));
                added++;
            }

            start += block;
        }

        return added;
    }

    private static int AddDeepSignatures(
        int fileIndex,
        byte[] data,
        XboxHmacKey sourceTitleKey,
        XboxHmacKey? sourceHdKey,
        List<SignatureHit> hits,
        int max,
        ref ulong remainingBudget)
    {
        uint n = (uint)data.Length;
        if (n < 44 || n > DeepFileBytes || max <= 0)
        {
            return 0;
        }

        const int hashBits = 16;
        int[] head = new int[1 << hashBits];
        Array.Fill(head, -1);
        int[] next = new int[n];
        for (uint i = 0; i + SignatureBytes <= n; i++)
        {
            uint hash = HashPosition(ReadU32(data, i), hashBits);
            next[i] = head[hash];
            head[hash] = (int)i;
        }

        XboxSha1State titleInnerTemplate = sourceTitleKey.CreateInnerState();
        XboxSha1State titleOuterTemplate = sourceTitleKey.CreateOuterState();
        XboxSha1State? hdInnerTemplate = sourceHdKey?.CreateInnerState();
        XboxSha1State? hdOuterTemplate = sourceHdKey?.CreateOuterState();

        bool small = n <= 65536;
        int added = 0;
        for (uint a = 0; a < 64 && added < max; a += n <= 16384 ? 1u : 4u)
        {
            if (a >= n)
            {
                break;
            }

            XboxSha1State run = titleInnerTemplate.Clone();
            uint at = a;
            bool abort = false;
            for (uint e = a + 4; e <= n && added < max; e++)
            {
                bool cut = n - e <= 64
                           || (small
                               ? (e & 3) == 0 || ((n - e) & 3) == 0
                               : (e & 511) == 0 || ((e - a) & 511) == 0);
                if (!cut && !small)
                {
                    for (uint o = 0; o < 64 && o + 4 <= n; o += 4)
                    {
                        uint value = ReadU32(data, o);
                        if (e == value || e - a == value || (e > o + 4 && e - o - 4 == value))
                        {
                            cut = true;
                            break;
                        }
                    }
                }

                if (!cut)
                {
                    continue;
                }

                ulong cost = (e - at) + 320UL;
                if (remainingBudget < cost)
                {
                    abort = true;
                    break;
                }

                remainingBudget -= cost;
                run.Update(data.AsSpan((int)at, (int)(e - at)));
                at = e;

                byte[] roaming = FinishMac(run, titleOuterTemplate);
                byte[]? locked = null;
                if (hdInnerTemplate is not null && hdOuterTemplate is not null)
                {
                    XboxSha1State hdInner = hdInnerTemplate.Clone();
                    hdInner.Update(roaming);
                    locked = FinishMac(hdInner, hdOuterTemplate);
                }

                _ = TryAddDeepHit(
                    data,
                    fileIndex,
                    a,
                    e,
                    SignatureKind.Roaming,
                    roaming,
                    head,
                    next,
                    hits,
                    n,
                    max,
                    ref added);

                if (locked is not null)
                {
                    _ = TryAddDeepHit(
                        data,
                        fileIndex,
                        a,
                        e,
                        SignatureKind.ConsoleLocked,
                        locked,
                        head,
                        next,
                        hits,
                        n,
                        max,
                        ref added);
                }
            }

            if (abort)
            {
                break;
            }
        }

        return added;
    }

    private static bool TryAddDeepHit(
        byte[] data,
        int fileIndex,
        uint a,
        uint e,
        SignatureKind kind,
        byte[] signature,
        int[] head,
        int[] next,
        List<SignatureHit> hits,
        uint n,
        int max,
        ref int added)
    {
        if (added >= max)
        {
            return false;
        }

        uint hash = HashPosition(ReadU32(signature, 0), 16);
        for (int candidate = head[hash]; candidate >= 0; candidate = next[candidate])
        {
            uint position = (uint)candidate;
            if (position + SignatureBytes > n)
            {
                continue;
            }

            bool taken = (position + SignatureBytes > a && position < e);
            if (!taken)
            {
                for (int j = 0; j < hits.Count; j++)
                {
                    if (hits[j].FileIndex == fileIndex && hits[j].Offset == position)
                    {
                        taken = true;
                        break;
                    }
                }
            }

            if (taken || !Matches(data, candidate, signature))
            {
                continue;
            }

            hits.Add(new SignatureHit(
                fileIndex,
                a,
                e,
                kind,
                -1,
                position));
            added++;
            return true;
        }

        return false;
    }

    private static byte[] FinishMac(XboxSha1State inner, XboxSha1State outerTemplate)
    {
        byte[] innerDigest = inner.Clone().Finish();
        XboxSha1State outer = outerTemplate.Clone();
        outer.Update(innerDigest);
        return outer.Finish();
    }

    private static int ApplyHits(
        IReadOnlyList<SaveSigningFile> files,
        XboxHmacKey destinationTitleKey,
        XboxHmacKey destinationHdKey,
        List<SignatureHit> hits)
    {
        hits.Sort(static (left, right) =>
        {
            uint leftLength = left.DataEnd - left.DataStart;
            uint rightLength = right.DataEnd - right.DataStart;
            return leftLength.CompareTo(rightLength);
        });

        int count = hits.Count;
        int[] order = new int[count];
        bool[] placed = new bool[count];
        int ordered = 0;
        while (ordered < count)
        {
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                if (placed[i])
                {
                    continue;
                }

                bool wait = false;
                for (int j = 0; j < count && !wait; j++)
                {
                    if (j == i || placed[j])
                    {
                        continue;
                    }

                    SignatureHit other = hits[j];
                    SignatureHit current = hits[i];
                    wait = other.Holder < 0
                           && other.FileIndex == current.FileIndex
                           && other.Offset < current.DataEnd
                           && other.Offset + SignatureBytes > current.DataStart;
                }

                if (!wait)
                {
                    placed[i] = true;
                    order[ordered++] = i;
                    any = true;
                }
            }

            if (!any)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!placed[i])
                    {
                        placed[i] = true;
                        order[ordered++] = i;
                        break;
                    }
                }
            }
        }

        int resigned = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int oi = 0; oi < count; oi++)
            {
                int index = order[oi];
                SignatureHit hit = hits[index];
                bool fileHoldsOthers = false;
                for (int j = 0; j < count; j++)
                {
                    if (hits[j].Holder == hit.FileIndex)
                    {
                        fileHoldsOthers = true;
                        break;
                    }
                }

                bool deferred = hit.Holder < 0 && fileHoldsOthers;
                if (deferred != (pass == 1))
                {
                    continue;
                }

                byte[] data = files[hit.FileIndex].Data;
                if (hit.DataEnd > data.Length)
                {
                    continue;
                }

                if (hit.Zeroed)
                {
                    Array.Clear(data, (int)hit.Offset, SignatureBytes);
                }

                byte[] roaming = SignHit(destinationTitleKey, data, hit);
                byte[] signature = hit.Kind == SignatureKind.ConsoleLocked
                    ? destinationHdKey.Compute(roaming)
                    : roaming;
                int targetFile = hit.Holder >= 0 ? hit.Holder : hit.FileIndex;
                byte[] target = files[targetFile].Data;
                if (hit.Offset + SignatureBytes > target.Length)
                {
                    continue;
                }

                signature.CopyTo(target, (int)hit.Offset);
                resigned++;
            }
        }

        return resigned;
    }

    private static byte[] SignHit(XboxHmacKey key, byte[] data, SignatureHit hit)
    {
        ReadOnlySpan<byte> range = data.AsSpan((int)hit.DataStart, (int)(hit.DataEnd - hit.DataStart));
        if (!hit.WithLength)
        {
            return key.Compute(range);
        }

        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)data.Length);
        return key.Compute(range, length);
    }

    private static bool Matches(byte[] data, int offset, ReadOnlySpan<byte> signature)
    {
        return offset >= 0
               && offset + signature.Length <= data.Length
               && data.AsSpan(offset, signature.Length).SequenceEqual(signature);
    }

    private static int FindBytes(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        return haystack.AsSpan().IndexOf(needle);
    }

    private static uint Unpadded(byte[] data, uint length, byte pad)
    {
        while (length > 0 && data[length - 1] == pad)
        {
            length--;
        }

        return length;
    }

    private static uint ReadU32(byte[] data, uint offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset, 4));
    }

    private static uint HashPosition(uint value, int bits)
    {
        return (value * 2654435761u) >> (32 - bits);
    }

    private enum SignatureKind
    {
        Roaming = 0,
        ConsoleLocked = 1,
    }

    private sealed class SignatureHit
    {
        public SignatureHit(
            int fileIndex,
            uint dataStart,
            uint dataEnd,
            SignatureKind kind,
            int holder,
            uint offset,
            bool zeroed = false,
            bool withLength = false)
        {
            FileIndex = fileIndex;
            DataStart = dataStart;
            DataEnd = dataEnd;
            Kind = kind;
            Holder = holder;
            Offset = offset;
            Zeroed = zeroed;
            WithLength = withLength;
        }

        public int FileIndex { get; }

        public uint DataStart { get; }

        public uint DataEnd { get; }

        public SignatureKind Kind { get; }

        public int Holder { get; }

        public uint Offset { get; }

        public bool Zeroed { get; }

        public bool WithLength { get; }
    }
}
