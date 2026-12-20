using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// Bridges the core's UDP Ethernet tunnel to the lobby transport and supplies
/// the DHCP/ARP services the guest needs on the virtual LAN.
/// </summary>
/// <remarks>
/// The core side is a loopback UDP socket: xemu sends raw Ethernet frames to
/// the bridge and receives frames back on its bind port. The lobby side is an
/// opaque UDP transport. Every frame is prefixed with <see cref="NetplayFraming"/>
/// so stray lobby or core datagrams cannot be mistaken for game traffic.
/// </remarks>
internal sealed class NetplayEthernetBridge : IDisposable
{
    /// <summary>The virtual server's locally administered MAC (02:58:47:52:49:44).</summary>
    internal const ulong ServerMac = 0x02_58_47_52_49_44;

    private const uint ServerAddress = 0x0A4D_0001; // 10.77.0.1
    private const uint FirstGuestAddress = 0x0A4D_0064; // 10.77.0.100

    private readonly int _corePort;
    private readonly LobbyUdpTransport _transport;
    private readonly DhcpServer _dhcp;
    private readonly Action<string> _log;
    private readonly Socket _local;
    private readonly IPEndPoint _coreEndpoint;
    private readonly byte[] _receiveBuffer = new byte[65536];
    private readonly byte[] _sendBuffer = new byte[65536];
    private Thread? _thread;
    private volatile bool _stopping;
    private volatile bool _hasPeerFrame;
    private long _framesFromCore;
    private long _framesToCore;
    private long _framesForwarded;
    private long _framesDropped;
    private bool _loggedFirstCoreFrame;
    private bool _loggedFirstPeerFrame;
    private bool _loggedWaitingForPeer;
    private bool _loggedDuplicateMac;
    private bool _loggedDhcp;
    private ulong? _guestMac;

    /// <summary>Creates a bridge for one netplay session.</summary>
    /// <param name="corePort">Loopback UDP port the core binds.</param>
    /// <param name="bridgePort">Loopback UDP port the bridge binds.</param>
    /// <param name="transport">Lobby transport for the remote peer.</param>
    /// <param name="log">Optional diagnostic sink; may be called from the bridge thread.</param>
    public NetplayEthernetBridge(
        int corePort,
        int bridgePort,
        LobbyUdpTransport transport,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _corePort = corePort;
        _transport = transport;
        _log = log ?? NoOpLog;
        _coreEndpoint = new IPEndPoint(IPAddress.Loopback, corePort);
        if (!LobbyProtocol.IsValidPlayerSlot(transport.Slot, transport.MaxPlayers))
        {
            throw new ArgumentOutOfRangeException(nameof(transport), "The network-play slot is out of range.");
        }

        _dhcp = new DhcpServer(
            new IPAddress(AddressBytes(ServerAddress)),
            GuestAddressForSlot(transport.Slot),
            ServerMac);
        _local = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _local.Bind(new IPEndPoint(IPAddress.Loopback, bridgePort));
            _local.ReceiveBufferSize = 256 * 1024;
            _local.SendBufferSize = 256 * 1024;
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "The network-play bridge could not bind its loopback socket");
            _local.Dispose();
            throw;
        }
    }

    /// <summary>Gets a value indicating whether any frame has arrived from the peer.</summary>
    public bool HasPeerFrame => _hasPeerFrame;

    /// <summary>Gets the guest MAC learned from the first frame, when known.</summary>
    public ulong? GuestMac => _guestMac;

    /// <summary>Gets the number of frames received from the core.</summary>
    public long FramesFromCore => Interlocked.Read(ref _framesFromCore);

    /// <summary>Gets the number of frames delivered to the core.</summary>
    public long FramesToCore => Interlocked.Read(ref _framesToCore);

    /// <summary>Gets the number of frames forwarded to peers or the lobby relay.</summary>
    public long FramesForwarded => Interlocked.Read(ref _framesForwarded);

    /// <summary>Gets the number of malformed or irrelevant frames dropped.</summary>
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>Gets the guest IPv4 address handed out by DHCP.</summary>
    public string GuestAddress => _dhcp.OfferedAddress.ToString();

    /// <summary>Returns the virtual LAN address assigned to a console slot.</summary>
    /// <param name="slot">Console slot, zero through three.</param>
    /// <returns>The slot's address in the <c>10.77.0.100</c>-<c>.103</c> range.</returns>
    public static IPAddress GuestAddressForSlot(byte slot)
    {
        if (!LobbyProtocol.IsValidPlayerSlot(slot))
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        return new IPAddress(AddressBytes(FirstGuestAddress + slot));
    }

    /// <summary>Starts the bridge thread.</summary>
    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "XGrid netplay bridge",
        };
        _thread.Start();
    }

    /// <summary>Stops the bridge thread and closes the loopback socket.</summary>
    public void Stop()
    {
        _stopping = true;
        Thread? thread = _thread;
        _thread = null;
        if (thread is not null && thread != Thread.CurrentThread)
        {
            _ = thread.Join(TimeSpan.FromSeconds(3));
        }

        _local.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
    }

    private void Run()
    {
        try
        {
            RunLoop();
        }
        catch (Exception exception)
        {
            if (!_stopping)
            {
                _log("Network play bridge stopped: " + exception.Message);
            }
        }
    }

    private void RunLoop()
    {
        var readable = new List<Socket>(2);
        while (!_stopping)
        {
            readable.Clear();
            readable.Add(_local);
            readable.Add(_transport.Socket);
            try
            {
                Socket.Select(readable, null, null, 50_000);
            }
            catch (SocketException exception)
            {
                if (_stopping)
                {
                    break;
                }

                Log.Verbose(exception, "The network-play bridge select call failed; retrying");
                continue;
            }
            catch (ObjectDisposedException exception)
            {
                Log.Verbose(exception, "The network-play bridge socket was closed");
                break;
            }
            catch (ArgumentException exception)
            {
                Log.Debug(exception, "The network-play bridge selected an invalid socket");
                break;
            }

            if (_stopping)
            {
                break;
            }

            if (readable.Contains(_local))
            {
                DrainCore();
            }

            if (readable.Contains(_transport.Socket))
            {
                DrainTransport();
            }

            _transport.Maintain();
        }
    }

    private void DrainCore()
    {
        while (!_stopping && _local.Poll(0, SelectMode.SelectRead))
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int received;
            try
            {
                received = _local.ReceiveFrom(_receiveBuffer, ref from);
            }
            catch (SocketException exception)
            {
                Log.Verbose(exception, "A core network frame could not be received");
                return;
            }
            catch (ObjectDisposedException exception)
            {
                Log.Verbose(exception, "The network-play bridge was closed while receiving a core frame");
                return;
            }

            if (received <= EthernetFrame.HeaderLength
                || from is not IPEndPoint source
                || !source.Address.Equals(IPAddress.Loopback)
                || source.Port != _corePort)
            {
                continue;
            }

            HandleCoreFrame(_receiveBuffer.AsSpan(0, received));
        }
    }

    private void DrainTransport()
    {
        while (!_stopping && _transport.TryReceive(_receiveBuffer, out int received))
        {
            if (received <= NetplayFraming.HeaderLength)
            {
                continue;
            }

            ReadOnlySpan<byte> packet = _receiveBuffer.AsSpan(0, received);
            if (!NetplayFraming.TryUnwrap(packet, out ReadOnlySpan<byte> frame, out byte originSlot))
            {
                Interlocked.Increment(ref _framesDropped);
                continue;
            }

            HandlePeerFrame(frame, originSlot, packet);
        }
    }

    private void HandleCoreFrame(ReadOnlySpan<byte> frame)
    {
        Interlocked.Increment(ref _framesFromCore);
        ulong sourceMac = EthernetFrame.SourceMac(frame);
        if (sourceMac != 0 && !EthernetFrame.IsMulticast(sourceMac) && _guestMac is null)
        {
            _guestMac = sourceMac;
            if (!_loggedDhcp)
            {
                _log("Network play: guest MAC " + FormatMac(sourceMac) + ".");
            }
        }

        if (_dhcp.TryHandleDhcp(frame, out byte[] dhcpReply))
        {
            SendToCore(dhcpReply);
            if (!_loggedDhcp)
            {
                _loggedDhcp = true;
                _log(
                    "Network play: guest " + _dhcp.OfferedAddress
                    + " configured; the bridge is the DHCP server and gateway.");
            }

            return;
        }

        if (_dhcp.TryHandleArp(frame, out byte[] arpReply))
        {
            SendToCore(arpReply);
            return;
        }

        if (IsDhcpTraffic(frame) || EthernetFrame.DestinationMac(frame) == ServerMac)
        {
            Interlocked.Increment(ref _framesDropped);
            return;
        }

        int length = NetplayFraming.Wrap(frame, _transport.Slot, _sendBuffer);
        if (_transport.TrySend(_sendBuffer.AsSpan(0, length)))
        {
            Interlocked.Increment(ref _framesForwarded);
            if (!_loggedFirstCoreFrame)
            {
                _loggedFirstCoreFrame = true;
                _log("Network play: guest network traffic is flowing to the lobby.");
            }
        }
        else
        {
            Interlocked.Increment(ref _framesDropped);
            if (!_loggedWaitingForPeer)
            {
                _loggedWaitingForPeer = true;
                _log("Network play: guest network traffic is ready; waiting for the other player.");
            }
        }
    }

    private void HandlePeerFrame(
        ReadOnlySpan<byte> frame,
        byte originSlot,
        ReadOnlySpan<byte> packet)
    {
        if (originSlot == _transport.Slot)
        {
            // A host-relayed broadcast can echo a leaf's own frame back to it.
            Interlocked.Increment(ref _framesDropped);
            return;
        }

        if (!_loggedDuplicateMac
            && _guestMac is { } localMac
            && EthernetFrame.SourceMac(frame) == localMac)
        {
            _loggedDuplicateMac = true;
            _log(
                "Network play: both consoles report MAC " + FormatMac(localMac)
                + ". Use a unique EEPROM image if the game cannot connect.");
        }

        if (IsDhcpTraffic(frame) || EthernetFrame.DestinationMac(frame) == ServerMac)
        {
            Interlocked.Increment(ref _framesDropped);
            return;
        }

        if (!_hasPeerFrame)
        {
            _hasPeerFrame = true;
            if (!_loggedFirstPeerFrame)
            {
                _loggedFirstPeerFrame = true;
                _log("Network play: game traffic is arriving from another console.");
            }
        }

        SendToCore(frame);
        if (_transport.Slot == 0
            && originSlot != 0
            && _transport.TrySend(packet, excludeSlot: originSlot))
        {
            Interlocked.Increment(ref _framesForwarded);
        }
    }

    private void SendToCore(ReadOnlySpan<byte> frame)
    {
        try
        {
            int sent = _local.SendTo(frame, _coreEndpoint);
            if (sent > 0)
            {
                Interlocked.Increment(ref _framesToCore);
            }
        }
        catch (SocketException exception)
        {
            Interlocked.Increment(ref _framesDropped);
            Log.Verbose(exception, "A network-play frame could not be delivered to the core");
        }
        catch (ObjectDisposedException exception)
        {
            // Shutdown race.
            Log.Verbose(exception, "The network-play bridge was closed while delivering a frame");
        }
    }

    private static void NoOpLog(string message)
    {
        _ = message;
    }

    private static bool IsDhcpTraffic(ReadOnlySpan<byte> frame)
    {
        return EthernetFrame.TryGetUdp(
                   frame,
                   out _,
                   out _,
                   out _,
                   out _,
                   out _,
                   out ushort sourcePort,
                   out ushort destinationPort)
               && (sourcePort is 67 or 68 || destinationPort is 67 or 68);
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

    private static string FormatMac(ulong mac)
    {
        string hex = mac.ToString("X12", System.Globalization.CultureInfo.InvariantCulture);
        return string.Create(
            17,
            hex,
            static (span, value) =>
            {
                int source = 0;
                for (int index = 0; index < span.Length; index++)
                {
                    if ((index % 3) == 2)
                    {
                        span[index] = ':';
                    }
                    else
                    {
                        span[index] = value[source++];
                    }
                }
            });
    }
}
