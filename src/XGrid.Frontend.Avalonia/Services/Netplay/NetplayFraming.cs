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
    internal const byte Version = 2;

    /// <summary>The header size: magic, version, origin slot and one reserved byte.</summary>
    internal const int HeaderLength = 7;

    /// <summary>Wraps one Ethernet frame with its originating console slot.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <param name="originSlot">Console slot that first sent the frame, zero through three.</param>
    /// <param name="destination">Destination of at least <see cref="HeaderLength"/> + frame length bytes.</param>
    /// <returns>The wrapped datagram length.</returns>
    internal static int Wrap(ReadOnlySpan<byte> frame, byte originSlot, Span<byte> destination)
    {
        if (destination.Length < HeaderLength + frame.Length)
        {
            throw new ArgumentException("The destination is too small for the frame.", nameof(destination));
        }

        if (!LobbyProtocol.IsValidPlayerSlot(originSlot))
        {
            throw new ArgumentOutOfRangeException(nameof(originSlot));
        }

        Magic.CopyTo(destination);
        destination[4] = Version;
        destination[5] = originSlot;
        destination[6] = 0;
        frame.CopyTo(destination[HeaderLength..]);
        return HeaderLength + frame.Length;
    }

    /// <summary>Validates and strips the netplay header.</summary>
    /// <param name="packet">Datagram received from the lobby.</param>
    /// <param name="frame">Ethernet frame inside the datagram.</param>
    /// <param name="originSlot">Console slot that first sent the frame.</param>
    /// <returns>True when the datagram is a well-formed XGrid netplay packet.</returns>
    internal static bool TryUnwrap(
        ReadOnlySpan<byte> packet,
        out ReadOnlySpan<byte> frame,
        out byte originSlot)
    {
        frame = default;
        originSlot = 0;
        if (packet.Length < HeaderLength + EthernetFrame.HeaderLength
            || packet[4] != Version
            || packet[6] != 0
            || !LobbyProtocol.IsValidPlayerSlot(packet[5])
            || !packet[..4].SequenceEqual(Magic))
        {
            return false;
        }

        originSlot = packet[5];
        frame = packet[HeaderLength..];
        return true;
    }
}
