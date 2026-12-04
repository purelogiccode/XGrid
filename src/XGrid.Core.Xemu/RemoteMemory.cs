using System;
using System.Buffers.Binary;
using System.Globalization;

namespace XGrid.Core.Xemu;

/// <summary>
/// Guest physical memory access for a separate core process. Reads and writes
/// are chunked to fit the line protocol; the core validates every range and
/// applies the work on its main loop.
/// </summary>
internal sealed class RemoteMemory : ICoreMemory
{
    /*
     * The control channel reads 16 KiB lines. An 8 KiB chunk is 10.7 KiB in
     * base64, so the command and its arguments always fit.
     */
    private const int ChunkSize = 8 * 1024;

    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteMemory(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public uint RamSize =>
        _client.TryGetInt("MEMORY SIZE", out int size, out _) && size > 0
            ? (uint)size
            : 0;

    /// <inheritdoc />
    public bool TryRead(uint address, byte[] destination, out string problem)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length == 0)
        {
            problem = string.Empty;
            return true;
        }

        for (int offset = 0; offset < destination.Length; offset += ChunkSize)
        {
            int length = Math.Min(ChunkSize, destination.Length - offset);
            uint chunkAddress = unchecked(address + (uint)offset);

            if (!_client.TryGetBytes(
                    "MEMORY READ " + Number(chunkAddress) + " " + Number((uint)length),
                    out byte[] data,
                    out problem))
            {
                return false;
            }

            if (data.Length != length)
            {
                problem = "The core returned a short memory read.";
                return false;
            }

            data.CopyTo(destination, offset);
        }

        problem = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem)
    {
        if (data.Length == 0)
        {
            problem = string.Empty;
            return true;
        }

        for (int offset = 0; offset < data.Length; offset += ChunkSize)
        {
            int length = Math.Min(ChunkSize, data.Length - offset);
            uint chunkAddress = unchecked(address + (uint)offset);
            string encoded = Convert.ToBase64String(data.Slice(offset, length));

            if (!_client.Send(
                    "MEMORY WRITE " + Number(chunkAddress) + " " + encoded).Ok)
            {
                problem = "The core refused a guest memory write.";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public bool TryHash(uint address, uint size, out uint hash, out string problem)
    {
        if (!_client.TryGetBytes(
                "MEMORY HASH " + Number(address) + " " + Number(size),
                out byte[] data,
                out problem))
        {
            hash = 0;
            return false;
        }

        if (data.Length != sizeof(uint))
        {
            hash = 0;
            problem = "The core returned an invalid memory hash.";
            return false;
        }

        hash = BinaryPrimitives.ReadUInt32LittleEndian(data);
        problem = string.Empty;
        return true;
    }

    private static string Number(uint value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
