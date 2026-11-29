using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// Carries a Chihiro cabinet link through the lobby's TCP control relay. The
/// core still sees its normal point-to-point socket netdev: the shell provides
/// the loopback endpoint and pipes the bytes to the relay.
/// </summary>
/// <remarks>
/// Cabinet 1 is the host. Its core listens on the loopback endpoint and the
/// shell connects to it; cabinet 2's shell listens on the endpoint and its core
/// connects. The lobby pairs the two relay connections and carries the link
/// transparently. The online mode supports two cabinets.
/// </remarks>
internal sealed class ChihiroLinkSession : IDisposable
{
    private readonly NetplayRoom _room;
    private readonly bool _isHost;
    private readonly int _localPort;
    private readonly ChihiroLinkSettings _launchLink;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cancellation = new();
    private TcpListener? _listener;
    private TcpClient? _xemu;
    private TcpClient? _relay;
    private Task? _task;
    private volatile bool _relayConnected;
    private volatile bool _xemuConnected;
    private volatile bool _closed;
    private volatile string? _lastError;
    private bool _disposed;

    /// <summary>Creates a cabinet-link session for one side of a lobby room.</summary>
    /// <param name="room">Room descriptor returned by the lobby.</param>
    /// <param name="isHost">True for cabinet 1, false for cabinet 2.</param>
    /// <param name="log">Optional diagnostic sink; may be called from the link thread.</param>
    public ChihiroLinkSession(NetplayRoom room, bool isHost, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(room);
        if (string.IsNullOrWhiteSpace(room.ControlRelayHost) || room.ControlRelayPort is < 1 or > 65535)
        {
            throw new InvalidOperationException("The lobby did not provide a TCP cabinet-link relay.");
        }

        _room = room;
        _isHost = isHost;
        _log = log ?? NoOpLog;
        _localPort = AllocateLocalPort();
        _launchLink = new ChihiroLinkSettings
        {
            Enabled = true,
            Cabinets = 2,
            Cabinet = isHost ? 1 : 2,
            Host = IPAddress.Loopback.ToString(),
            Port = _localPort - 2,
        };
    }

    /// <summary>Gets the link settings the core launch should use.</summary>
    public ChihiroLinkSettings LaunchLink => _launchLink.Clone();

    /// <summary>Gets the human join code.</summary>
    public string RoomCode => _room.JoinCode;

    /// <summary>Gets a value indicating whether this peer is cabinet 1.</summary>
    public bool IsHost => _isHost;

    /// <summary>Gets the loopback port shared by the core and the shell.</summary>
    public int LocalPort => _localPort;

    /// <summary>Gets a value indicating whether the lobby relay is paired.</summary>
    public bool RelayConnected => _relayConnected;

    /// <summary>Gets a value indicating whether the local core is connected.</summary>
    public bool CoreConnected => _xemuConnected;

    /// <summary>Gets a short human-readable status for the game view and dialog.</summary>
    public string StatusText
    {
        get
        {
            if (_lastError is { Length: > 0 } error)
            {
                return "Room " + RoomCode + " - cabinet link failed: " + error;
            }

            if (_disposed || _closed)
            {
                return "Cabinet link closed";
            }

            if (!_xemuConnected && !_relayConnected)
            {
                return IsHost
                    ? "Room " + RoomCode + " - waiting for cabinet 2 and the local cabinet"
                    : "Room " + RoomCode + " - waiting for cabinet 1 and the local cabinet";
            }

            if (!_relayConnected)
            {
                return IsHost
                    ? "Room " + RoomCode + " - local cabinet ready, waiting for cabinet 2"
                    : "Room " + RoomCode + " - local cabinet ready, waiting for cabinet 1";
            }

            if (!_xemuConnected)
            {
                return "Room " + RoomCode + " - relay paired, waiting for the local cabinet";
            }

            return "Room " + RoomCode + " - cabinet link connected (relay)";
        }
    }

    /// <summary>Starts the local endpoint and the relay-forwarding task.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_task is not null)
        {
            return;
        }

        if (!_isHost)
        {
            // The core connects to this endpoint as soon as it starts. Start
            // listening synchronously so the launch cannot race the listener.
            _listener = new TcpListener(IPAddress.Loopback, _localPort);
            _listener.Start();
        }

        _task = Task.Run(RunAsync);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Cancel();
        try
        {
            _listener?.Stop();
        }
        catch (SocketException exception)
        {
            // Already stopped.
            Log.Debug(exception, "The cabinet-link listener was already stopped");
        }

        _xemu?.Dispose();
        _relay?.Dispose();
        Task? task = _task;
        _task = null;
        bool completed = true;
        if (task is not null)
        {
            try
            {
                completed = task.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException exception)
            {
                // The task's own catch records the failure.
                Log.Debug(exception, "The cabinet-link worker ended with an exception");
            }
        }

        if (_room.IsHost)
        {
            _ = LobbyRoomCloser.CloseHostedRoomAsync(_room);
        }

        if (completed)
        {
            _cancellation.Dispose();
        }
    }

    private async Task RunAsync()
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);
        try
        {
            Task<TcpClient> relayTask = ConnectRelayWithRetryAsync(linked.Token);
            Task<TcpClient> coreTask = _isHost
                ? ConnectCoreWithRetryAsync(linked.Token)
                : AcceptCoreAsync(linked.Token);
            Task first = await Task.WhenAny(relayTask, coreTask).ConfigureAwait(false);
            if (first == relayTask)
            {
                _relay = await relayTask.ConfigureAwait(false);
                _relayConnected = true;
                _xemu = await coreTask.ConfigureAwait(false);
                _xemuConnected = true;
            }
            else
            {
                _xemu = await coreTask.ConfigureAwait(false);
                _xemuConnected = true;
                _relay = await relayTask.ConfigureAwait(false);
                _relayConnected = true;
            }

            _log(
                _isHost
                    ? "Cabinet link: cabinet 1 is paired with cabinet 2."
                    : "Cabinet link: cabinet 2 is paired with cabinet 1.");
            await PumpAsync(_xemu, _relay, linked.Token).ConfigureAwait(false);
            _log("Cabinet link: the relay stream closed.");
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
            Log.Debug("The cabinet-link session was cancelled");
        }
        catch (Exception exception) when (exception is SocketException
                                              or IOException
                                              or InvalidOperationException
                                              or TimeoutException)
        {
            _lastError = exception.Message;
            _log("Cabinet link failed: " + exception.Message);
        }
        finally
        {
            linked.Cancel();
            _closed = true;
            _xemu?.Dispose();
            _relay?.Dispose();
            _listener?.Stop();
        }
    }

    private async Task<TcpClient> ConnectRelayWithRetryAsync(CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                TcpClient client = await LobbyTcpRelay
                    .ConnectAsync(
                        _room.ControlRelayHost,
                        _room.ControlRelayPort,
                        _room.RoomId,
                        _room.Token,
                        _isHost ? (byte)0 : (byte)1,
                        cancellationToken)
                    .ConfigureAwait(false);
                _relayConnected = true;
                return client;
            }
            catch (Exception exception) when (exception is SocketException
                                                  or IOException
                                                  or TimeoutException)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw;
                }

                _log("Cabinet link: relay not ready (" + exception.Message + "); retrying.");
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<TcpClient> ConnectCoreWithRetryAsync(CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var client = new TcpClient
            {
                NoDelay = true,
            };
            try
            {
                await client
                    .ConnectAsync(IPAddress.Loopback, _localPort, cancellationToken)
                    .ConfigureAwait(false);
                _xemuConnected = true;
                return client;
            }
            catch (SocketException exception)
            {
                Log.Verbose(exception, "Waiting for the local cabinet link endpoint");
                client.Dispose();
                if (DateTime.UtcNow >= deadline)
                {
                    throw new TimeoutException(
                        "The local cabinet did not open its link endpoint: " + exception.Message,
                        exception);
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Log.Debug(exception, "The local cabinet-link connection failed");
                client.Dispose();
                throw;
            }
        }
    }

    private async Task<TcpClient> AcceptCoreAsync(CancellationToken cancellationToken)
    {
        TcpListener listener = _listener
                               ?? throw new InvalidOperationException("The cabinet link listener is not started.");
        TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
        client.NoDelay = true;
        _xemuConnected = true;
        return client;
    }

    private static async Task PumpAsync(
        TcpClient core,
        TcpClient relay,
        CancellationToken cancellationToken)
    {
        NetworkStream coreStream = core.GetStream();
        NetworkStream relayStream = relay.GetStream();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task up = CopyAsync(coreStream, relayStream, linked.Token);
        Task down = CopyAsync(relayStream, coreStream, linked.Token);
        _ = await Task.WhenAny(up, down).ConfigureAwait(false);
        linked.Cancel();
        try
        {
            await Task.WhenAll(up, down).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException
                                              or IOException
                                              or ObjectDisposedException)
        {
            // Either side closed; the caller reports the end of the session.
            Log.Debug(exception, "A cabinet-link stream closed");
        }
    }

    private static async Task CopyAsync(
        NetworkStream source,
        NetworkStream destination,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16 * 1024];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                await destination
                    .WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException
                                              or IOException
                                              or ObjectDisposedException)
        {
            // The other copy task or the owner closes the stream.
            Log.Debug(exception, "A cabinet-link copy stopped");
        }
    }

    private static int AllocateLocalPort()
    {
        for (int attempt = 0; attempt < 32; attempt++)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            if (port is > 3 and < 65534)
            {
                return port;
            }
        }

        throw new InvalidOperationException("Could not allocate a loopback port for the cabinet link.");
    }

    private static void NoOpLog(string message)
    {
        _ = message;
    }
}
