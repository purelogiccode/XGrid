using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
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

    /// <summary>Gets the room player capacity, two through four.</summary>
    public int MaxPlayers { get; init; } = LobbyProtocol.MaximumPlayerSlots;

    /// <summary>Gets the requested transport mode.</summary>
    public LobbyTransportMode Mode { get; init; } = LobbyTransportMode.Auto;

    /// <summary>Gets how long direct punching is attempted before relay fallback.</summary>
    public TimeSpan DirectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Gets the local UDP port, or zero for an ephemeral port.</summary>
    public int LocalPort { get; init; }
}

/// <summary>
/// A host-star UDP transport that registers with the authenticated lobby,
/// punches direct NAT paths per pair, and falls back to the lobby's opaque
/// host-star UDP relay when a pair cannot connect directly.
/// </summary>
/// <remarks>
/// The transport owns the same socket used for game datagrams. Lobby
/// registration, peer, punch and relay messages are consumed here; every other
/// datagram is returned to the caller unchanged. The host (slot zero) sends
/// local traffic to every leaf and leaves send only to the host. Relayed
/// datagrams carry the relay's eight-byte sender envelope, which is stripped
/// before the opaque XGrid payload is returned.
/// </remarks>
internal sealed class LobbyUdpTransport : IDisposable
{
    private static readonly TimeSpan RegisterInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PunchInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RelayHelloInterval = TimeSpan.FromSeconds(2);

    private readonly Socket _socket;
    private readonly IPEndPoint _rendezvous;
    private readonly IPEndPoint? _relay;
    private readonly ulong _roomId;
    private readonly Guid _token;
    private readonly byte _slot;
    private readonly int _maxPlayers;
    private readonly LobbyTransportMode _configuredMode;
    private readonly TimeSpan _directTimeout;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _receiveBuffer = new byte[LobbyProtocol.MaxDatagramSize];
    private readonly Dictionary<byte, PeerState> _peers = [];
    private readonly Lock _gate = new();
    private readonly Lock _nonceGate = new();
    private ulong _clientNonce;
    private TimeSpan _lastRegister;
    private TimeSpan _lastPunch = TimeSpan.MinValue;
    private TimeSpan _lastRelayHello = TimeSpan.MinValue;
    private bool _relayRegistered;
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
            || options.MaxPlayers is < LobbyProtocol.MinimumPlayerSlots or > LobbyProtocol.MaximumPlayerSlots
            || !LobbyProtocol.IsValidPlayerSlot(options.Slot, options.MaxPlayers))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "The lobby ports, room capacity or player slot are out of range.");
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
        _maxPlayers = options.MaxPlayers;
        _configuredMode = options.Mode;
        _directTimeout = options.DirectTimeout;
        Span<byte> seed = stackalloc byte[8];
        RandomNumberGenerator.Fill(seed);
        _clientNonce = BinaryPrimitives.ReadUInt64LittleEndian(seed);
        if (_clientNonce == 0)
        {
            _clientNonce = 1;
        }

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
                SendRelayHello();
                _lastRelayHello = _clock.Elapsed;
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

    /// <summary>Gets the room player capacity.</summary>
    public int MaxPlayers => _maxPlayers;

    /// <summary>Gets the local UDP endpoint.</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_socket.LocalEndPoint!;

    /// <summary>Gets a value indicating whether at least one peer endpoint is known.</summary>
    public bool HasPeer
    {
        get
        {
            lock (_gate)
            {
                return _slot == 0 ? _peers.Count > 0 : _peers.ContainsKey(0);
            }
        }
    }

    /// <summary>Gets the number of peers with a lobby-assigned endpoint.</summary>
    public int PeerCount
    {
        get
        {
            lock (_gate)
            {
                return _peers.Count;
            }
        }
    }

    /// <summary>Gets the peer endpoint reported by the lobby, when known.</summary>
    public IPEndPoint? PeerEndPoint
    {
        get
        {
            lock (_gate)
            {
                if (_slot != 0)
                {
                    return _peers.TryGetValue(0, out PeerState? host) ? host.DirectEndPoint : null;
                }

                foreach (byte slot in _peers.Keys.Order())
                {
                    if (_peers[slot].DirectEndPoint is { } endpoint)
                    {
                        return endpoint;
                    }
                }

                return null;
            }
        }
    }

    /// <summary>Gets a value indicating whether any peer uses the relay path.</summary>
    public bool RelayActive
    {
        get
        {
            lock (_gate)
            {
                return _relayActive;
            }
        }
    }

    /// <summary>Gets a value indicating whether a direct peer packet arrived.</summary>
    public bool DirectEstablished
    {
        get
        {
            lock (_gate)
            {
                foreach (PeerState peer in _peers.Values)
                {
                    if (peer.DirectEstablished && !peer.RelayActive)
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    /// <summary>Gets the current game-data path.</summary>
    public LobbyTransportMode Path
    {
        get
        {
            lock (_gate)
            {
                return _relayActive
                    ? LobbyTransportMode.Relay
                    : DirectEstablished ? LobbyTransportMode.Direct : LobbyTransportMode.Auto;
            }
        }
    }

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

    /// <summary>Gets the number of game datagrams sent to peers or the relay.</summary>
    public long FramesSent => Interlocked.Read(ref _framesSent);

    /// <summary>Gets the number of game datagrams received from peers or the relay.</summary>
    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    /// <summary>Gets the number of game payload bytes sent.</summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>Gets the number of game payload bytes received.</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Gets the time of the last game datagram from a peer, or null.</summary>
    public DateTimeOffset? LastPeerFrameUtc
    {
        get
        {
            long ticks = Interlocked.Read(ref _lastPeerFrameTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>Sends one game datagram to the current peers or relay endpoint.</summary>
    /// <param name="packet">Opaque game payload.</param>
    /// <returns><see langword="true"/> when the datagram was sent.</returns>
    public bool TrySend(ReadOnlySpan<byte> packet)
    {
        return TrySend(packet, excludeSlot: -1);
    }

    /// <summary>Sends one game datagram to every peer except an optional origin.</summary>
    /// <param name="packet">Opaque game payload.</param>
    /// <param name="excludeSlot">Peer slot to skip, or a negative value to send to all peers.</param>
    /// <returns><see langword="true"/> when at least one datagram was sent.</returns>
    public bool TrySend(ReadOnlySpan<byte> packet, int excludeSlot)
    {
        if (_disposed)
        {
            return false;
        }

        lock (_gate)
        {
            if (_slot != 0)
            {
                if (excludeSlot == 0 || !_peers.TryGetValue(0, out PeerState? host))
                {
                    return false;
                }

                if (host.RelayActive)
                {
                    return _relay is not null && SendGameTo(_relay, packet);
                }

                return host.DirectEndPoint is not null && SendGameTo(host.DirectEndPoint, packet);
            }

            bool sent = false;
            bool sendRelay = false;
            foreach (PeerState peer in _peers.Values)
            {
                if (peer.Slot == excludeSlot)
                {
                    continue;
                }

                if (peer.RelayActive)
                {
                    sendRelay = true;
                    if (_configuredMode == LobbyTransportMode.Auto
                        && !peer.DirectEstablished
                        && peer.DirectEndPoint is not null)
                    {
                        sent |= SendGameTo(peer.DirectEndPoint, packet);
                    }

                    continue;
                }

                if (peer.DirectEndPoint is not null)
                {
                    sent |= SendGameTo(peer.DirectEndPoint, packet);
                }
            }

            if (sendRelay && _relay is not null)
            {
                sent |= SendGameTo(_relay, packet);
            }

            return sent;
        }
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
        while (!_disposed)
        {
            bool readable;
            try
            {
                readable = _socket.Poll(0, SelectMode.SelectRead);
            }
            catch (SocketException exception)
            {
                Log.Verbose(exception, "The lobby UDP socket poll failed");
                return false;
            }
            catch (ObjectDisposedException exception)
            {
                Log.Verbose(exception, "The lobby UDP socket was closed while polling");
                return false;
            }

            if (!readable)
            {
                return false;
            }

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
                    Handle(packet, datagram, source);
                }

                continue;
            }

            if (!TryResolveGamePacket(packet, source, out ReadOnlySpan<byte> payload)
                || payload.Length == 0
                || payload.Length > destination.Length)
            {
                continue;
            }

            payload.CopyTo(destination);
            length = payload.Length;
            Interlocked.Increment(ref _framesReceived);
            Interlocked.Add(ref _bytesReceived, payload.Length);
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

        lock (_gate)
        {
            TimeSpan now = _clock.Elapsed;
            if (_lastRegister == TimeSpan.MinValue || now - _lastRegister >= RegisterInterval)
            {
                SendRegister();
                _lastRegister = now;
            }

            if (_configuredMode == LobbyTransportMode.Relay)
            {
                EnsureRelayActive(now);
            }
            else
            {
                bool needsPunch = false;
                foreach (PeerState peer in _peers.Values)
                {
                    if (_configuredMode == LobbyTransportMode.Auto
                        && !peer.RelayActive
                        && !peer.DirectEstablished
                        && peer.DirectEndPoint is not null
                        && _relay is not null
                        && peer.KnownAt != TimeSpan.MinValue
                        && now - peer.KnownAt >= _directTimeout)
                    {
                        peer.RelayActive = true;
                        _relayActive = true;
                        SendRelayHello();
                        _lastRelayHello = now;
                    }

                    if (!peer.RelayActive && !peer.DirectEstablished && peer.DirectEndPoint is not null)
                    {
                        needsPunch = true;
                    }
                }

                if (needsPunch && (_lastPunch == TimeSpan.MinValue || now - _lastPunch >= PunchInterval))
                {
                    SendPunch();
                    _lastPunch = now;
                }
            }

            if (_relayActive && (_lastRelayHello == TimeSpan.MinValue || now - _lastRelayHello >= RelayHelloInterval))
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

    private void EnsureRelayActive(TimeSpan now)
    {
        lock (_gate)
        {
            ApplyRelayActive(now);
        }
    }

    private void ApplyRelayActive(TimeSpan now)
    {
        if (!_relayActive)
        {
            _relayActive = true;
        }

        foreach (PeerState peer in _peers.Values)
        {
            peer.RelayActive = true;
        }

        if (_lastRelayHello == TimeSpan.MinValue || now - _lastRelayHello >= RelayHelloInterval)
        {
            SendRelayHello();
            _lastRelayHello = now;
        }
    }

    private void Handle(ReadOnlySpan<byte> packet, in LobbyDatagram datagram, IPEndPoint source)
    {
        if (datagram.RoomId != _roomId)
        {
            return;
        }

        if (datagram.Type == LobbyDatagramType.Punch)
        {
            return;
        }

        if (datagram.Slot != _slot)
        {
            return;
        }

        switch (datagram.Type)
        {
            case LobbyDatagramType.RegisterAck:
                if (!EndpointsEqual(source, _rendezvous)
                    || !LobbyDatagramCodec.VerifyTag(packet, _token))
                {
                    return;
                }

                _ = Interlocked.Increment(ref _registerAcks);
                if (datagram.PeerEndPoint is not null && IsAllowedPeerSlot(datagram.PeerSlot))
                {
                    SetPeer(datagram.PeerSlot, datagram.PeerEndPoint);
                }

                break;
            case LobbyDatagramType.Peer:
                if (!EndpointsEqual(source, _rendezvous)
                    || !LobbyDatagramCodec.VerifyTag(packet, _token))
                {
                    return;
                }

                _ = Interlocked.Increment(ref _peerUpdates);
                if (datagram.PeerEndPoint is not null && IsAllowedPeerSlot(datagram.PeerSlot))
                {
                    SetPeer(datagram.PeerSlot, datagram.PeerEndPoint);
                }

                break;
            case LobbyDatagramType.RelayAck:
                if (_relay is null
                    || !EndpointsEqual(source, _relay)
                    || !LobbyDatagramCodec.VerifyTag(packet, _token))
                {
                    return;
                }

                lock (_gate)
                {
                    _relayRegistered = true;
                }

                _ = Interlocked.Increment(ref _relayAcks);
                break;
        }
    }

    private bool TryResolveGamePacket(
        ReadOnlySpan<byte> packet,
        IPEndPoint source,
        out ReadOnlySpan<byte> payload)
    {
        lock (_gate)
        {
            return TryResolveGamePacketLocked(packet, source, out payload);
        }
    }

    private bool TryResolveGamePacketLocked(
        ReadOnlySpan<byte> packet,
        IPEndPoint source,
        out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (_relay is not null && EndpointsEqual(source, _relay))
        {
            if (_configuredMode == LobbyTransportMode.Direct
                || !LobbyRelayData.TryUnwrap(packet, out byte senderSlot, out payload))
            {
                return false;
            }

            if (_slot == 0)
            {
                if (senderSlot == 0 || !LobbyProtocol.IsValidPlayerSlot(senderSlot, _maxPlayers))
                {
                    return false;
                }
            }
            else if (senderSlot != 0)
            {
                return false;
            }

            if (!_peers.TryGetValue(senderSlot, out PeerState? peer))
            {
                peer = new PeerState(senderSlot);
                _peers[senderSlot] = peer;
            }

            peer.RelayActive = true;
            if (!_relayActive)
            {
                _relayActive = true;
                if (_lastRelayHello == TimeSpan.MinValue || !_relayRegistered)
                {
                    SendRelayHello();
                    _lastRelayHello = _clock.Elapsed;
                }
            }

            return payload.Length > 0;
        }

        if (_configuredMode == LobbyTransportMode.Relay)
        {
            return false;
        }

        if (_slot == 0)
        {
            foreach (PeerState peer in _peers.Values)
            {
                if (peer.DirectEndPoint is not null
                    && EndpointsEqual(source, peer.DirectEndPoint))
                {
                    peer.DirectEstablished = true;
                    if (_configuredMode == LobbyTransportMode.Auto)
                    {
                        peer.RelayActive = false;
                    }

                    payload = packet;
                    return true;
                }
            }

            return false;
        }

        if (!_peers.TryGetValue(0, out PeerState? host)
            || host.DirectEndPoint is null
            || !EndpointsEqual(source, host.DirectEndPoint))
        {
            return false;
        }

        if (_configuredMode == LobbyTransportMode.Auto && host.RelayActive)
        {
            // The host may still probe the direct endpoint for Direct-only peers;
            // once Auto has fallen back, deliver only the relayed copy.
            return false;
        }

        host.DirectEstablished = true;
        payload = packet;
        return true;
    }

    private bool IsAllowedPeerSlot(byte slot)
    {
        if (slot == _slot || !LobbyProtocol.IsValidPlayerSlot(slot, _maxPlayers))
        {
            return false;
        }

        return _slot == 0 ? slot != 0 : slot == 0;
    }

    private void SetPeer(byte slot, IPEndPoint peer)
    {
        if (peer.Port == 0 || !IsAllowedPeerSlot(slot))
        {
            return;
        }

        lock (_gate)
        {
            if (!_peers.TryGetValue(slot, out PeerState? state))
            {
                state = new PeerState(slot);
                _peers[slot] = state;
            }

            if (state.DirectEndPoint is not null && EndpointsEqual(state.DirectEndPoint, peer))
            {
                return;
            }

            state.DirectEndPoint = peer;
            state.DirectEstablished = false;
            state.RelayActive = _configuredMode == LobbyTransportMode.Relay;
            state.KnownAt = _clock.Elapsed;
        }
    }

    private void SendRegister()
    {
        SendDatagram(
            new LobbyDatagram(
                LobbyDatagramType.Register,
                _slot,
                _roomId,
                Guid.Empty,
                NextNonce(),
                null,
                _relay?.Port ?? 0,
                _configuredMode),
            _rendezvous);
    }

    private void SendPunch()
    {
        lock (_gate)
        {
            if (_slot == 0)
            {
                foreach (PeerState peer in _peers.Values)
                {
                    if (!peer.RelayActive && !peer.DirectEstablished && peer.DirectEndPoint is not null)
                    {
                        SendPunch(peer.DirectEndPoint);
                    }
                }

                return;
            }

            if (_peers.TryGetValue(0, out PeerState? host)
                && !host.RelayActive
                && !host.DirectEstablished
                && host.DirectEndPoint is not null)
            {
                SendPunch(host.DirectEndPoint);
            }
        }
    }

    private void SendPunch(IPEndPoint target)
    {
        SendDatagram(
            new LobbyDatagram(
                LobbyDatagramType.Punch,
                _slot,
                _roomId,
                Guid.Empty,
                NextNonce(),
                null,
                0,
                _configuredMode),
            target);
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
                Guid.Empty,
                NextNonce(),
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
            Guid.Empty,
            NextNonce(),
            null,
            _relay?.Port ?? 0,
            _configuredMode);
        SendDatagram(bye, _rendezvous);
        bool relayActive;
        lock (_gate)
        {
            relayActive = _relayActive;
        }

        if (relayActive && _relay is not null)
        {
            SendDatagram(bye, _relay);
        }
    }

    private ulong NextNonce()
    {
        lock (_nonceGate)
        {
            _clientNonce++;
            if (_clientNonce == 0)
            {
                _clientNonce = 1;
            }

            return _clientNonce;
        }
    }

    private void SendDatagram(LobbyDatagram datagram, IPEndPoint endpoint)
    {
        Span<byte> buffer = stackalloc byte[LobbyDatagramCodec.Size];
        int length = LobbyDatagramCodec.Encode(buffer, datagram);
        if (!LobbyDatagramCodec.TrySign(buffer, _token))
        {
            return;
        }

        if (datagram.Type == LobbyDatagramType.Register)
        {
            Volatile.Write(ref _lastRegisterHex, Convert.ToHexString(buffer[..length]));
        }

        SendRawTo(endpoint, buffer[..length]);
    }

    private bool SendGameTo(IPEndPoint endpoint, ReadOnlySpan<byte> packet)
    {
        try
        {
            int sent = _socket.SendTo(packet, endpoint);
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
            Volatile.Write(ref _lastSendError, exception.Message);
            Log.Verbose(exception, "A lobby UDP game datagram could not be sent");
        }
        catch (ObjectDisposedException exception)
        {
            // Shutdown race.
            Log.Verbose(exception, "The lobby UDP socket was closed while sending");
        }

        return false;
    }

    private void SendRawTo(IPEndPoint endpoint, ReadOnlySpan<byte> packet)
    {
        try
        {
            _ = _socket.SendTo(packet, endpoint);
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

    private sealed class PeerState
    {
        public PeerState(byte slot)
        {
            Slot = slot;
        }

        public byte Slot { get; }

        public IPEndPoint? DirectEndPoint { get; set; }

        public bool DirectEstablished { get; set; }

        public bool RelayActive { get; set; }

        public TimeSpan KnownAt { get; set; }
    }
}
