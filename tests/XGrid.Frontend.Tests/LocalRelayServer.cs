using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Tests;

/// <summary>
/// A loopback TCP relay for the Chihiro cabinet-link test. It reads the
/// connect header, pairs the two slots of a room, sends the paired preamble and
/// then copies bytes transparently in both directions.
/// </summary>
internal sealed class LocalRelayServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _acceptTask;
    private readonly Dictionary<(ulong Room, byte Slot), TcpClient> _pending = new();
    private readonly Lock _gate = new();
    private bool _disposed;

    public LocalRelayServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _acceptTask = AcceptLoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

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

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        TcpClient? peer = null;
        try
        {
            byte[] connect = new byte[LobbyRelayProtocol.ConnectSize];
            await client
                .GetStream()
                .ReadExactlyAsync(connect, _cancellation.Token)
                .ConfigureAwait(false);
            if (!LobbyRelayProtocol.TryDecodeConnect(
                    connect,
                    out ulong roomId,
                    out _,
                    out byte slot))
            {
                client.Dispose();
                return;
            }

            lock (_gate)
            {
                var key = (roomId, slot);
                if (_pending.Remove(key, out TcpClient? stale))
                {
                    stale.Dispose();
                }

                var other = (roomId, (byte)(1 - slot));
                if (!_pending.Remove(other, out peer))
                {
                    _pending[key] = client;
                    return;
                }
            }

            byte[] paired = LobbyRelayProtocol.PairedPreamble.ToArray();
            await client
                .GetStream()
                .WriteAsync(paired, _cancellation.Token)
                .ConfigureAwait(false);
            await peer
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
                                              or ObjectDisposedException)
        {
            client.Dispose();
            peer?.Dispose();
        }
    }

    private async Task CopyAsync(TcpClient first, TcpClient second)
    {
        try
        {
            Task forward = first.GetStream().CopyToAsync(second.GetStream(), _cancellation.Token);
            Task backward = second.GetStream().CopyToAsync(first.GetStream(), _cancellation.Token);
            await Task.WhenAny(forward, backward).ConfigureAwait(false);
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
            foreach (TcpClient client in _pending.Values)
            {
                client.Dispose();
            }
            _pending.Clear();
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
