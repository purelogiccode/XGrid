using System;
using System.Buffers.Binary;
using System.Net;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// A minimal DHCP and ARP responder for one emulated Xbox on the netplay
/// bridge. xemu's UDP tunnel has no DHCP server, so the bridge supplies the
/// guest address, gateway and DNS values that the dashboard expects.
/// </summary>
internal sealed class DhcpServer
{
    private const int DhcpPayloadSize = 300;
    private const int DhcpFixedSize = 240;
    private const byte DhcpDiscover = 1;
    private const byte DhcpOffer = 2;
    private const byte DhcpRequest = 3;
    private const byte DhcpAck = 5;
    private const byte DhcpInform = 8;

    private readonly uint _serverAddress;
    private readonly uint _offeredAddress;
    private readonly uint _maskAddress;
    private readonly uint _broadcastAddress;
    private readonly ulong _serverMac;
    private ulong? _guestMac;

    /// <summary>Initializes a DHCP responder.</summary>
    /// <param name="serverAddress">Address the bridge uses for DHCP, DNS and the gateway.</param>
    /// <param name="offeredAddress">Address handed to the local guest.</param>
    /// <param name="serverMac">Virtual MAC the bridge uses for its own replies.</param>
    public DhcpServer(IPAddress serverAddress, IPAddress offeredAddress, ulong serverMac)
    {
        ArgumentNullException.ThrowIfNull(serverAddress);
        ArgumentNullException.ThrowIfNull(offeredAddress);
        _serverAddress = ToUInt32(serverAddress);
        _offeredAddress = ToUInt32(offeredAddress);
        _maskAddress = ToUInt32(IPAddress.Parse("255.255.255.0"));
        _broadcastAddress = _serverAddress | ~_maskAddress;
        _serverMac = serverMac;
    }

    /// <summary>Gets the IPv4 address the bridge uses for itself.</summary>
    public IPAddress ServerAddress => ToAddress(_serverAddress);

    /// <summary>Gets the IPv4 address handed to the local guest.</summary>
    public IPAddress OfferedAddress => ToAddress(_offeredAddress);

    /// <summary>Gets the guest MAC learned from the first DHCP request, when known.</summary>
    public ulong? GuestMac => _guestMac;

    /// <summary>Handles a DHCP request from the local guest.</summary>
    /// <param name="frame">Ethernet frame received from xemu.</param>
    /// <param name="reply">Ethernet frame to send back to xemu.</param>
    /// <returns>True when a reply was produced.</returns>
    public bool TryHandleDhcp(ReadOnlySpan<byte> frame, out byte[] reply)
    {
        reply = [];
        if (!EthernetFrame.TryGetUdp(
                frame,
                out _,
                out int payloadOffset,
                out int payloadLength,
                out _,
                out _,
                out ushort sourcePort,
                out ushort destinationPort)
            || sourcePort != 68
            || destinationPort != 67
            || payloadLength < DhcpFixedSize + 4)
        {
            return false;
        }

        ReadOnlySpan<byte> payload = frame.Slice(payloadOffset, payloadLength);
        if (BinaryPrimitives.ReadUInt32BigEndian(payload[236..240]) != 0x6382_5363)
        {
            return false;
        }

        if (!TryGetMessageType(payload, out byte messageType))
        {
            return false;
        }

        ulong clientMac = ReadMac(payload.Slice(28, 6));
        if (_guestMac is { } known && known != clientMac)
        {
            return false;
        }

        _guestMac = clientMac;
        if (messageType is not (DhcpDiscover or DhcpRequest or DhcpInform))
        {
            return false;
        }

        byte replyType = messageType == DhcpDiscover ? DhcpOffer : DhcpAck;
        byte[] dhcp = BuildReply(payload, replyType, messageType == DhcpInform ? 0 : _offeredAddress);
        reply = EthernetFrame.BuildUdpFrame(
            _serverMac,
            0xFFFF_FFFF_FFFF,
            _serverAddress,
            0xFFFF_FFFF,
            67,
            68,
            dhcp);
        return true;
    }

    /// <summary>Handles an ARP request for the bridge's own address.</summary>
    /// <param name="frame">Ethernet frame received from xemu.</param>
    /// <param name="reply">Ethernet frame to send back to xemu.</param>
    /// <returns>True when a reply was produced.</returns>
    public bool TryHandleArp(ReadOnlySpan<byte> frame, out byte[] reply)
    {
        reply = [];
        if (!EthernetFrame.TryGetArp(frame, out ArpPacket arp)
            || arp.Operation != 1
            || arp.TargetAddress != _serverAddress
            || arp.SenderMac == 0)
        {
            return false;
        }

        reply = EthernetFrame.BuildArpReply(
            _serverMac,
            arp.SenderMac,
            _serverAddress,
            arp.SenderAddress);
        return true;
    }

    private static bool TryGetMessageType(ReadOnlySpan<byte> payload, out byte messageType)
    {
        messageType = 0;
        int offset = DhcpFixedSize;
        while (offset < payload.Length)
        {
            byte code = payload[offset];
            if (code == 255)
            {
                return messageType != 0;
            }

            if (code == 0)
            {
                offset++;
                continue;
            }

            if (offset + 1 >= payload.Length)
            {
                return false;
            }

            int length = payload[offset + 1];
            if (offset + 2 + length > payload.Length)
            {
                return false;
            }

            if (code == 53 && length == 1)
            {
                messageType = payload[offset + 2];
            }

            offset += 2 + length;
        }

        return messageType != 0;
    }

    private byte[] BuildReply(ReadOnlySpan<byte> request, byte messageType, uint offeredAddress)
    {
        byte[] payload = new byte[DhcpPayloadSize];
        payload[0] = 2;
        payload[1] = 1;
        payload[2] = 6;
        request.Slice(4, 4).CopyTo(payload.AsSpan(4));
        request.Slice(10, 2).CopyTo(payload.AsSpan(10));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), offeredAddress);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(20, 4), _serverAddress);
        request.Slice(28, 16).CopyTo(payload.AsSpan(28));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(236, 4), 0x6382_5363);

        int option = DhcpFixedSize;
        option = WriteOption(payload, option, 53, [messageType]);
        option = WriteOption(payload, option, 54, AddressBytes(_serverAddress));
        option = WriteOption(payload, option, 51, [0, 0, 0x0E, 0x10]);
        option = WriteOption(payload, option, 1, AddressBytes(_maskAddress));
        option = WriteOption(payload, option, 3, AddressBytes(_serverAddress));
        option = WriteOption(payload, option, 6, AddressBytes(_serverAddress));
        option = WriteOption(payload, option, 28, AddressBytes(_broadcastAddress));
        option = WriteOption(payload, option, 58, [0, 0, 0x0E, 0x10]);
        option = WriteOption(payload, option, 59, [0, 0, 0x27, 0x10]);
        WriteOption(payload, option, 15, "xgrid"u8);
        payload[^1] = 255;
        return payload;
    }

    private static int WriteOption(byte[] payload, int offset, byte code, ReadOnlySpan<byte> value)
    {
        payload[offset] = code;
        payload[offset + 1] = (byte)value.Length;
        value.CopyTo(payload.AsSpan(offset + 2));
        return offset + 2 + value.Length;
    }

    private static byte[] AddressBytes(uint address)
    {
        return
        [
            (byte)(address >> 24),
            (byte)(address >> 16),
            (byte)(address >> 8),
            (byte)address,
        ];
    }

    private static uint ToUInt32(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out int written) || written != 4)
        {
            throw new ArgumentException("The DHCP responder supports IPv4 addresses only.", nameof(address));
        }

        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static IPAddress ToAddress(uint address)
    {
        return new IPAddress(AddressBytes(address));
    }

    private static ulong ReadMac(ReadOnlySpan<byte> mac)
    {
        return ((ulong)mac[0] << 40)
               | ((ulong)mac[1] << 32)
               | ((ulong)mac[2] << 24)
               | ((ulong)mac[3] << 16)
               | ((ulong)mac[4] << 8)
               | mac[5];
    }
}
