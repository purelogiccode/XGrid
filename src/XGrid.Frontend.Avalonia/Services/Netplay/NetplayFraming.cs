using System;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// The small header XGrid puts in front of an Ethernet frame before sending it
/// through the lobby. The lobby treats the whole datagram as opaque bytes.
/// </summary>
internal static class NetplayFraming
{
    /// <summary>The magic at the start of every XGrid netplay datagram.</summary>
    internal static ReadOnlySpan<byte> Magic => "XGNP"u8;

    /// <summary>The framing version.</summary>
    internal const byte Version = 1;

    /// <summary>The header size: magic, version and one reserved flags byte.</summary>
    internal const int HeaderLength = 6;

    /// <summary>Wraps one Ethernet frame.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <param name="destination">Destination of at least <see cref="HeaderLength"/> + frame length bytes.</param>
    /// <returns>The wrapped datagram length.</returns>
    internal static int Wrap(ReadOnlySpan<byte> frame, Span<byte> destination)
    {
        if (destination.Length < HeaderLength + frame.Length)
        {
            throw new ArgumentException("The destination is too small for the frame.", nameof(destination));
        }

        Magic.CopyTo(destination);
        destination[4] = Version;
        destination[5] = 0;
        frame.CopyTo(destination[HeaderLength..]);
        return HeaderLength + frame.Length;
    }

    /// <summary>Validates and strips the netplay header.</summary>
    /// <param name="packet">Datagram received from the lobby.</param>
    /// <param name="frame">Ethernet frame inside the datagram.</param>
    /// <returns>True when the datagram is a well-formed XGrid netplay packet.</returns>
    internal static bool TryUnwrap(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> frame)
    {
        frame = default;
        if (packet.Length <= HeaderLength
            || packet[4] != Version
            || !packet[..4].SequenceEqual(Magic))
        {
            return false;
        }

        frame = packet[HeaderLength..];
        return true;
    }
}
