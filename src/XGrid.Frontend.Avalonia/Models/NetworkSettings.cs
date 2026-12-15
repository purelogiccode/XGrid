using System;
using System.Net;
using System.Net.Sockets;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Persisted network profile and Insignia resolver options. Standard launches
/// leave the core's default NAT; the Insignia profile enables the core NAT
/// with an explicit DNS resolver. System Link rooms stay a separate launch-time
/// bridge and override the profile for their session.
/// </summary>
public sealed class NetworkSettings
{
    /// <summary>The ordinary launch profile: core NAT without a DNS override.</summary>
    public const string ProfileDefault = "default";

    /// <summary>The Xbox Live through Insignia profile.</summary>
    public const string ProfileInsignia = "insignia";

    /// <summary>The Insignia discovery resolver address.</summary>
    public const string DefaultInsigniaPrimaryDns = "46.101.64.175";

    /// <summary>The recommended public fallback resolver for manual setup.</summary>
    public const string DefaultInsigniaSecondaryDns = "8.8.8.8";

    /// <summary>Gets or sets the network profile (<c>default</c> or <c>insignia</c>).</summary>
    public string Profile { get; set; } = ProfileDefault;

    /// <summary>Gets or sets the Insignia primary DNS resolver.</summary>
    public string InsigniaPrimaryDns { get; set; } = DefaultInsigniaPrimaryDns;

    /// <summary>Gets or sets the public secondary DNS fallback.</summary>
    public string InsigniaSecondaryDns { get; set; } = DefaultInsigniaSecondaryDns;

    /// <summary>Creates an independent copy.</summary>
    /// <returns>The copy.</returns>
    public NetworkSettings Clone()
    {
        return new NetworkSettings
        {
            Profile = Profile,
            InsigniaPrimaryDns = InsigniaPrimaryDns,
            InsigniaSecondaryDns = InsigniaSecondaryDns,
        };
    }

    /// <summary>Repairs unknown profile keys and invalid resolver addresses.</summary>
    public void Normalize()
    {
        Profile = string.Equals(NullSafe.Text(Profile).Trim(), ProfileInsignia, StringComparison.OrdinalIgnoreCase)
            ? ProfileInsignia
            : ProfileDefault;
        InsigniaPrimaryDns = NormalizeIpv4(InsigniaPrimaryDns, DefaultInsigniaPrimaryDns);
        InsigniaSecondaryDns = NormalizeIpv4(InsigniaSecondaryDns, DefaultInsigniaSecondaryDns);
    }

    /// <summary>Returns true when a value is a valid IPv4 address.</summary>
    /// <param name="value">Candidate resolver address.</param>
    /// <returns>True for an IPv4 literal.</returns>
    public static bool IsValidIpv4(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
               && IPAddress.TryParse(value.Trim(), out IPAddress? address)
               && address.AddressFamily == AddressFamily.InterNetwork;
    }

    private static string NormalizeIpv4(string? value, string fallback)
    {
        return IsValidIpv4(value) ? value!.Trim() : fallback;
    }
}
