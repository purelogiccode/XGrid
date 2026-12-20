using System;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>Persisted options for Xbox System Link over the lobby.</summary>
public sealed class NetplaySettings
{
    /// <summary>The default public lobby.</summary>
    public const string DefaultLobbyUrl = "https://lobby.purelogiccode.com";

    /// <summary>Try a direct path first and fall back to the lobby relay.</summary>
    public const string TransportAuto = "auto";

    /// <summary>Require a direct punched path.</summary>
    public const string TransportDirect = "direct";

    /// <summary>Use the lobby UDP relay immediately.</summary>
    public const string TransportRelay = "relay";

    /// <summary>Gets or sets the lobby base URI.</summary>
    public string LobbyUrl { get; set; } = DefaultLobbyUrl;

    /// <summary>Gets or sets the display name other players see in the room.</summary>
    public string DisplayName { get; set; } = DefaultName();

    /// <summary>Gets or sets the transport mode: <c>auto</c>, <c>direct</c> or <c>relay</c>.</summary>
    public string Transport { get; set; } = TransportAuto;

    /// <summary>Gets or sets the number of consoles in a System Link room, two through four.</summary>
    public int RoomSize { get; set; } = 2;

    /// <summary>Gets or sets the number of local players on this console, one through four.</summary>
    public int LocalPlayers { get; set; } = 1;

    /// <summary>Creates an independent copy.</summary>
    /// <returns>The copy.</returns>
    public NetplaySettings Clone()
    {
        return new NetplaySettings
        {
            LobbyUrl = LobbyUrl,
            DisplayName = DisplayName,
            Transport = Transport,
            RoomSize = RoomSize,
            LocalPlayers = LocalPlayers,
        };
    }

    /// <summary>Clamps invalid or missing values to usable defaults.</summary>
    public void Normalize()
    {
        LobbyUrl = string.IsNullOrWhiteSpace(LobbyUrl)
            ? DefaultLobbyUrl
            : LobbyUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(LobbyUrl, UriKind.Absolute, out Uri? uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)))
        {
            LobbyUrl = DefaultLobbyUrl;
        }

        DisplayName = string.IsNullOrWhiteSpace(DisplayName)
            ? DefaultName()
            : DisplayName.Trim();
        Transport = NullSafe.Text(Transport).ToLowerInvariant() switch
        {
            TransportDirect => TransportDirect,
            TransportRelay => TransportRelay,
            _ => TransportAuto,
        };
        RoomSize = Math.Clamp(RoomSize, 2, LobbyProtocol.MaximumPlayerSlots);
        LocalPlayers = Math.Clamp(
            LocalPlayers,
            LobbyProtocol.MinimumLocalPlayers,
            LobbyProtocol.MaximumLocalPlayers);
    }

    private static string DefaultName()
    {
        return string.IsNullOrWhiteSpace(Environment.UserName) ? "Player" : Environment.UserName;
    }
}
