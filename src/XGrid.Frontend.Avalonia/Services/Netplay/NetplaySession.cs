using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// One live network-play session: the lobby room, the UDP transport and the
/// local Ethernet bridge between xemu and the peer.
/// </summary>
internal sealed class NetplaySession : IDisposable
{
    private readonly NetplayRoom _room;
    private readonly LobbyTransportMode _configuredMode;
    private readonly int _corePort;
    private readonly int _bridgePort;
    private readonly LobbyUdpTransport _transport;
    private readonly NetplayEthernetBridge _bridge;
    private bool _disposed;

    /// <summary>Creates and wires a session. The caller must call <see cref="Start"/>.</summary>
    /// <param name="room">Room descriptor returned by the lobby.</param>
    /// <param name="mode">Requested direct/relay path.</param>
    /// <param name="log">Optional diagnostic sink.</param>
    public NetplaySession(
        NetplayRoom room,
        LobbyTransportMode mode,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(room);
        _room = room;
        _configuredMode = mode;
        (_corePort, _bridgePort) = NetplayPortAllocator.Allocate();
        _transport = new LobbyUdpTransport(
            new LobbyTransportOptions
            {
                Host = room.RendezvousHost,
                RelayHost = room.RelayHost,
                RendezvousPort = room.RendezvousPort,
                RelayPort = room.RelayPort,
                RoomId = room.RoomId,
                Token = room.Token,
                Slot = room.Slot,
                Mode = mode,
                DirectTimeout = TimeSpan.FromSeconds(3),
            });
        try
        {
            _bridge = new NetplayEthernetBridge(_corePort, _bridgePort, _transport, log);
        }
        catch
        {
            _transport.Dispose();
            throw;
        }
    }

    /// <summary>Gets the loopback tunnel the core should use.</summary>
    public XemuNetplayTunnel Tunnel => new(_corePort, _bridgePort);

    /// <summary>Gets the human join code.</summary>
    public string RoomCode => _room.JoinCode;

    /// <summary>Gets a value indicating whether this peer hosts the room.</summary>
    public bool IsHost => _room.IsHost;

    /// <summary>Gets the content id registered by the host.</summary>
    public string ContentId => _room.ContentId;

    /// <summary>Gets a value indicating whether a peer endpoint is known.</summary>
    public bool HasPeer => _transport.HasPeer;

    /// <summary>Gets a value indicating whether a peer frame has arrived.</summary>
    public bool HasPeerFrame => _bridge.HasPeerFrame;

    /// <summary>Gets the number of frames sent to the peer.</summary>
    public long FramesSent => _transport.FramesSent;

    /// <summary>Gets the number of frames received from the peer.</summary>
    public long FramesReceived => _transport.FramesReceived;

    /// <summary>Gets the guest address handed to xemu by the bridge DHCP server.</summary>
    public string GuestAddress => _bridge.GuestAddress;

    /// <summary>Gets the current transport path label.</summary>
    public string PathText => _transport.Path switch
    {
        LobbyTransportMode.Direct => "direct",
        LobbyTransportMode.Relay => "relay",
        _ => _configuredMode == LobbyTransportMode.Direct ? "direct (waiting)" : "connecting",
    };

    /// <summary>Gets a short human-readable status for the game view and the dialog.</summary>
    public string StatusText
    {
        get
        {
            if (_disposed)
            {
                return "Network play closed";
            }

            if (!_transport.HasPeer)
            {
                return IsHost
                    ? "Room " + RoomCode + " - waiting for player 2"
                    : "Room " + RoomCode + " - waiting for the host";
            }

            if (!_bridge.HasPeerFrame)
            {
                return IsHost
                    ? "Room " + RoomCode + " - player 2 joined, waiting for game traffic"
                    : "Room " + RoomCode + " - host connected, waiting for game traffic";
            }

            return "Room " + RoomCode + " - connected (" + PathText + ")";
        }
    }

    /// <summary>Starts the bridge thread. The core can be launched immediately after.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _bridge.Start();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bridge.Dispose();
        _transport.Dispose();
        if (_room.IsHost)
        {
            _ = CloseRoomAsync();
        }
    }

    private async Task CloseRoomAsync()
    {
        if (string.IsNullOrWhiteSpace(_room.HostToken))
        {
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new LobbyApiClient(_room.LobbyUri);
        try
        {
            await client
                .CloseRoomAsync(_room.JoinCode, _room.HostToken, cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is LobbyApiException
                                              or HttpRequestException
                                              or TaskCanceledException
                                              or OperationCanceledException)
        {
            // Closing the room is best-effort; the lobby expires it on its own.
        }
    }
}
