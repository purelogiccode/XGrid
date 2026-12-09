using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>Options for one side of a lobby-assisted UDP transport.</summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
internal sealed record LobbyTransportOptions
{
    /// <summary>Gets the lobby rendezvous host.</summary>
    public required string Host { get; init; }

    /// <summary>Gets the lobby relay host, or empty to reuse <see cref="Host"/>.</summary>
    public string RelayHost { get; init; } = string.Empty;

    /// <summary>Gets the lobby rendezvous port.</summary>
    public required int RendezvousPort { get; init; }

    /// <summary>Gets the lobby UDP relay port, or zero when relaying is disabled.</summary>
    public int RelayPort { get; init; }

    /// <summary>Gets the opaque room identifier.</summary>
    public required ulong RoomId { get; init; }

    /// <summary>Gets the slot token.</summary>
    public required Guid Token { get; init; }

    /// <summary>Gets the local player slot (host is zero).</summary>
    public required byte Slot { get; init; }

    /// <summary>Gets the requested transport mode.</summary>
    public LobbyTransportMode Mode { get; init; } = LobbyTransportMode.Auto;

    /// <summary>Gets how long direct punching is attempted before relay fallback.</summary>
    public TimeSpan DirectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Gets the local UDP port, or zero for an ephemeral port.</summary>
    public int LocalPort { get; init; }
}

/// <summary>
/// A UDP transport that registers with the lobby, punches a direct NAT path,
/// and falls back to the lobby's opaque UDP relay when direct traffic does not
/// arrive.
/// </summary>
/// <remarks>
/// The transport owns the same socket used for game datagrams. Lobby
/// registration, peer, punch and relay messages are consumed here; every other
/// datagram is returned to the caller unchanged.
/// </remarks>
internal sealed class LobbyUdpTransport : IDisposable
{
    private static readonly TimeSpan RegisterInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PunchInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RelayHelloInterval = TimeSpan.FromSeconds(5);

    private readonly Socket _socket;
    private readonly IPEndPoint _rendezvous;
    private readonly IPEndPoint? _relay;
    private readonly ulong _roomId;
    private readonly Guid _token;
    private readonly byte _slot;
    private readonly LobbyTransportMode _configuredMode;
    private readonly TimeSpan _directTimeout;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _receiveBuffer = new byte[LobbyProtocol.MaxDatagramSize];
    private TimeSpan _lastRegister;
    private TimeSpan _lastPunch = TimeSpan.MinValue;
    private TimeSpan _lastRelayHello = TimeSpan.MinValue;
    private TimeSpan _peerKnownAt = TimeSpan.MinValue;
    private IPEndPoint? _remote;
    private IPEndPoint? _peer;
    private ulong _punchNonce;
    private bool _registered;
    private bool _directEstablished;
    private bool _relayActive;
    private bool _disposed;
    private long _framesSent;
    private long _framesReceived;
    private long _bytesSent;
    private long _bytesReceived;
    private long _lastPeerFrameTicks;
    private int _peerUpdates;
    private int _registerAcks;
    private int _relayAcks;
    private string? _lastRegisterHex;
    private string? _lastSendError;

    /// <summary>Initializes a lobby-assisted transport.</summary>
    /// <param name="options">Lobby and transport options.</param>
    /// <exception cref="ArgumentException">Thrown when options are invalid or IPv4 is unavailable.</exception>
    public LobbyUdpTransport(LobbyTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            throw new ArgumentException("A lobby host is required.", nameof(options));
        }

        if (options.RendezvousPort is < 1 or > ushort.MaxValue
            || options.RelayPort is < 0 or > ushort.MaxValue
            || options.LocalPort is < 0 or > ushort.MaxValue
            || options.Slot >= LobbyProtocol.PlayerSlots)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "The lobby ports or player slot are out of range.");
        }

        if (options.RoomId == 0 || options.Token == Guid.Empty)
        {
            throw new ArgumentException("A room id and slot token are required.", nameof(options));
        }

        if (options.Mode == LobbyTransportMode.Relay && options.RelayPort == 0)
        {
            throw new ArgumentException("Relay mode requires a relay port.", nameof(options));
        }

        _roomId = options.RoomId;
        _token = options.Token;
        _slot = options.Slot;
        _configuredMode = options.Mode;
        _directTimeout = options.DirectTimeout;
        IPAddress address = ResolveIPv4(options.Host);
        _rendezvous = new IPEndPoint(address, options.RendezvousPort);
        string relayHost = string.IsNullOrWhiteSpace(options.RelayHost) ? options.Host : options.RelayHost;
        _relay = options.RelayPort > 0
            ? new IPEndPoint(ResolveIPv4(relayHost), options.RelayPort)
            : null;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.Bind(new IPEndPoint(IPAddress.Any, options.LocalPort));
            _socket.ReceiveBufferSize = 256 * 1024;
            _socket.SendBufferSize = 256 * 1024;
            if (_configuredMode == LobbyTransportMode.Relay)
            {
                _relayActive = true;
                _remote = _relay;
                SendRelayHello();
            }

            SendRegister();
            _lastRegister = _clock.Elapsed;
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "The lobby UDP transport could not bind its local socket");
            _socket.Dispose();
            throw;
        }
    }

    /// <summary>Gets the UDP socket, for a caller that waits on several sockets.</summary>
    public Socket Socket => _socket;

    /// <summary>Gets the local player slot (host is zero).</summary>
    public byte Slot => _slot;

    /// <summary>Gets the local UDP endpoint.</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_socket.LocalEndPoint!;

    /// <summary>Gets a value indicating whether a peer endpoint is known.</summary>
    public bool HasPeer => _peer is not null;

    /// <summary>Gets the peer endpoint reported by the lobby, when known.</summary>
    public IPEndPoint? PeerEndPoint => _peer;

    /// <summary>Gets a value indicating whether the relay path is active.</summary>
    public bool RelayActive => _relayActive;

    /// <summary>Gets a value indicating whether a direct peer packet arrived.</summary>
    public bool DirectEstablished => _directEstablished;

    /// <summary>Gets the current game-data path.</summary>
    public LobbyTransportMode Path => _relayActive
        ? LobbyTransportMode.Relay
        : _directEstablished ? LobbyTransportMode.Direct : LobbyTransportMode.Auto;

    /// <summary>Gets the number of registration acknowledgements received.</summary>
    public int RegisterAcks => Volatile.Read(ref _registerAcks);

    /// <summary>Gets the number of peer updates received.</summary>
    public int PeerUpdates => Volatile.Read(ref _peerUpdates);

    /// <summary>Gets the number of relay acknowledgements received.</summary>
    public int RelayAcks => Volatile.Read(ref _relayAcks);

    /// <summary>Gets the last registration datagram as hexadecimal, for diagnostics.</summary>
    public string? LastRegisterHex => Volatile.Read(ref _lastRegisterHex);

    /// <summary>Gets the last socket send error, for diagnostics.</summary>
    public string? LastSendError => Volatile.Read(ref _lastSendError);

    /// <summary>Gets the number of game datagrams sent to the peer or relay.</summary>
    public long FramesSent => Interlocked.Read(ref _framesSent);

    /// <summary>Gets the number of game datagrams received from the peer or relay.</summary>
    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    /// <summary>Gets the number of game payload bytes sent.</summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>Gets the number of game payload bytes received.</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Gets the time of the last game datagram from the peer, or null.</summary>
    public DateTimeOffset? LastPeerFrameUtc
    {
        get
        {
            long ticks = Interlocked.Read(ref _lastPeerFrameTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>Sends one game datagram to the current peer or relay endpoint.</summary>
    /// <param name="packet">Opaque game payload.</param>
    /// <returns><see langword="true"/> when the datagram was sent.</returns>
    public bool TrySend(ReadOnlySpan<byte> packet)
    {
        if (_disposed)
        {
            return false;
        }

        IPEndPoint? remote = _remote;
        if (remote is null)
        {
            return false;
        }

        try
        {
            int sent = _socket.SendTo(packet, remote);
            if (sent > 0)
            {
                Interlocked.Increment(ref _framesSent);
                Interlocked.Add(ref _bytesSent, sent);
                return true;
            }
        }
        catch (SocketException exception)
        {
            // Game traffic is best-effort; the game's own transport retries.
            Log.Verbose(exception, "A lobby UDP game datagram could not be sent");
        }
        catch (ObjectDisposedException exception)
        {
            // Shutdown race.
            Log.Verbose(exception, "The lobby UDP socket was closed while sending");
        }

        return false;
    }

    /// <summary>
    /// Consumes one readable datagram. Lobby control messages are handled and
    /// skipped; the first game datagram is copied to <paramref name="destination"/>.
    /// </summary>
    /// <param name="destination">Destination buffer for a game payload.</param>
    /// <param name="length">Game payload length, or zero.</param>
    /// <returns><see langword="true"/> when a game datagram was returned.</returns>
    public bool TryReceive(Span<byte> destination, out int length)
    {
        length = 0;
        if (_disposed)
        {
            return false;
        }

        Maintain();
        while (!_disposed && _socket.Poll(0, SelectMode.SelectRead))
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int received;
            try
            {
                received = _socket.ReceiveFrom(_receiveBuffer, ref from);
            }
            catch (SocketException exception)
            {
                Log.Verbose(exception, "A lobby UDP datagram could not be received");
                return false;
            }
            catch (ObjectDisposedException exception)
            {
                Log.Verbose(exception, "The lobby UDP socket was closed while receiving");
                return false;
            }

            if (received <= 0 || from is not IPEndPoint source)
            {
                continue;
            }

            ReadOnlySpan<byte> packet = _receiveBuffer.AsSpan(0, received);
            if (LobbyDatagramCodec.IsLobbyDatagram(packet))
            {
                if (LobbyDatagramCodec.TryDecode(packet, out LobbyDatagram datagram))
                {
                    Handle(datagram, source);
                }

                continue;
            }

            if (!IsGamePacketFromAllowedSource(source) || packet.Length > destination.Length)
            {
                continue;
            }

            packet.CopyTo(destination);
            length = packet.Length;
            Interlocked.Increment(ref _framesReceived);
            Interlocked.Add(ref _bytesReceived, packet.Length);
            Interlocked.Exchange(ref _lastPeerFrameTicks, DateTimeOffset.UtcNow.UtcTicks);
            return true;
        }

        return false;
    }

    /// <summary>Refreshes registration, punching and relay fallback timers.</summary>
    public void Maintain()
    {
        if (_disposed)
        {
            return;
        }

        TimeSpan now = _clock.Elapsed;
        if (!_registered || now - _lastRegister >= RegisterInterval)
        {
            SendRegister();
            _lastRegister = now;
        }

        if (_configuredMode == LobbyTransportMode.Relay)
        {
            ActivateRelay();
        }
        else if (_peer is not null)
        {
            bool timeoutElapsed = _peerKnownAt != TimeSpan.MinValue
                                  && now - _peerKnownAt >= _directTimeout;
            if (_configuredMode == LobbyTransportMode.Auto
                && !_directEstablished
                && !_relayActive
                && _relay is not null
                && timeoutElapsed)
            {
                ActivateRelay();
            }

            if (!_relayActive
                && !_directEstablished
                && (_lastPunch == TimeSpan.MinValue || now - _lastPunch >= PunchInterval))
            {
                SendPunch();
                _lastPunch = now;
            }
        }

        if (_relayActive)
        {
            if (!ReferenceEquals(_remote, _relay))
            {
                _remote = _relay;
            }

            if (_lastRelayHello == TimeSpan.MinValue || now - _lastRelayHello >= RelayHelloInterval)
            {
                SendRelayHello();
                _lastRelayHello = now;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SendBye();
        _socket.Dispose();
    }

    private static IPAddress ResolveIPv4(string host)
    {
        if (IPAddress.TryParse(host, out IPAddress? address)
            && address.AddressFamily == AddressFamily.InterNetwork)
        {
            return address;
        }

        IPAddress[] addresses = Dns.GetHostAddresses(host);
        IPAddress? match = addresses.FirstOrDefault(
            static candidate => candidate.AddressFamily == AddressFamily.InterNetwork);
        return match ?? throw new ArgumentException("The lobby host has no IPv4 address.", nameof(host));
    }

    private void Handle(LobbyDatagram datagram, IPEndPoint source)
    {
        if (datagram.RoomId != _roomId)
        {
            return;
        }

        switch (datagram.Type)
        {
            case LobbyDatagramType.RegisterAck:
                if (!EndpointsEqual(source, _rendezvous))
                {
                    return;
                }

                _registered = true;
                _ = Interlocked.Increment(ref _registerAcks);
                if (datagram.Nonce != 0)
                {
                    _punchNonce = datagram.Nonce;
                }

                if (datagram.PeerEndPoint is not null)
                {
                    _ = Interlocked.Increment(ref _peerUpdates);
                    SetPeer(datagram.PeerEndPoint);
                }

                break;
            case LobbyDatagramType.Peer:
                if (!EndpointsEqual(source, _rendezvous))
                {
                    return;
                }

                if (datagram.PeerEndPoint is not null)
                {
                    _ = Interlocked.Increment(ref _peerUpdates);
                    SetPeer(datagram.PeerEndPoint);
                }

                break;
            case LobbyDatagramType.Punch:
                if (_peer is null && source.Port != 0)
                {
                    SetPeer(source);
                }

                break;
            case LobbyDatagramType.RelayAck:
                if (_relay is not null && EndpointsEqual(source, _relay))
                {
                    _relayActive = true;
                    _remote = _relay;
                    _ = Interlocked.Increment(ref _relayAcks);
                }

                break;
            case LobbyDatagramType.Bye:
                if (EndpointsEqual(source, _rendezvous) || (_relay is not null && EndpointsEqual(source, _relay)))
                {
                    _peer = null;
                    _directEstablished = false;
                    if (!_relayActive)
                    {
                        _remote = null;
                    }
                }

                break;
        }
    }

    private void SetPeer(IPEndPoint peer)
    {
        if (peer.Port == 0)
        {
            return;
        }

        bool changed = _peer is null || !EndpointsEqual(_peer, peer);
        _peer = peer;
        if (changed)
        {
            _peerKnownAt = _clock.Elapsed;
            _directEstablished = false;
        }

        if (_configuredMode == LobbyTransportMode.Relay)
        {
            ActivateRelay();
            return;
        }

        if (!_relayActive)
        {
            _remote = peer;
        }
    }

    private void ActivateRelay()
    {
        if (_relay is null || _relayActive)
        {
            return;
        }

        _relayActive = true;
        _remote = _relay;
        _directEstablished = false;
        SendRelayHello();
        _lastRelayHello = _clock.Elapsed;
    }

    private bool IsGamePacketFromAllowedSource(IPEndPoint source)
    {
        if (_relayActive)
        {
            return _relay is not null && EndpointsEqual(source, _relay);
        }

        if (_peer is not null && EndpointsEqual(source, _peer))
        {
            _directEstablished = true;
            return true;
        }

        if (_peer is null)
        {
            SetPeer(source);
            _directEstablished = true;
            return true;
        }

        return false;
    }

    private void SendRegister()
    {
        SendDatagram(
            new LobbyDatagram(
                LobbyDatagramType.Register,
                _slot,
                _roomId,
                _token,
                0,
                null,
                _relay?.Port ?? 0,
                _configuredMode),
            _rendezvous);
    }

    private void SendPunch()
    {
        if (_peer is null)
        {
            return;
        }

        SendDatagram(
            new LobbyDatagram(
                LobbyDatagramType.Punch,
                _slot,
                _roomId,
                Guid.Empty,
                _punchNonce,
                null,
                0,
                _configuredMode),
            _peer);
    }

    private void SendRelayHello()
    {
        if (_relay is null)
        {
            return;
        }

        SendDatagram(
            new LobbyDatagram(
                LobbyDatagramType.RelayHello,
                _slot,
                _roomId,
                _token,
                _punchNonce,
                null,
                _relay.Port,
                LobbyTransportMode.Relay),
            _relay);
    }

    private void SendBye()
    {
        var bye = new LobbyDatagram(
            LobbyDatagramType.Bye,
            _slot,
            _roomId,
            _token,
            _punchNonce,
            null,
            _relay?.Port ?? 0,
            _configuredMode);
        SendDatagram(bye, _rendezvous);
        if (_relayActive && _relay is not null)
        {
            SendDatagram(bye, _relay);
        }
    }

    private void SendDatagram(LobbyDatagram datagram, IPEndPoint endpoint)
    {
        Span<byte> buffer = stackalloc byte[LobbyDatagramCodec.Size];
        int length = LobbyDatagramCodec.Encode(buffer, datagram);
        if (datagram.Type == LobbyDatagramType.Register)
        {
            Volatile.Write(ref _lastRegisterHex, Convert.ToHexString(buffer[..length]));
        }

        try
        {
            _ = _socket.SendTo(buffer[..length], endpoint);
        }
        catch (SocketException exception)
        {
            Volatile.Write(ref _lastSendError, exception.Message);
            // Registration and punching are best-effort; the next interval retries.
            Log.Verbose(exception, "A lobby control datagram could not be sent");
        }
        catch (ObjectDisposedException exception)
        {
            // Shutdown race.
            Log.Verbose(exception, "The lobby UDP socket was closed while sending control data");
        }
    }

    private static bool EndpointsEqual(IPEndPoint left, IPEndPoint right)
    {
        return left.Port == right.Port && left.Address.Equals(right.Address);
    }
}
