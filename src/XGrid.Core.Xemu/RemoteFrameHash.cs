using System;
using System.Buffers.Binary;

namespace XGrid.Core.Xemu;

/// <summary>Core frame hashing for a separate core process.</summary>
internal sealed class RemoteFrameHash : ICoreFrameHash
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteFrameHash(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public bool TryGetFrameHash(out CoreFrameHash frame, out string problem)
    {
        if (!_client.TryGetBytes("FRAME HASH", out byte[] data, out problem))
        {
            frame = default;
            return false;
        }

        if (data.Length < 24)
        {
            frame = default;
            problem = "The core returned an invalid frame hash.";
            return false;
        }

        ulong frameCount = BinaryPrimitives.ReadUInt64LittleEndian(data);
        uint hash = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16));
        if (width == 0 || height == 0)
        {
            frame = default;
            problem = "The core could not read a presented frame.";
            return false;
        }

        frame = new CoreFrameHash(frameCount, hash, width, height);
        problem = string.Empty;
        return true;
    }
}
