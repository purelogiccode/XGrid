using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Tests;

/// <summary>
/// A loopback rendezvous and host-star UDP relay for the authenticated v2
/// network-play transport. It verifies slot-token HMAC tags, exchanges
/// host/leaf endpoints, signs its replies and relays wrapped game datagrams
/// exactly as the production lobby does.
/// </summary>
internal sealed class LocalLobbyServer : IDisposable
{
    private readonly Socket _socket;
    private readonly Socket _relaySocket;
    private readonly Thread _thread;
    private readonly Thread _relayThread;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Dictionary<ulong, Dictionary<byte, Guid>> _rooms = [];
    private readonly Dictionary<(ulong Room, byte Slot), IPEndPoint> _endpoints = [];
    private readonly Dictionary<(ulong Room, byte Slot), IPEndPoint> _relayEndpoints = [];
    private readonly Lock _gate = new();
    private bool _disposed;
    private long _relayPacketsForwarded;

    public LocalLobbyServer()
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _relaySocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _relaySocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _thread = new Thread(() => Loop(_socket, isRelay: false))
        {
            IsBackground = true,
            Name = "XGrid local lobby",
        };
        _relayThread = new Thread(() => Loop(_relaySocket, isRelay: true))
        {
            IsBackground = true,
            Name = "XGrid local relay",
        };
        _thread.Start();
        _relayThread.Start();
    }

    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    public int RelayPort => ((IPEndPoint)_relaySocket.LocalEndPoint!).Port;

    public long RelayPacketsForwarded => Interlocked.Read(ref _relayPacketsForwarded);

    public bool HasEndpoint(ulong roomId, byte slot)
    {
        lock (_gate)
        {
            return _endpoints.ContainsKey((roomId, slot));
        }
    }

    public void RegisterRoom(ulong roomId, params Guid[] slotTokens)
    {
        ArgumentNullException.ThrowIfNull(slotTokens);
        lock (_gate)
        {
            var tokens = new Dictionary<byte, Guid>();
            for (int slot = 0; slot < slotTokens.Length; slot++)
            {
                tokens[(byte)slot] = slotTokens[slot];
            }

            _rooms[roomId] = tokens;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Cancel();
        _socket.Dispose();
        _relaySocket.Dispose();
        _thread.Join(TimeSpan.FromSeconds(2));
        _relayThread.Join(TimeSpan.FromSeconds(2));
        _cancellation.Dispose();
    }

    private void Loop(Socket socket, bool isRelay)
    {
        byte[] buffer = new byte[LobbyProtocol.MaxDatagramSize];
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                if (!socket.Poll(50_000, SelectMode.SelectRead))
                {
                    continue;
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int length;
            try
            {
                length = socket.ReceiveFrom(buffer, ref from);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            if (length <= 0 || from is not IPEndPoint source)
            {
                continue;
            }

            ReadOnlySpan<byte> packet = buffer.AsSpan(0, length);
            lock (_gate)
            {
                if (isRelay)
                {
                    HandleRelayPacket(socket, packet, source);
                }
                else
                {
                    HandleRendezvousPacket(socket, packet, source);
                }
            }
        }
    }

    private void HandleRendezvousPacket(Socket socket, ReadOnlySpan<byte> packet, IPEndPoint source)
    {
        if (!LobbyDatagramCodec.TryDecode(packet, out LobbyDatagram datagram)
            || !TryGetToken(datagram.RoomId, datagram.Slot, out Guid token)
            || !LobbyDatagramCodec.VerifyTag(packet, token))
        {
            return;
        }

        switch (datagram.Type)
        {
            case LobbyDatagramType.Register:
            case LobbyDatagramType.Keepalive:
                _endpoints[(datagram.RoomId, datagram.Slot)] = source;
                _endpoints.TryGetValue((datagram.RoomId, 0), out IPEndPoint? host);
                SendDatagram(
                    socket,
                    new LobbyDatagram(
                        LobbyDatagramType.RegisterAck,
                        datagram.Slot,
                        datagram.RoomId,
                        Guid.Empty,
                        0,
                        datagram.Slot == 0 ? null : host,
                        datagram.RelayPort,
                        LobbyTransportMode.Auto),
                    source,
                    token);
                if (datagram.Slot == 0)
                {
                    SendLeavesToHost(socket, datagram.RoomId, source, token);
                    SendHostToLeaves(socket, datagram.RoomId);
                }
                else
                {
                    if (host is not null)
                    {
                        SendPeer(socket, datagram.RoomId, datagram.Slot, source, host, 0);
                        if (TryGetToken(datagram.RoomId, 0, out Guid hostToken))
                        {
                            SendPeer(socket, datagram.RoomId, 0, host, source, datagram.Slot, hostToken);
                        }
                    }
                }

                break;
            case LobbyDatagramType.Bye:
                _endpoints.Remove((datagram.RoomId, datagram.Slot));
                break;
        }
    }

    private void HandleRelayPacket(Socket socket, ReadOnlySpan<byte> packet, IPEndPoint source)
    {
        if (LobbyDatagramCodec.IsLobbyDatagram(packet))
        {
            if (!LobbyDatagramCodec.TryDecode(packet, out LobbyDatagram datagram)
                || !TryGetToken(datagram.RoomId, datagram.Slot, out Guid token)
                || !LobbyDatagramCodec.VerifyTag(packet, token))
            {
                return;
            }

            switch (datagram.Type)
            {
                case LobbyDatagramType.RelayHello:
                case LobbyDatagramType.Register:
                case LobbyDatagramType.Keepalive:
                    _relayEndpoints[(datagram.RoomId, datagram.Slot)] = source;
                    _relayEndpoints.TryGetValue((datagram.RoomId, 0), out IPEndPoint? host);
                    SendDatagram(
                        socket,
                        new LobbyDatagram(
                            LobbyDatagramType.RelayAck,
                            datagram.Slot,
                            datagram.RoomId,
                            Guid.Empty,
                            0,
                            datagram.Slot == 0 ? null : host,
                            RelayPort,
                            LobbyTransportMode.Relay),
                        source,
                        token);
                    break;
                case LobbyDatagramType.Bye:
                    _relayEndpoints.Remove((datagram.RoomId, datagram.Slot));
                    break;
            }

            return;
        }

        if (!TryFindRelaySlot(source, out ulong roomId, out byte senderSlot))
        {
            return;
        }

        byte[] wrapped = new byte[LobbyRelayData.HeaderSize + packet.Length];
        int wrappedLength = LobbyRelayData.Wrap(wrapped, senderSlot, packet);
        if (senderSlot == 0)
        {
            foreach (((ulong entryRoom, byte entrySlot), IPEndPoint endpoint) in _relayEndpoints)
            {
                if (entryRoom == roomId && entrySlot != 0)
                {
                    SendRaw(socket, wrapped.AsSpan(0, wrappedLength), endpoint);
                    _ = Interlocked.Increment(ref _relayPacketsForwarded);
                }
            }
        }
        else if (_relayEndpoints.TryGetValue((roomId, 0), out IPEndPoint? host))
        {
            SendRaw(socket, wrapped.AsSpan(0, wrappedLength), host);
            _ = Interlocked.Increment(ref _relayPacketsForwarded);
        }
    }

    private bool TryFindRelaySlot(IPEndPoint source, out ulong roomId, out byte slot)
    {
        roomId = 0;
        slot = 0;
        foreach (((ulong room, byte candidateSlot), IPEndPoint endpoint) in _relayEndpoints)
        {
            if (EndpointsEqual(endpoint, source))
            {
                roomId = room;
                slot = candidateSlot;
                return true;
            }
        }

        return false;
    }

    private bool TryGetToken(ulong roomId, byte slot, out Guid token)
    {
        token = default;
        return _rooms.TryGetValue(roomId, out Dictionary<byte, Guid>? tokens)
               && tokens.TryGetValue(slot, out token)
               && token != Guid.Empty;
    }

    private void SendLeavesToHost(Socket socket, ulong roomId, IPEndPoint host, Guid hostToken)
    {
        foreach (((ulong room, byte slot), IPEndPoint endpoint) in _endpoints)
        {
            if (room == roomId && slot != 0)
            {
                SendPeer(socket, roomId, 0, host, endpoint, slot, hostToken);
            }
        }
    }

    private void SendHostToLeaves(Socket socket, ulong roomId)
    {
        if (!_endpoints.TryGetValue((roomId, 0), out IPEndPoint? host))
        {
            return;
        }

        foreach (((ulong room, byte slot), IPEndPoint endpoint) in _endpoints)
        {
            if (room == roomId && slot != 0 && TryGetToken(roomId, slot, out Guid token))
            {
                SendPeer(socket, roomId, slot, endpoint, host, 0, token);
            }
        }
    }

    private void SendPeer(
        Socket socket,
        ulong roomId,
        byte recipientSlot,
        IPEndPoint recipient,
        IPEndPoint peer,
        byte peerSlot,
        Guid? recipientToken = null)
    {
        if (recipientToken is null)
        {
            if (!TryGetToken(roomId, recipientSlot, out Guid resolved))
            {
                return;
            }

            recipientToken = resolved;
        }

        SendDatagram(
            socket,
            new LobbyDatagram(
                LobbyDatagramType.Peer,
                recipientSlot,
                roomId,
                Guid.Empty,
                0,
                peer,
                0,
                LobbyTransportMode.Auto,
                peerSlot),
            recipient,
            recipientToken.Value);
    }

    private void SendDatagram(
        Socket socket,
        in LobbyDatagram datagram,
        IPEndPoint destination,
        Guid token)
    {
        Span<byte> packet = stackalloc byte[LobbyDatagramCodec.Size];
        int length = LobbyDatagramCodec.Encode(packet, datagram);
        if (!LobbyDatagramCodec.TrySign(packet, token))
        {
            return;
        }

        SendRaw(socket, packet[..length], destination);
    }

    private static void SendRaw(Socket socket, ReadOnlySpan<byte> packet, IPEndPoint destination)
    {
        try
        {
            _ = socket.SendTo(packet, destination);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
    }

    private static bool EndpointsEqual(IPEndPoint left, IPEndPoint right)
    {
        return left.Port == right.Port && left.Address.Equals(right.Address);
    }
}
