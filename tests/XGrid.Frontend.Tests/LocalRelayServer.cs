using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Tests;

/// <summary>
/// A loopback v2 TCP relay for the Chihiro cabinet-link test. It sends the
/// fresh challenge, verifies the slot-token proof, pairs the host with the next
/// leaf, sends the paired preamble and then copies bytes transparently.
/// </summary>
internal sealed class LocalRelayServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _acceptTask;
    private readonly Dictionary<ulong, Dictionary<byte, Guid>> _rooms = [];
    private readonly List<(ulong Room, TcpClient Client)> _pendingHosts = [];
    private readonly Dictionary<(ulong Room, byte Slot), TcpClient> _pendingLeaves = [];
    private readonly Lock _gate = new();
    private bool _disposed;

    public LocalRelayServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _acceptTask = AcceptLoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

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

    private async Task AcceptLoopAsync()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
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

            client.NoDelay = true;
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        bool keepOpen = false;
        TcpClient? peer = null;
        try
        {
            NetworkStream stream = client.GetStream();
            byte[] nonce = RandomNumberGenerator.GetBytes(LobbyRelayProtocol.ChallengeNonceSize);
            byte[] challenge = new byte[LobbyRelayProtocol.ChallengeSize];
            _ = LobbyRelayProtocol.EncodeChallenge(challenge, nonce);
            await stream.WriteAsync(challenge, _cancellation.Token).ConfigureAwait(false);

            byte[] connect = new byte[LobbyRelayProtocol.ConnectSize];
            await stream.ReadExactlyAsync(connect, _cancellation.Token).ConfigureAwait(false);
            byte requestedSlot = connect.Length > 6 ? connect[6] : (byte)255;
            ulong requestedRoom = connect.Length >= 16
                ? BinaryPrimitives.ReadUInt64LittleEndian(connect.AsSpan(8, 8))
                : 0;
            if (!TryVerify(connect, requestedRoom, requestedSlot, nonce))
            {
                client.Dispose();
                return;
            }

            byte localSlot;
            byte peerSlot;
            lock (_gate)
            {
                if (requestedSlot == 0)
                {
                    if (TryTakeLeafLocked(requestedRoom, out byte leafSlot, out TcpClient? leaf))
                    {
                        peer = leaf;
                        localSlot = 0;
                        peerSlot = leafSlot;
                    }
                    else
                    {
                        _pendingHosts.Add((requestedRoom, client));
                        keepOpen = true;
                        return;
                    }
                }
                else
                {
                    int hostIndex = _pendingHosts.FindIndex(entry => entry.Room == requestedRoom);
                    if (hostIndex >= 0)
                    {
                        peer = _pendingHosts[hostIndex].Client;
                        _pendingHosts.RemoveAt(hostIndex);
                        localSlot = requestedSlot;
                        peerSlot = 0;
                    }
                    else
                    {
                        var key = (requestedRoom, requestedSlot);
                        if (_pendingLeaves.Remove(key, out TcpClient? stale))
                        {
                            stale.Dispose();
                        }

                        _pendingLeaves[key] = client;
                        keepOpen = true;
                        return;
                    }
                }
            }

            keepOpen = true;
            byte[] paired = new byte[LobbyRelayProtocol.PairedSize];
            _ = LobbyRelayProtocol.EncodePaired(paired, localSlot, peerSlot);
            await stream.WriteAsync(paired, _cancellation.Token).ConfigureAwait(false);
            _ = LobbyRelayProtocol.EncodePaired(paired, peerSlot, localSlot);
            await peer!
                .GetStream()
                .WriteAsync(paired, _cancellation.Token)
                .ConfigureAwait(false);
            await CopyAsync(client, peer).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            client.Dispose();
            peer?.Dispose();
        }
        catch (Exception exception) when (exception is IOException
                                              or SocketException
                                              or ObjectDisposedException
                                              or EndOfStreamException)
        {
            client.Dispose();
            peer?.Dispose();
        }
        finally
        {
            if (!keepOpen)
            {
                client.Dispose();
            }
        }
    }

    private bool TryVerify(ReadOnlySpan<byte> connect, ulong roomId, byte slot, ReadOnlySpan<byte> nonce)
    {
        lock (_gate)
        {
            if (!_rooms.TryGetValue(roomId, out Dictionary<byte, Guid>? tokens)
                || !tokens.TryGetValue(slot, out Guid token))
            {
                return false;
            }

            return LobbyRelayProtocol.TryVerifyConnectProof(
                connect,
                token,
                nonce,
                out ulong decodedRoom,
                out byte decodedSlot)
                   && decodedRoom == roomId
                   && decodedSlot == slot;
        }
    }

    private bool TryTakeLeafLocked(ulong roomId, out byte slot, out TcpClient? client)
    {
        slot = 0;
        client = null;
        bool found = false;
        byte smallestSlot = byte.MaxValue;
        foreach (KeyValuePair<(ulong Room, byte Slot), TcpClient> entry in _pendingLeaves)
        {
            if (entry.Key.Room == roomId && entry.Key.Slot < smallestSlot)
            {
                smallestSlot = entry.Key.Slot;
                found = true;
            }
        }

        if (!found)
        {
            return false;
        }

        var key = (roomId, smallestSlot);
        if (!_pendingLeaves.Remove(key, out client))
        {
            return false;
        }

        slot = smallestSlot;
        return true;
    }

    private async Task CopyAsync(TcpClient first, TcpClient second)
    {
        try
        {
            Task forward = first.GetStream().CopyToAsync(second.GetStream(), _cancellation.Token);
            Task backward = second.GetStream().CopyToAsync(first.GetStream(), _cancellation.Token);
            _ = await Task.WhenAny(forward, backward).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException
                                              or SocketException
                                              or OperationCanceledException
                                              or ObjectDisposedException)
        {
        }
        finally
        {
            first.Dispose();
            second.Dispose();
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
        _listener.Stop();
        lock (_gate)
        {
            foreach ((ulong _, TcpClient client) in _pendingHosts)
            {
                client.Dispose();
            }

            _pendingHosts.Clear();
            foreach (TcpClient client in _pendingLeaves.Values)
            {
                client.Dispose();
            }

            _pendingLeaves.Clear();
        }

        try
        {
            _acceptTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _cancellation.Dispose();
    }
}
