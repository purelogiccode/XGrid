using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// A lightweight WebSocket client for the lobby's room presence channel. It
/// delivers room snapshots (slots, readiness, local player counts and transport)
/// and lets the dialog report readiness and its selected transport.
/// </summary>
internal sealed class LobbySignalClient : IDisposable
{
    private const int MaxMessageBytes = 256 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly byte[] ReadyPayload = Encoding.UTF8.GetBytes("{\"type\":\"ready\"}");
    private static readonly byte[] NotReadyPayload = Encoding.UTF8.GetBytes("{\"type\":\"not-ready\"}");

    private readonly NetplayRoom _room;
    private readonly Action<RoomStatus>? _onSnapshot;
    private readonly Action<string>? _log;
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private Task? _receiveTask;
    private RoomStatus? _snapshot;
    private int _connected;
    private int _disposed;

    /// <summary>Initializes a signaling client for one room.</summary>
    /// <param name="room">Room descriptor containing the signaling endpoint and slot token.</param>
    /// <param name="onSnapshot">Optional callback invoked when a room snapshot arrives.</param>
    /// <param name="log">Optional diagnostic sink.</param>
    public LobbySignalClient(
        NetplayRoom room,
        Action<RoomStatus>? onSnapshot = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(room);
        _room = room;
        _onSnapshot = onSnapshot;
        _log = log;
    }

    /// <summary>Gets a value indicating whether the signaling socket is connected.</summary>
    public bool IsConnected => Volatile.Read(ref _connected) == 1;

    /// <summary>Gets the latest room snapshot received from the lobby.</summary>
    public RoomStatus? Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>Builds the room's WebSocket signaling URI.</summary>
    /// <param name="room">Room descriptor.</param>
    /// <returns>The absolute <c>ws</c> or <c>wss</c> URI.</returns>
    internal static Uri BuildUri(NetplayRoom room)
    {
        ArgumentNullException.ThrowIfNull(room);
        bool secure = string.Equals(room.LobbyUri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal);
        string scheme = secure ? "wss" : "ws";
        string host = string.IsNullOrWhiteSpace(room.SignalHost) ? room.LobbyUri.Host : room.SignalHost;
        int port = room.SignalPort > 0
            ? room.SignalPort
            : room.LobbyUri.IsDefaultPort ? (secure ? 443 : 80) : room.LobbyUri.Port;
        string path = string.IsNullOrWhiteSpace(room.SignalPath) ? "/v1/signal" : room.SignalPath;
        var builder = new UriBuilder(scheme, host, port)
        {
            Path = path,
            Query = "room=" + Uri.EscapeDataString(room.JoinCode),
        };
        return builder.Uri;
    }

    /// <summary>Connects to the signaling endpoint with the slot token and starts receiving snapshots.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the socket is connected.</returns>
    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            _cancellation.Token,
            cancellationToken);
        _socket.Options.SetRequestHeader(
            "Authorization",
            "Bearer " + _room.Token.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
        await _socket.ConnectAsync(BuildUri(_room), linked.Token).ConfigureAwait(false);
        Volatile.Write(ref _connected, 1);
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_cancellation.Token), CancellationToken.None);
    }

    /// <summary>Reports whether this console is ready to start.</summary>
    /// <param name="ready">True for ready, false for not ready.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task SendReadyAsync(bool ready, CancellationToken cancellationToken)
    {
        return SendPayloadAsync(ready ? ReadyPayload : NotReadyPayload, cancellationToken);
    }

    /// <summary>Reports the selected transport mode for display in room status.</summary>
    /// <param name="mode">Selected transport mode.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task SendTransportAsync(LobbyTransportMode mode, CancellationToken cancellationToken)
    {
        string value = mode switch
        {
            LobbyTransportMode.Direct => "direct",
            LobbyTransportMode.Relay => "relay",
            _ => "auto",
        };
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["type"] = "transport",
                ["mode"] = value,
            });
        return SendPayloadAsync(payload, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _connected, 0);
        _cancellation.Cancel();
        try
        {
            _socket.Abort();
        }
        catch (ObjectDisposedException exception)
        {
            Log.Verbose(exception, "The lobby signaling socket was already closed");
        }

        _socket.Dispose();
        Task? receive = _receiveTask;
        _receiveTask = null;
        if (receive is null || receive.IsCompleted)
        {
            _cancellation.Dispose();
            _sendGate.Dispose();
        }
    }

    private async Task SendPayloadAsync(byte[] payload, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsConnected)
        {
            return;
        }

        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket
                    .SendAsync(
                        new ArraySegment<byte>(payload),
                        WebSocketMessageType.Text,
                        endOfMessage: true,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is WebSocketException
                                              or IOException
                                              or ObjectDisposedException
                                              or OperationCanceledException)
        {
            Log.Debug(exception, "A lobby signaling message could not be sent");
        }
        finally
        {
            _ = _sendGate.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[8192];
        using var message = new MemoryStream();
        try
        {
            while (!cancellationToken.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await _socket
                    .ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                    .ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                if (result.Count > MaxMessageBytes - message.Length)
                {
                    Log.Debug("The lobby signaling message exceeded {Bytes} bytes", MaxMessageBytes);
                    return;
                }

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                string json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                LobbySignalMessage? signal;
                try
                {
                    signal = JsonSerializer.Deserialize<LobbySignalMessage>(json, JsonOptions);
                }
                catch (JsonException exception)
                {
                    Log.Debug(exception, "The lobby signaling message was not valid JSON");
                    continue;
                }

                Handle(signal);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException
                                              or WebSocketException
                                              or IOException
                                              or ObjectDisposedException)
        {
            Volatile.Write(ref _connected, 0);
            Log.Debug(exception, "The lobby signaling receive loop ended");
        }
        finally
        {
            Volatile.Write(ref _connected, 0);
        }
    }

    private void Handle(LobbySignalMessage? signal)
    {
        if (signal is null)
        {
            return;
        }

        if (signal.Room is { } status)
        {
            if (status.Players is null || status.Spectators is null)
            {
                status = status with
                {
                    Players = status.Players ?? [],
                    Spectators = status.Spectators ?? [],
                };
            }

            Volatile.Write(ref _snapshot, status);
            try
            {
                _onSnapshot?.Invoke(status);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                                                  or ObjectDisposedException)
            {
                _log?.Invoke("Lobby signaling callback failed: " + exception.Message);
            }
        }
        else if (string.Equals(signal.Type, "error", StringComparison.Ordinal)
                 && !string.IsNullOrWhiteSpace(signal.Message))
        {
            _log?.Invoke("Lobby signaling: " + signal.Message);
        }
    }
}
