using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>An Address Resolution Protocol packet inside an Ethernet frame.</summary>
/// <param name="Operation">1 for request, 2 for reply.</param>
/// <param name="SenderMac">Sender hardware address.</param>
/// <param name="SenderAddress">Sender protocol (IPv4) address, network order.</param>
/// <param name="TargetMac">Target hardware address.</param>
/// <param name="TargetAddress">Target protocol (IPv4) address, network order.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ArpPacket(
    ushort Operation,
    ulong SenderMac,
    uint SenderAddress,
    ulong TargetMac,
    uint TargetAddress);

/// <summary>Parsing and address helpers for the Ethernet frames the bridge carries.</summary>
internal static class EthernetFrame
{
    /// <summary>The Ethernet II header length.</summary>
    internal const int HeaderLength = 14;

    /// <summary>The IPv4 EtherType.</summary>
    internal const ushort EtherTypeIpv4 = 0x0800;

    /// <summary>The ARP EtherType.</summary>
    internal const ushort EtherTypeArp = 0x0806;

    /// <summary>Returns the 48-bit destination MAC as a host-order integer.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <returns>The destination MAC, or zero when the frame is too short.</returns>
    internal static ulong DestinationMac(ReadOnlySpan<byte> frame)
    {
        return frame.Length < 6 ? 0 : ReadMac(frame[..6]);
    }

    /// <summary>Returns the 48-bit source MAC as a host-order integer.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <returns>The source MAC, or zero when the frame is too short.</returns>
    internal static ulong SourceMac(ReadOnlySpan<byte> frame)
    {
        return frame.Length < 12 ? 0 : ReadMac(frame.Slice(6, 6));
    }

    /// <summary>Returns true when a MAC is the broadcast address.</summary>
    /// <param name="mac">48-bit MAC.</param>
    /// <returns>True for ff:ff:ff:ff:ff:ff.</returns>
    internal static bool IsBroadcast(ulong mac)
    {
        return mac == 0xFFFF_FFFF_FFFF;
    }

    /// <summary>Returns true when a MAC is multicast (including broadcast).</summary>
    /// <param name="mac">48-bit MAC.</param>
    /// <returns>True when the group bit is set.</returns>
    internal static bool IsMulticast(ulong mac)
    {
        return (mac & 0x01_00_00_00_00_00) != 0;
    }

    /// <summary>Reads a MAC into a six-byte destination span.</summary>
    /// <param name="mac">48-bit MAC.</param>
    /// <param name="destination">Destination of at least six bytes.</param>
    internal static void WriteMac(ulong mac, Span<byte> destination)
    {
        if (destination.Length < 6)
        {
            throw new ArgumentException("The destination needs six bytes.", nameof(destination));
        }

        destination[0] = (byte)(mac >> 40);
        destination[1] = (byte)(mac >> 32);
        destination[2] = (byte)(mac >> 24);
        destination[3] = (byte)(mac >> 16);
        destination[4] = (byte)(mac >> 8);
        destination[5] = (byte)mac;
    }

    /// <summary>Compares a MAC in a frame to a six-byte value.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <param name="mac">Six-byte MAC.</param>
    /// <returns>True when the frame source starts with the same six bytes.</returns>
    internal static bool SourceMatches(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> mac)
    {
        return frame.Length >= 12 && mac.Length == 6 && frame.Slice(6, 6).SequenceEqual(mac);
    }

    /// <summary>Parses an IPv4/UDP datagram from an Ethernet frame.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <param name="udpOffset">Offset of the UDP header.</param>
    /// <param name="payloadOffset">Offset of the UDP payload.</param>
    /// <param name="payloadLength">UDP payload length.</param>
    /// <param name="sourceAddress">IPv4 source address, network order.</param>
    /// <param name="destinationAddress">IPv4 destination address, network order.</param>
    /// <param name="sourcePort">UDP source port.</param>
    /// <param name="destinationPort">UDP destination port.</param>
    /// <returns>True when the frame is a well-formed IPv4/UDP datagram.</returns>
    internal static bool TryGetUdp(
        ReadOnlySpan<byte> frame,
        out int udpOffset,
        out int payloadOffset,
        out int payloadLength,
        out uint sourceAddress,
        out uint destinationAddress,
        out ushort sourcePort,
        out ushort destinationPort)
    {
        udpOffset = 0;
        payloadOffset = 0;
        payloadLength = 0;
        sourceAddress = 0;
        destinationAddress = 0;
        sourcePort = 0;
        destinationPort = 0;
        if (frame.Length < HeaderLength + 20
            || BinaryPrimitives.ReadUInt16BigEndian(frame[12..14]) != EtherTypeIpv4)
        {
            return false;
        }

        int ipOffset = HeaderLength;
        int versionAndHeaderLength = frame[ipOffset];
        if ((versionAndHeaderLength >> 4) != 4)
        {
            return false;
        }

        int headerLength = (versionAndHeaderLength & 0x0F) * 4;
        if (headerLength < 20 || frame.Length < ipOffset + headerLength + 8)
        {
            return false;
        }

        if (frame[ipOffset + 9] != 17)
        {
            return false;
        }

        int ipTotalLength = BinaryPrimitives.ReadUInt16BigEndian(frame[(ipOffset + 2)..(ipOffset + 4)]);
        if (ipTotalLength < headerLength + 8 || frame.Length < ipOffset + ipTotalLength)
        {
            return false;
        }

        udpOffset = ipOffset + headerLength;
        int udpLength = BinaryPrimitives.ReadUInt16BigEndian(frame[(udpOffset + 4)..(udpOffset + 6)]);
        if (udpLength < 8 || udpOffset + udpLength > ipOffset + ipTotalLength)
        {
            return false;
        }

        sourceAddress = BinaryPrimitives.ReadUInt32BigEndian(frame[(ipOffset + 12)..(ipOffset + 16)]);
        destinationAddress = BinaryPrimitives.ReadUInt32BigEndian(frame[(ipOffset + 16)..(ipOffset + 20)]);
        sourcePort = BinaryPrimitives.ReadUInt16BigEndian(frame[udpOffset..(udpOffset + 2)]);
        destinationPort = BinaryPrimitives.ReadUInt16BigEndian(frame[(udpOffset + 2)..(udpOffset + 4)]);
        payloadOffset = udpOffset + 8;
        payloadLength = udpLength - 8;
        return true;
    }

    /// <summary>Parses an ARP packet from an Ethernet frame.</summary>
    /// <param name="frame">Ethernet frame.</param>
    /// <param name="arp">Decoded ARP packet.</param>
    /// <returns>True when the frame is a well-formed Ethernet/IPv4 ARP packet.</returns>
    internal static bool TryGetArp(ReadOnlySpan<byte> frame, out ArpPacket arp)
    {
        arp = default;
        if (frame.Length < HeaderLength + 28
            || BinaryPrimitives.ReadUInt16BigEndian(frame[12..14]) != EtherTypeArp)
        {
            return false;
        }

        ReadOnlySpan<byte> packet = frame.Slice(HeaderLength, 28);
        if (BinaryPrimitives.ReadUInt16BigEndian(packet[..2]) != 1
            || BinaryPrimitives.ReadUInt16BigEndian(packet[2..4]) != EtherTypeIpv4
            || packet[4] != 6
            || packet[5] != 4)
        {
            return false;
        }

        arp = new ArpPacket(
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..8]),
            ReadMac(packet.Slice(8, 6)),
            BinaryPrimitives.ReadUInt32BigEndian(packet[14..18]),
            ReadMac(packet.Slice(18, 6)),
            BinaryPrimitives.ReadUInt32BigEndian(packet[24..28]));
        return true;
    }

    /// <summary>Builds an Ethernet/IPv4/UDP frame with no IP options.</summary>
    /// <param name="sourceMac">Source MAC.</param>
    /// <param name="destinationMac">Destination MAC.</param>
    /// <param name="sourceAddress">IPv4 source, network order.</param>
    /// <param name="destinationAddress">IPv4 destination, network order.</param>
    /// <param name="sourcePort">UDP source port.</param>
    /// <param name="destinationPort">UDP destination port.</param>
    /// <param name="payload">UDP payload.</param>
    /// <returns>The complete Ethernet frame.</returns>
    internal static byte[] BuildUdpFrame(
        ulong sourceMac,
        ulong destinationMac,
        uint sourceAddress,
        uint destinationAddress,
        ushort sourcePort,
        ushort destinationPort,
        ReadOnlySpan<byte> payload)
    {
        int ipLength = 20 + 8 + payload.Length;
        byte[] frame = new byte[HeaderLength + ipLength];
        WriteMac(destinationMac, frame.AsSpan(0, 6));
        WriteMac(sourceMac, frame.AsSpan(6, 6));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(12, 2), EtherTypeIpv4);

        int ip = HeaderLength;
        frame[ip] = 0x45;
        frame[ip + 1] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(ip + 2, 2), (ushort)ipLength);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(ip + 4, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(ip + 6, 2), 0);
        frame[ip + 8] = 64;
        frame[ip + 9] = 17;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(ip + 10, 2), 0);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(ip + 12, 4), sourceAddress);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(ip + 16, 4), destinationAddress);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(ip + 10, 2), Checksum(frame.AsSpan(ip, 20)));

        int udp = ip + 20;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp, 2), sourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp + 2, 2), destinationPort);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp + 4, 2), (ushort)(8 + payload.Length));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(udp + 6, 2), 0);
        payload.CopyTo(frame.AsSpan(udp + 8));
        return frame;
    }

    /// <summary>Builds an Ethernet/IPv4 ARP reply.</summary>
    /// <param name="sourceMac">Reply sender MAC.</param>
    /// <param name="destinationMac">Reply destination MAC.</param>
    /// <param name="sourceAddress">Reply sender IPv4, network order.</param>
    /// <param name="destinationAddress">Reply target IPv4, network order.</param>
    /// <returns>The complete Ethernet frame.</returns>
    internal static byte[] BuildArpReply(
        ulong sourceMac,
        ulong destinationMac,
        uint sourceAddress,
        uint destinationAddress)
    {
        byte[] frame = new byte[HeaderLength + 28];
        WriteMac(destinationMac, frame.AsSpan(0, 6));
        WriteMac(sourceMac, frame.AsSpan(6, 6));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(12, 2), EtherTypeArp);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(14, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(16, 2), EtherTypeIpv4);
        frame[18] = 6;
        frame[19] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(20, 2), 2);
        WriteMac(sourceMac, frame.AsSpan(22, 6));
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(28, 4), sourceAddress);
        WriteMac(destinationMac, frame.AsSpan(32, 6));
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(38, 4), destinationAddress);
        return frame;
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

    private static ushort Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int index = 0; index + 1 < data.Length; index += 2)
        {
            sum += BinaryPrimitives.ReadUInt16BigEndian(data[index..]);
            while ((sum >> 16) != 0)
            {
                sum = (sum & 0xFFFF) + (sum >> 16);
            }
        }

        if ((data.Length & 1) != 0)
        {
            sum += (uint)(data[^1] << 8);
            while ((sum >> 16) != 0)
            {
                sum = (sum & 0xFFFF) + (sum >> 16);
            }
        }

        return (ushort)~sum;
    }
}
