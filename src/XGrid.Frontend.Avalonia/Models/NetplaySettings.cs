using System;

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

    /// <summary>Creates an independent copy.</summary>
    /// <returns>The copy.</returns>
    public NetplaySettings Clone()
    {
        return new NetplaySettings
        {
            LobbyUrl = LobbyUrl,
            DisplayName = DisplayName,
            Transport = Transport,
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
        Transport = (Transport ?? string.Empty).ToLowerInvariant() switch
        {
            TransportDirect => TransportDirect,
            TransportRelay => TransportRelay,
            _ => TransportAuto,
        };
    }

    private static string DefaultName()
    {
        return string.IsNullOrWhiteSpace(Environment.UserName) ? "Player" : Environment.UserName;
    }
}
