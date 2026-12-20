using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// One side of a lobby room, reduced to the values the Ethernet bridge needs.
/// The host token is kept only by the host so it can close the room.
/// </summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed record NetplayRoom
{
    /// <summary>Gets the lobby base URI.</summary>
    public required Uri LobbyUri { get; init; }

    /// <summary>Gets the human join code.</summary>
    public required string JoinCode { get; init; }

    /// <summary>Gets the opaque UDP room id.</summary>
    public required ulong RoomId { get; init; }

    /// <summary>Gets the room's console capacity, two through four.</summary>
    public int MaxPlayers { get; init; } = LobbyProtocol.MaximumPlayerSlots;

    /// <summary>Gets the local slot token.</summary>
    public required Guid Token { get; init; }

    /// <summary>Gets the local player slot (host is zero).</summary>
    public required byte Slot { get; init; }

    /// <summary>Gets a value indicating whether this peer hosts the room.</summary>
    public required bool IsHost { get; init; }

    /// <summary>Gets the host bearer token, or null for the joining peer.</summary>
    public string? HostToken { get; init; }

    /// <summary>Gets the content id the host registered.</summary>
    public required string ContentId { get; init; }

    /// <summary>Gets the optional content fingerprint.</summary>
    public string? ContentHash { get; init; }

    /// <summary>Gets the lobby TCP control-relay host.</summary>
    public required string ControlRelayHost { get; init; }

    /// <summary>Gets the lobby TCP control-relay port.</summary>
    public required int ControlRelayPort { get; init; }

    /// <summary>Gets the lobby UDP rendezvous host.</summary>
    public required string RendezvousHost { get; init; }

    /// <summary>Gets the lobby UDP rendezvous port.</summary>
    public required int RendezvousPort { get; init; }

    /// <summary>Gets the lobby UDP relay host.</summary>
    public required string RelayHost { get; init; }

    /// <summary>Gets the lobby UDP relay port.</summary>
    public required int RelayPort { get; init; }

    /// <summary>Gets the lobby WebSocket signaling host.</summary>
    public string SignalHost { get; init; } = string.Empty;

    /// <summary>Gets the lobby WebSocket signaling port.</summary>
    public int SignalPort { get; init; }

    /// <summary>Gets the lobby WebSocket signaling path.</summary>
    public string SignalPath { get; init; } = "/v1/signal";

    /// <summary>Creates the room descriptor for a room created by this peer.</summary>
    /// <param name="lobbyUri">Lobby base URI.</param>
    /// <param name="response">Room creation response.</param>
    /// <returns>The room descriptor.</returns>
    internal static NetplayRoom FromHost(Uri lobbyUri, CreateRoomResponse response)
    {
        ArgumentNullException.ThrowIfNull(lobbyUri);
        ArgumentNullException.ThrowIfNull(response);
        RoomConnectionInfo room = response.Room
                                  ?? throw new ArgumentException("The lobby response has no room.", nameof(response));
        LobbyProtocol.EnsureCompatible(room);
        return new NetplayRoom
        {
            LobbyUri = lobbyUri,
            JoinCode = room.JoinCode,
            RoomId = ParseRoomId(room.UdpRoomId),
            MaxPlayers = LobbyProtocol.NormalizePlayerSlots(room.MaxPlayers),
            Token = ParseToken(response.HostToken),
            Slot = 0,
            IsHost = true,
            HostToken = response.HostToken,
            ContentId = room.ContentId,
            ContentHash = room.ContentHash,
            ControlRelayHost = room.ControlRelay.Host,
            ControlRelayPort = room.ControlRelay.Port,
            RendezvousHost = room.UdpRendezvous.Host,
            RendezvousPort = room.UdpRendezvous.Port,
            RelayHost = room.UdpRelay.Host,
            RelayPort = room.UdpRelay.Port,
            SignalHost = room.Signal.Host,
            SignalPort = room.Signal.Port,
            SignalPath = room.SignalPath,
        };
    }

    /// <summary>Creates the room descriptor for a room joined by this peer.</summary>
    /// <param name="lobbyUri">Lobby base URI.</param>
    /// <param name="response">Room join response.</param>
    /// <returns>The room descriptor.</returns>
    internal static NetplayRoom FromJoin(Uri lobbyUri, JoinRoomResponse response)
    {
        ArgumentNullException.ThrowIfNull(lobbyUri);
        ArgumentNullException.ThrowIfNull(response);
        RoomConnectionInfo room = response.Room
                                  ?? throw new ArgumentException("The lobby response has no room.", nameof(response));
        LobbyProtocol.EnsureCompatible(room);
        int maxPlayers = LobbyProtocol.NormalizePlayerSlots(room.MaxPlayers);
        if (response.Slot is < 1 || response.Slot >= maxPlayers)
        {
            throw new FormatException("The lobby returned an unsupported player slot.");
        }

        return new NetplayRoom
        {
            LobbyUri = lobbyUri,
            JoinCode = room.JoinCode,
            RoomId = ParseRoomId(room.UdpRoomId),
            MaxPlayers = maxPlayers,
            Token = ParseToken(response.SlotToken),
            Slot = (byte)response.Slot,
            IsHost = false,
            ContentId = room.ContentId,
            ContentHash = room.ContentHash,
            ControlRelayHost = room.ControlRelay.Host,
            ControlRelayPort = room.ControlRelay.Port,
            RendezvousHost = room.UdpRendezvous.Host,
            RendezvousPort = room.UdpRendezvous.Port,
            RelayHost = room.UdpRelay.Host,
            RelayPort = room.UdpRelay.Port,
            SignalHost = room.Signal.Host,
            SignalPort = room.Signal.Port,
            SignalPath = room.SignalPath,
        };
    }

    /// <summary>Parses the 16-digit hexadecimal room id.</summary>
    /// <param name="value">Room id text.</param>
    /// <returns>The opaque room id.</returns>
    internal static ulong ParseRoomId(string value)
    {
        if (!ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong roomId)
            || roomId == 0)
        {
            throw new FormatException("The lobby room id is not a valid hexadecimal value.");
        }

        return roomId;
    }

    /// <summary>Parses the 32-character slot token.</summary>
    /// <param name="value">Token text.</param>
    /// <returns>The token.</returns>
    internal static Guid ParseToken(string value)
    {
        if (Guid.TryParseExact(value, "N", out Guid token) || Guid.TryParse(value, out token))
        {
            if (token != Guid.Empty)
            {
                return token;
            }
        }

        throw new FormatException("The lobby slot token is not a valid GUID.");
    }
}
