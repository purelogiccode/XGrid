using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// Wire constants and authenticated datagram codecs for the shared GameLobby v2
/// service. XGrid rooms carry up to four host-star console slots.
/// </summary>
internal static class LobbyProtocol
{
    /// <summary>The control-plane protocol version written by this client.</summary>
    internal const byte Version = 2;

    /// <summary>The emulator tag XGrid rooms carry.</summary>
    internal const string Emulator = "xgrid";

    /// <summary>The minimum number of console slots in a room.</summary>
    internal const int MinimumPlayerSlots = 2;

    /// <summary>The maximum number of console slots in a room.</summary>
    internal const int MaximumPlayerSlots = 4;

    /// <summary>The number of console slots the lobby supports.</summary>
    internal const int PlayerSlots = MaximumPlayerSlots;

    /// <summary>The minimum number of local players one console can report.</summary>
    internal const int MinimumLocalPlayers = 1;

    /// <summary>The maximum number of local players one console can report.</summary>
    internal const int MaximumLocalPlayers = 4;

    /// <summary>The largest datagram the lobby accepts.</summary>
    internal const int MaxDatagramSize = 64 * 1024;

    /// <summary>The magic at the start of every lobby UDP datagram.</summary>
    internal static ReadOnlySpan<byte> DatagramMagic => "5DOL"u8;

    /// <summary>The magic at the start of every TCP relay challenge and proof.</summary>
    internal static ReadOnlySpan<byte> RelayConnectMagic => "5DLC"u8;

    /// <summary>The magic at the start of every TCP relay paired preamble.</summary>
    internal static ReadOnlySpan<byte> RelayPairedMagic => "5DLP"u8;

    /// <summary>The magic at the start of every relayed game datagram wrapper.</summary>
    internal static ReadOnlySpan<byte> RelayDataMagic => "5DOR"u8;

    /// <summary>Checks whether a byte is a player slot for a room capacity.</summary>
    /// <param name="slot">Candidate slot.</param>
    /// <param name="maxPlayers">Room player capacity.</param>
    /// <returns>True when the slot is a player console slot in the room.</returns>
    internal static bool IsValidPlayerSlot(int slot, int maxPlayers = MaximumPlayerSlots)
    {
        return slot >= 0 && slot < maxPlayers && maxPlayers is >= MinimumPlayerSlots and <= MaximumPlayerSlots;
    }

    /// <summary>Normalizes a room capacity returned by the lobby.</summary>
    /// <param name="maxPlayers">Room capacity, or zero for a legacy room.</param>
    /// <returns>The capacity clamped to the supported two-to-four console range.</returns>
    internal static int NormalizePlayerSlots(int maxPlayers)
    {
        return maxPlayers switch
        {
            >= MinimumPlayerSlots and <= MaximumPlayerSlots => maxPlayers,
            0 => MaximumPlayerSlots,
            < MinimumPlayerSlots => MinimumPlayerSlots,
            _ => MaximumPlayerSlots,
        };
    }

    /// <summary>
    /// Checks that a room created or joined by this build uses the same
    /// emulator tag and network-play protocol.
    /// </summary>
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

    /// <summary>The lobby tells a client about a peer's public UDP endpoint.</summary>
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

/// <summary>A fixed-size authenticated lobby UDP message.</summary>
/// <param name="Type">Datagram kind.</param>
/// <param name="Slot">Sending or receiving player slot.</param>
/// <param name="RoomId">Opaque 64-bit room identifier.</param>
/// <param name="AuthTag">Truncated HMAC-SHA256 tag keyed by the slot token.</param>
/// <param name="Nonce">Client replay nonce or punch nonce.</param>
/// <param name="PeerEndPoint">Peer public IPv4 endpoint, when known.</param>
/// <param name="RelayPort">UDP relay port, or zero when not applicable.</param>
/// <param name="Mode">Requested or negotiated transport path.</param>
/// <param name="PeerSlot">Slot owning the advertised endpoint, when known.</param>
internal readonly record struct LobbyDatagram(
    LobbyDatagramType Type,
    byte Slot,
    ulong RoomId,
    Guid AuthTag,
    ulong Nonce,
    IPEndPoint? PeerEndPoint,
    int RelayPort,
    LobbyTransportMode Mode,
    byte PeerSlot = 0);

/// <summary>
/// Encodes, signs and validates the GameLobby v2 56-byte UDP datagram.
/// </summary>
/// <remarks>
/// Layout (little endian unless noted):
/// <code>
/// 0   magic "5DOL"
/// 4   version (2)
/// 5   type
/// 6   slot
/// 7   mode
/// 8   room id (8 bytes)
/// 16  client nonce (8 bytes)
/// 24  truncated HMAC-SHA256 tag (16 bytes, zeroed for computation)
/// 40  peer IPv4 address (network order)
/// 44  peer port (2 bytes)
/// 46  relay port (2 bytes)
/// 48  peer slot
/// 49  reserved zero (7 bytes)
/// 56  end
/// </code>
/// </remarks>
internal static class LobbyDatagramCodec
{
    /// <summary>The encoded datagram size in bytes.</summary>
    internal const int Size = 56;

    private const int TagOffset = 24;
    private const int TagLength = 16;

    /// <summary>Encodes an unsigned lobby datagram.</summary>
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

        destination[..Size].Clear();
        LobbyProtocol.DatagramMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = (byte)datagram.Type;
        destination[6] = datagram.Slot;
        destination[7] = (byte)datagram.Mode;
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], datagram.RoomId);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[16..], datagram.Nonce);
        _ = datagram.AuthTag.TryWriteBytes(destination.Slice(TagOffset, TagLength));
        peerAddress.CopyTo(destination[40..44]);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[44..], (ushort)peerPort);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[46..], (ushort)datagram.RelayPort);
        destination[48] = datagram.PeerSlot;
        return Size;
    }

    /// <summary>Attempts to decode an unsigned lobby datagram.</summary>
    /// <param name="packet">Candidate datagram.</param>
    /// <param name="datagram">Decoded datagram.</param>
    /// <returns>True when the packet is a structurally valid lobby datagram.</returns>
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

        for (int index = 49; index < Size; index++)
        {
            if (packet[index] != 0)
            {
                return false;
            }
        }

        var type = (LobbyDatagramType)packet[5];
        var mode = (LobbyTransportMode)packet[7];
        ulong roomId = BinaryPrimitives.ReadUInt64LittleEndian(packet[8..]);
        var tag = new Guid(packet.Slice(TagOffset, TagLength));
        ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(packet[16..]);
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
            tag,
            nonce,
            peerEndPoint,
            relayPort,
            mode,
            packet[48]);
        return true;
    }

    /// <summary>Signs an encoded datagram in place with the slot token.</summary>
    /// <param name="packet">Encoded 56-byte datagram.</param>
    /// <param name="token">Room slot token.</param>
    /// <returns>True when the packet was signed.</returns>
    internal static bool TrySign(Span<byte> packet, Guid token)
    {
        if (packet.Length != Size || token == Guid.Empty)
        {
            return false;
        }

        Span<byte> tag = stackalloc byte[TagLength];
        ComputeTag(packet[..Size], token).CopyTo(tag);
        _ = LobbyDatagramCodec.TryWriteTag(packet, tag);
        return true;
    }

    /// <summary>Verifies the HMAC tag of an encoded datagram.</summary>
    /// <param name="packet">Encoded 56-byte datagram.</param>
    /// <param name="token">Room slot token.</param>
    /// <returns>True when the tag is valid.</returns>
    internal static bool VerifyTag(ReadOnlySpan<byte> packet, Guid token)
    {
        if (packet.Length != Size || token == Guid.Empty)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[TagLength];
        ComputeTag(packet, token).CopyTo(expected);
        return CryptographicOperations.FixedTimeEquals(expected, packet.Slice(TagOffset, TagLength));
    }

    /// <summary>Checks whether a packet starts with the lobby magic and version.</summary>
    /// <param name="packet">Candidate datagram.</param>
    /// <returns>True when the header matches the lobby datagram header.</returns>
    internal static bool IsLobbyDatagram(ReadOnlySpan<byte> packet)
    {
        return packet.Length >= 6
               && packet[..4].SequenceEqual(LobbyProtocol.DatagramMagic)
               && packet[4] == LobbyProtocol.Version;
    }

    private static bool TryWriteTag(Span<byte> packet, ReadOnlySpan<byte> tag)
    {
        if (packet.Length != Size || tag.Length != TagLength)
        {
            return false;
        }

        tag.CopyTo(packet.Slice(TagOffset, TagLength));
        return true;
    }

    private static byte[] ComputeTag(ReadOnlySpan<byte> packet, Guid token)
    {
        Span<byte> key = stackalloc byte[16];
        _ = token.TryWriteBytes(key);
        Span<byte> copy = stackalloc byte[Size];
        packet[..Size].CopyTo(copy);
        copy.Slice(TagOffset, TagLength).Clear();
        using var hmac = new HMACSHA256(key.ToArray());
        Span<byte> hash = stackalloc byte[32];
        _ = hmac.TryComputeHash(copy, hash, out _);
        return hash[..TagLength].ToArray();
    }
}

/// <summary>
/// Wraps relayed game datagrams with the sender slot so the host can tell which
/// leaf sent each payload when all relay traffic arrives from the relay endpoint.
/// </summary>
/// <remarks>
/// Header: <c>"5DOR"</c>, version 2, sender slot, two reserved zero bytes.
/// </remarks>
internal static class LobbyRelayData
{
    /// <summary>The wrapper header size in bytes.</summary>
    internal const int HeaderSize = 8;

    /// <summary>Checks whether a datagram carries the relay-data wrapper.</summary>
    /// <param name="packet">Candidate datagram.</param>
    /// <returns>True when the wrapper header matches.</returns>
    internal static bool IsWrapped(ReadOnlySpan<byte> packet)
    {
        return packet.Length >= HeaderSize
               && packet[..4].SequenceEqual(LobbyProtocol.RelayDataMagic)
               && packet[4] == LobbyProtocol.Version;
    }

    /// <summary>Wraps a game payload with its sender slot.</summary>
    /// <param name="destination">Destination span of at least 8 + payload length bytes.</param>
    /// <param name="senderSlot">Relay sender slot.</param>
    /// <param name="payload">Opaque game payload.</param>
    /// <returns>The number of bytes written.</returns>
    internal static int Wrap(Span<byte> destination, byte senderSlot, ReadOnlySpan<byte> payload)
    {
        int length = HeaderSize + payload.Length;
        if (destination.Length < length)
        {
            throw new ArgumentException($"The destination needs at least {length} bytes.", nameof(destination));
        }

        destination[..HeaderSize].Clear();
        LobbyProtocol.RelayDataMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = senderSlot;
        payload.CopyTo(destination[HeaderSize..]);
        return length;
    }

    /// <summary>Unwraps a relayed game payload.</summary>
    /// <param name="packet">Candidate wrapped datagram.</param>
    /// <param name="senderSlot">Decoded sender slot.</param>
    /// <param name="payload">Opaque payload without the header.</param>
    /// <returns>True when the datagram was wrapped.</returns>
    internal static bool TryUnwrap(ReadOnlySpan<byte> packet, out byte senderSlot, out ReadOnlySpan<byte> payload)
    {
        senderSlot = 0;
        payload = default;
        if (!IsWrapped(packet) || packet[6] != 0 || packet[7] != 0)
        {
            return false;
        }

        senderSlot = packet[5];
        payload = packet[HeaderSize..];
        return true;
    }
}

/// <summary>
/// Challenge-response pre-handshake for the GameLobby v2 TCP control relay.
/// </summary>
internal static class LobbyRelayProtocol
{
    /// <summary>The size of the relay-to-client challenge packet.</summary>
    internal const int ChallengeSize = 24;

    /// <summary>The size of the client-to-relay proof packet.</summary>
    internal const int ConnectSize = 48;

    /// <summary>The size of the relay-to-client paired preamble.</summary>
    internal const int PairedSize = 16;

    /// <summary>The length of the challenge nonce.</summary>
    internal const int ChallengeNonceSize = 16;

    private const byte KindChallenge = 1;
    private const byte KindProof = 2;
    private const byte KindPaired = 3;

    private static ReadOnlySpan<byte> ProofContext => "5DO-relay-proof-v2"u8;

    /// <summary>Encodes a relay challenge packet.</summary>
    /// <param name="destination">Destination span of at least <see cref="ChallengeSize"/> bytes.</param>
    /// <param name="nonce">Fresh 16-byte challenge nonce.</param>
    /// <returns>The number of bytes written.</returns>
    internal static int EncodeChallenge(Span<byte> destination, ReadOnlySpan<byte> nonce)
    {
        if (destination.Length < ChallengeSize)
        {
            throw new ArgumentException(
                $"The destination needs at least {ChallengeSize} bytes.",
                nameof(destination));
        }

        if (nonce.Length != ChallengeNonceSize)
        {
            throw new ArgumentException(
                $"The challenge nonce must be {ChallengeNonceSize} bytes.",
                nameof(nonce));
        }

        destination[..ChallengeSize].Clear();
        LobbyProtocol.RelayConnectMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = KindChallenge;
        nonce.CopyTo(destination[8..24]);
        return ChallengeSize;
    }

    /// <summary>Decodes a relay challenge packet.</summary>
    /// <param name="packet">Candidate packet.</param>
    /// <param name="nonce">Decoded 16-byte challenge nonce.</param>
    /// <returns>True when the challenge is valid.</returns>
    internal static bool TryDecodeChallenge(ReadOnlySpan<byte> packet, out ReadOnlyMemory<byte> nonce)
    {
        nonce = default;
        if (packet.Length != ChallengeSize
            || !packet[..4].SequenceEqual(LobbyProtocol.RelayConnectMagic)
            || packet[4] != LobbyProtocol.Version
            || packet[5] != KindChallenge
            || packet[6] != 0
            || packet[7] != 0)
        {
            return false;
        }

        nonce = packet.Slice(8, ChallengeNonceSize).ToArray();
        return true;
    }

    /// <summary>Encodes a client challenge response proving the slot token.</summary>
    /// <param name="destination">Destination span of at least <see cref="ConnectSize"/> bytes.</param>
    /// <param name="roomId">Opaque room identifier.</param>
    /// <param name="slot">Authenticated slot.</param>
    /// <param name="token">Slot token.</param>
    /// <param name="nonce">Challenge nonce received from the relay.</param>
    /// <returns>The number of bytes written.</returns>
    internal static int EncodeConnectProof(
        Span<byte> destination,
        ulong roomId,
        byte slot,
        Guid token,
        ReadOnlySpan<byte> nonce)
    {
        if (destination.Length < ConnectSize)
        {
            throw new ArgumentException(
                $"The destination needs at least {ConnectSize} bytes.",
                nameof(destination));
        }

        if (nonce.Length != ChallengeNonceSize)
        {
            throw new ArgumentException(
                $"The challenge nonce must be {ChallengeNonceSize} bytes.",
                nameof(nonce));
        }

        destination[..ConnectSize].Clear();
        LobbyProtocol.RelayConnectMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = KindProof;
        destination[6] = slot;
        destination[7] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..16], roomId);
        Span<byte> tag = destination.Slice(16, 32);
        ComputeProof(token, nonce, roomId, slot, tag);
        return ConnectSize;
    }

    /// <summary>Decodes a client proof packet and verifies it against the slot token.</summary>
    /// <param name="packet">Candidate proof packet.</param>
    /// <param name="token">Expected slot token.</param>
    /// <param name="nonce">Challenge nonce the relay sent.</param>
    /// <param name="roomId">Decoded room identifier.</param>
    /// <param name="slot">Decoded slot value.</param>
    /// <returns>True when the proof is valid.</returns>
    internal static bool TryVerifyConnectProof(
        ReadOnlySpan<byte> packet,
        Guid token,
        ReadOnlySpan<byte> nonce,
        out ulong roomId,
        out byte slot)
    {
        roomId = 0;
        slot = 0;
        if (packet.Length != ConnectSize
            || nonce.Length != ChallengeNonceSize
            || !packet[..4].SequenceEqual(LobbyProtocol.RelayConnectMagic)
            || packet[4] != LobbyProtocol.Version
            || packet[5] != KindProof
            || packet[7] != 0)
        {
            return false;
        }

        slot = packet[6];
        roomId = BinaryPrimitives.ReadUInt64LittleEndian(packet[8..16]);
        if (roomId == 0)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[32];
        ComputeProof(token, nonce, roomId, slot, expected);
        return CryptographicOperations.FixedTimeEquals(expected, packet.Slice(16, 32));
    }

    /// <summary>Encodes the paired preamble sent to each peer.</summary>
    /// <param name="destination">Destination span of at least <see cref="PairedSize"/> bytes.</param>
    /// <param name="localSlot">The receiving connection's slot.</param>
    /// <param name="peerSlot">The paired peer's slot.</param>
    /// <returns>The number of bytes written.</returns>
    internal static int EncodePaired(Span<byte> destination, byte localSlot, byte peerSlot)
    {
        if (destination.Length < PairedSize)
        {
            throw new ArgumentException(
                $"The destination needs at least {PairedSize} bytes.",
                nameof(destination));
        }

        destination[..PairedSize].Clear();
        LobbyProtocol.RelayPairedMagic.CopyTo(destination);
        destination[4] = LobbyProtocol.Version;
        destination[5] = KindPaired;
        destination[6] = localSlot;
        destination[7] = peerSlot;
        return PairedSize;
    }

    /// <summary>Decodes the paired preamble.</summary>
    /// <param name="packet">Candidate preamble.</param>
    /// <param name="localSlot">The local slot assigned by the preamble.</param>
    /// <param name="peerSlot">The paired peer's slot.</param>
    /// <returns>True when the preamble is valid.</returns>
    internal static bool TryDecodePaired(ReadOnlySpan<byte> packet, out byte localSlot, out byte peerSlot)
    {
        localSlot = 0;
        peerSlot = 0;
        if (!IsPairedPreamble(packet))
        {
            return false;
        }

        localSlot = packet[6];
        peerSlot = packet[7];
        return true;
    }

    /// <summary>Checks whether a packet is the paired preamble.</summary>
    /// <param name="packet">Candidate preamble.</param>
    /// <returns>True when the preamble matches.</returns>
    internal static bool IsPairedPreamble(ReadOnlySpan<byte> packet)
    {
        return packet.Length == PairedSize
               && packet[..4].SequenceEqual(LobbyProtocol.RelayPairedMagic)
               && packet[4] == LobbyProtocol.Version
               && packet[5] == KindPaired
               && packet[8] == 0
               && packet[9] == 0
               && packet[10] == 0
               && packet[11] == 0
               && packet[12] == 0
               && packet[13] == 0
               && packet[14] == 0
               && packet[15] == 0;
    }

    private static void ComputeProof(
        Guid token,
        ReadOnlySpan<byte> nonce,
        ulong roomId,
        byte slot,
        Span<byte> destination)
    {
        Span<byte> key = stackalloc byte[16];
        _ = token.TryWriteBytes(key);
        var message = new byte[ProofContext.Length + ChallengeNonceSize + 8 + 1];
        ProofContext.CopyTo(message);
        nonce.CopyTo(message.AsSpan(ProofContext.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(
            message.AsSpan(ProofContext.Length + ChallengeNonceSize),
            roomId);
        message[^1] = slot;
        using var hmac = new HMACSHA256(key.ToArray());
        Span<byte> hash = stackalloc byte[32];
        _ = hmac.TryComputeHash(message, hash, out _);
        hash.CopyTo(destination);
    }
}
