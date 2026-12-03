using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// Wire constants for the 5DO lobby, which XGrid uses as an emulator-agnostic
/// room registry and UDP relay.
/// </summary>
/// <remarks>
/// The lobby never interprets emulator frames. It only registers rooms,
/// exchanges public endpoints over WebSockets or UDP, punches NAT mappings and
/// relays opaque datagrams between two slots.
/// </remarks>
internal static class LobbyProtocol
{
    /// <summary>The control-plane protocol version written by this client.</summary>
    internal const byte Version = 1;

    /// <summary>The emulator tag XGrid rooms carry.</summary>
    internal const string Emulator = "xgrid";

    /// <summary>The number of player slots the lobby prototype supports.</summary>
    internal const int PlayerSlots = 2;

    /// <summary>The largest datagram the lobby accepts.</summary>
    internal const int MaxDatagramSize = 64 * 1024;

    /// <summary>The magic at the start of every lobby UDP datagram.</summary>
    internal static ReadOnlySpan<byte> DatagramMagic => "5DOL"u8;

    /// <summary>The magic at the start of every TCP relay connect header.</summary>
    internal static ReadOnlySpan<byte> RelayConnectMagic => "5DLC"u8;

    /// <summary>The magic at the start of every TCP relay paired preamble.</summary>
    internal static ReadOnlySpan<byte> RelayPairedMagic => "5DLP"u8;

    /// <summary>
    /// Checks that a room created or joined by this build uses the same
    /// emulator tag and network-play protocol.
    /// </summary>
    /// <remarks>
    /// A legacy lobby may omit both values; an omitted or zero version is
    /// accepted so an older service still works. A non-zero version that does
    /// not match is refused before the join consumes the host's second slot,
    /// because the two sides would otherwise fail later in the session with no
    /// useful message.
    /// </remarks>
    /// <param name="room">Room connection information returned by the lobby.</param>
    /// <exception cref="LobbyApiException">
    /// The room belongs to another emulator or speaks another protocol version.
    /// </exception>
    internal static void EnsureCompatible(RoomConnectionInfo room)
    {
        ArgumentNullException.ThrowIfNull(room);
        EnsureCompatible(room.Emulator, room.ProtocolVersion);
    }

    /// <summary>
    /// Checks that a public room status uses this build's emulator tag and
    /// network-play protocol.
    /// </summary>
    /// <param name="room">Public room status returned by the lobby.</param>
    /// <exception cref="LobbyApiException">
    /// The room belongs to another emulator or speaks another protocol version.
    /// </exception>
    internal static void EnsureCompatible(RoomStatus room)
    {
        ArgumentNullException.ThrowIfNull(room);
        EnsureCompatible(room.Emulator, room.ProtocolVersion);
    }

    private static void EnsureCompatible(string? emulator, int protocolVersion)
    {
        if (!string.IsNullOrEmpty(emulator)
            && !string.Equals(emulator, Emulator, StringComparison.OrdinalIgnoreCase))
        {
            throw new LobbyApiException(
                HttpStatusCode.Conflict,
                "emulator_mismatch",
                $"The room belongs to the {emulator} emulator. This build can only join XGrid rooms.");
        }

        if (protocolVersion > 0 && protocolVersion != Version)
        {
            throw new LobbyApiException(
                HttpStatusCode.UpgradeRequired,
                "protocol_mismatch",
                $"The room uses network-play protocol {protocolVersion}, but this build uses "
                + $"protocol {Version}. Update XGrid or select a compatible lobby.");
        }
    }
}

/// <summary>Kinds of datagrams exchanged with the lobby UDP endpoints.</summary>
internal enum LobbyDatagramType : byte
{
    /// <summary>A client registers or refreshes its public UDP endpoint.</summary>
    Register = 1,

    /// <summary>The lobby acknowledges a registration.</summary>
    RegisterAck = 2,

    /// <summary>The lobby tells a client about its peer's public UDP endpoint.</summary>
    Peer = 3,

    /// <summary>A client punches a NAT mapping toward its peer.</summary>
    Punch = 4,

    /// <summary>A client registers with the UDP relay port.</summary>
    RelayHello = 5,

    /// <summary>The relay acknowledges a relay registration.</summary>
    RelayAck = 6,

    /// <summary>A client leaves the room.</summary>
    Bye = 7,

    /// <summary>A client refreshes a rendezvous registration.</summary>
    Keepalive = 8,
}

/// <summary>The requested transport path for a session.</summary>
public enum LobbyTransportMode : byte
{
    /// <summary>Try direct punching first and fall back to the relay.</summary>
    Auto = 0,

    /// <summary>Require a direct punched path.</summary>
    Direct = 1,

    /// <summary>Use the lobby UDP relay immediately.</summary>
    Relay = 2,
}

/// <summary>A fixed-size lobby UDP message.</summary>
/// <param name="Type">Datagram kind.</param>
/// <param name="Slot">Sending or receiving player slot.</param>
/// <param name="RoomId">Opaque 64-bit room identifier.</param>
/// <param name="Token">Room slot token, or <see cref="Guid.Empty"/> when not needed.</param>
/// <param name="Nonce">Punch/registration nonce.</param>
/// <param name="PeerEndPoint">Peer public IPv4 endpoint, when known.</param>
/// <param name="RelayPort">UDP relay port, or zero when not applicable.</param>
/// <param name="Mode">Requested or negotiated transport path.</param>
internal readonly record struct LobbyDatagram(
    LobbyDatagramType Type,
    byte Slot,
    ulong RoomId,
    Guid Token,
    ulong Nonce,
    IPEndPoint? PeerEndPoint,
    int RelayPort,
    LobbyTransportMode Mode);

/// <summary>Encodes and validates the fixed lobby UDP datagram format.</summary>
/// <remarks>
/// The format is 48 bytes and IPv4-only:
/// <code>
/// 0  magic "5DOL"
/// 4  version
/// 5  type
/// 6  slot
/// 7  mode
/// 8  room id (little-endian)
/// 16 token (16 bytes)
/// 32 nonce (little-endian)
/// 40 peer IPv4 address (network order)
/// 44 peer port (little-endian)
/// 46 relay port (little-endian)
/// </code>
/// </remarks>
internal static class LobbyDatagramCodec
{
    /// <summary>The encoded datagram size in bytes.</summary>
    internal const int Size = 48;

    /// <summary>Encodes a lobby datagram.</summary>
    /// <param name="destination">Destination span of at least <see cref="Size"/> bytes.</param>
    /// <param name="datagram">Datagram to encode.</param>
    /// <returns>The number of bytes written.</returns>
    internal static int Encode(Span<byte> destination, in LobbyDatagram datagram)
    {
        if (destination.Length < Size)
        {
            throw new ArgumentException($"The destination needs at least {Size} bytes.", nameof(destination));
        }

        byte typeValue = (byte)datagram.Type;
        if (typeValue is < (byte)LobbyDatagramType.Register or > (byte)LobbyDatagramType.Keepalive)
        {
            throw new ArgumentException("The lobby datagram type is not recognized.", nameof(datagram));
        }

        byte modeValue = (byte)datagram.Mode;
        if (modeValue > (byte)LobbyTransportMode.Relay)
        {
            throw new ArgumentException("The lobby transport mode is not recognized.", nameof(datagram));
        }

        if (datagram.RelayPort is < 0 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(datagram), "The relay port is out of range.");
        }

        Span<byte> peerAddress = stackalloc byte[4];
        int peerPort = 0;
        if (datagram.PeerEndPoint is { } peer)
        {
            if (peer.AddressFamily != AddressFamily.InterNetwork)
            {
                throw new ArgumentException("The lobby datagram supports IPv4 endpoints only.", nameof(datagram));
            }

            peer.Address.TryWriteBytes(peerAddress, out _);
            peerPort = peer.Port;
        }

        LobbyProtocol.DatagramMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = (byte)datagram.Type;
        destination[6] = datagram.Slot;
        destination[7] = (byte)datagram.Mode;
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], datagram.RoomId);
        _ = datagram.Token.TryWriteBytes(destination[16..32]);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[32..], datagram.Nonce);
        peerAddress.CopyTo(destination[40..44]);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[44..], (ushort)peerPort);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[46..], (ushort)datagram.RelayPort);
        return Size;
    }

    /// <summary>Attempts to decode a lobby datagram.</summary>
    /// <param name="packet">Candidate datagram.</param>
    /// <param name="datagram">Decoded datagram.</param>
    /// <returns><see langword="true"/> when the packet is a valid lobby datagram.</returns>
    internal static bool TryDecode(ReadOnlySpan<byte> packet, out LobbyDatagram datagram)
    {
        datagram = default;
        if (!IsLobbyDatagram(packet) || packet.Length != Size)
        {
            return false;
        }

        if (packet[5] is < (byte)LobbyDatagramType.Register or > (byte)LobbyDatagramType.Keepalive
            || packet[7] > (byte)LobbyTransportMode.Relay)
        {
            return false;
        }

        var type = (LobbyDatagramType)packet[5];
        var mode = (LobbyTransportMode)packet[7];
        ulong roomId = BinaryPrimitives.ReadUInt64LittleEndian(packet[8..]);
        var token = new Guid(packet.Slice(16, 16));
        ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(packet[32..]);
        ReadOnlySpan<byte> peerAddress = packet.Slice(40, 4);
        ushort peerPort = BinaryPrimitives.ReadUInt16LittleEndian(packet[44..]);
        ushort relayPort = BinaryPrimitives.ReadUInt16LittleEndian(packet[46..]);
        IPEndPoint? peerEndPoint = null;
        if (peerPort != 0)
        {
            peerEndPoint = new IPEndPoint(new IPAddress(peerAddress), peerPort);
        }

        datagram = new LobbyDatagram(
            type,
            packet[6],
            roomId,
            token,
            nonce,
            peerEndPoint,
            relayPort,
            mode);
        return true;
    }

    /// <summary>Checks whether a packet starts with the lobby magic and version.</summary>
    /// <param name="packet">Candidate datagram.</param>
    /// <returns><see langword="true"/> when the header is a lobby header.</returns>
    internal static bool IsLobbyDatagram(ReadOnlySpan<byte> packet)
    {
        return packet.Length >= 6
               && packet[..4].SequenceEqual(LobbyProtocol.DatagramMagic)
               && packet[4] == LobbyProtocol.Version;
    }
}

/// <summary>The small pre-handshake used on the TCP control relay.</summary>
/// <remarks>
/// XGrid's Ethernet tunnel does not use the TCP control relay; the type is
/// kept here so the wire contract stays together for future session control.
/// </remarks>
internal static class LobbyRelayProtocol
{
    /// <summary>The size of the client-to-relay connect header.</summary>
    internal const int ConnectSize = 32;

    /// <summary>The size of the relay-to-client paired preamble.</summary>
    internal const int PairedSize = 8;

    /// <summary>The preamble sent to both sides after a successful pairing.</summary>
    internal static ReadOnlyMemory<byte> PairedPreamble { get; } = new byte[]
    {
        (byte)'5', (byte)'D', (byte)'L', (byte)'P', LobbyProtocol.Version, 0, 0, 0,
    };

    /// <summary>Encodes a relay connect header.</summary>
    /// <param name="destination">Destination span of at least <see cref="ConnectSize"/> bytes.</param>
    /// <param name="roomId">Opaque room identifier.</param>
    /// <param name="token">Room slot token.</param>
    /// <param name="slot">Player slot.</param>
    /// <returns>The number of bytes written.</returns>
    internal static int EncodeConnect(Span<byte> destination, ulong roomId, Guid token, byte slot)
    {
        if (destination.Length < ConnectSize)
        {
            throw new ArgumentException(
                $"The destination needs at least {ConnectSize} bytes.",
                nameof(destination));
        }

        LobbyProtocol.RelayConnectMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = slot;
        destination[6] = 0;
        destination[7] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], roomId);
        _ = token.TryWriteBytes(destination[16..32]);
        return ConnectSize;
    }

    /// <summary>Attempts to decode a relay connect header.</summary>
    /// <param name="packet">Candidate header.</param>
    /// <param name="roomId">Decoded room identifier.</param>
    /// <param name="token">Decoded room slot token.</param>
    /// <param name="slot">Decoded player slot.</param>
    /// <returns><see langword="true"/> when the header is valid.</returns>
    internal static bool TryDecodeConnect(
        ReadOnlySpan<byte> packet,
        out ulong roomId,
        out Guid token,
        out byte slot)
    {
        roomId = 0;
        token = default;
        slot = 0;
        if (packet.Length != ConnectSize
            || !packet[..4].SequenceEqual(LobbyProtocol.RelayConnectMagic)
            || packet[4] != LobbyProtocol.Version)
        {
            return false;
        }

        slot = packet[5];
        if (slot >= LobbyProtocol.PlayerSlots)
        {
            return false;
        }

        roomId = BinaryPrimitives.ReadUInt64LittleEndian(packet[8..]);
        token = new Guid(packet.Slice(16, 16));
        return roomId != 0;
    }

    /// <summary>Checks whether a packet is the paired preamble.</summary>
    /// <param name="packet">Candidate preamble.</param>
    /// <returns><see langword="true"/> when the preamble matches.</returns>
    internal static bool IsPairedPreamble(ReadOnlySpan<byte> packet)
    {
        return packet.Length == PairedSize
               && packet[..4].SequenceEqual(LobbyProtocol.RelayPairedMagic)
               && packet[4] == LobbyProtocol.Version;
    }
}
