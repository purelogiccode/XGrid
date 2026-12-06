using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Tests;

/// <summary>
/// A loopback rendezvous server for the UDP network-play transport. It records
/// each slot's public endpoint and sends the peer endpoint to both sides; after
/// that the transport punches and carries game frames directly, exactly as it
/// does against the production lobby.
/// </summary>
internal sealed class LocalLobbyServer : IDisposable
{
    private readonly Socket _socket;
    private readonly Thread _thread;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Dictionary<(ulong Room, byte Slot), IPEndPoint> _endpoints = new();
    private readonly Lock _gate = new();
    private bool _disposed;

    public LocalLobbyServer()
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "XGrid local lobby",
        };
        _thread.Start();
    }

    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    private void Loop()
    {
        byte[] buffer = new byte[LobbyProtocol.MaxDatagramSize];
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                if (!_socket.Poll(50_000, SelectMode.SelectRead))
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
                length = _socket.ReceiveFrom(buffer, ref from);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            if (!LobbyDatagramCodec.TryDecode(buffer.AsSpan(0, length), out LobbyDatagram datagram))
            {
                continue;
            }

            var source = (IPEndPoint)from;
            lock (_gate)
            {
                switch (datagram.Type)
                {
                    case LobbyDatagramType.Register:
                    case LobbyDatagramType.Keepalive:
                        _endpoints[(datagram.RoomId, datagram.Slot)] = source;
                        Send(
                            new LobbyDatagram(
                                LobbyDatagramType.RegisterAck,
                                datagram.Slot,
                                datagram.RoomId,
                                datagram.Token,
                                0,
                                null,
                                0,
                                LobbyTransportMode.Direct),
                            source);
                        PublishPeers(datagram.RoomId);
                        break;
                    case LobbyDatagramType.Bye:
                        _endpoints.Remove((datagram.RoomId, datagram.Slot));
                        break;
                }
            }
        }
    }

    private void PublishPeers(ulong roomId)
    {
        if (!_endpoints.TryGetValue((roomId, 0), out IPEndPoint? host) ||
            !_endpoints.TryGetValue((roomId, 1), out IPEndPoint? join))
        {
            return;
        }

        Send(
            new LobbyDatagram(
                LobbyDatagramType.Peer,
                0,
                roomId,
                Guid.Empty,
                0,
                join,
                0,
                LobbyTransportMode.Direct),
            host);
        Send(
            new LobbyDatagram(
                LobbyDatagramType.Peer,
                1,
                roomId,
                Guid.Empty,
                0,
                host,
                0,
                LobbyTransportMode.Direct),
            join);
    }

    private void Send(in LobbyDatagram datagram, IPEndPoint destination)
    {
        Span<byte> packet = stackalloc byte[LobbyDatagramCodec.Size];
        int length = LobbyDatagramCodec.Encode(packet, datagram);
        try
        {
            _ = _socket.SendTo(packet[..length], destination);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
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
        _thread.Join(TimeSpan.FromSeconds(2));
        _cancellation.Dispose();
    }
}
