using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Persisted network profile, adapter and NAT options. Standard launches keep
/// the core's default; the Insignia profile enables the core NAT with an
/// explicit DNS resolver. The LAN adapter profile enables the core pcap
/// backend and the NAT forward rules add host port forwards to the NAT
/// profiles. System Link rooms stay a separate launch-time bridge and override
/// the profile for their session.
/// </summary>
public sealed class NetworkSettings
{
    /// <summary>The ordinary launch profile: core NAT without a DNS override.</summary>
    public const string ProfileDefault = "default";

    /// <summary>The Xbox Live through Insignia profile.</summary>
    public const string ProfileInsignia = "insignia";

    /// <summary>The LAN adapter profile using the core's pcap backend, or xbased's UDP LAN backend on Core2.</summary>
    public const string ProfileLan = "lan";

    /// <summary>The Insignia discovery resolver address.</summary>
    public const string DefaultInsigniaPrimaryDns = "46.101.64.175";

    /// <summary>The recommended public fallback resolver for manual setup.</summary>
    public const string DefaultInsigniaSecondaryDns = "8.8.8.8";

    /// <summary>Gets or sets the network profile (<c>default</c>, <c>insignia</c> or <c>lan</c>).</summary>
    public string Profile { get; set; } = ProfileDefault;

    /// <summary>Gets or sets the Insignia primary DNS resolver.</summary>
    public string InsigniaPrimaryDns { get; set; } = DefaultInsigniaPrimaryDns;

    /// <summary>Gets or sets the public secondary DNS fallback.</summary>
    public string InsigniaSecondaryDns { get; set; } = DefaultInsigniaSecondaryDns;

    /// <summary>
    /// Gets or sets the pcap adapter name used by the LAN adapter profile. The
    /// name is the libpcap/Npcap device name, such as <c>\Device\NPF_{...}</c>.
    /// </summary>
    public string PcapInterface { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the semicolon-separated NAT port-forward rules in
    /// <c>host:guest:protocol</c> form, for example
    /// <c>3074:3074:udp; 80:80:tcp</c>.
    /// </summary>
    public string NatForwardPorts { get; set; } = string.Empty;

    /// <summary>Creates an independent copy.</summary>
    /// <returns>The copy.</returns>
    public NetworkSettings Clone()
    {
        return new NetworkSettings
        {
            Profile = Profile,
            InsigniaPrimaryDns = InsigniaPrimaryDns,
            InsigniaSecondaryDns = InsigniaSecondaryDns,
            PcapInterface = PcapInterface,
            NatForwardPorts = NatForwardPorts,
        };
    }

    /// <summary>Repairs unknown profile keys, resolver addresses and port-forward rules.</summary>
    public void Normalize()
    {
        Profile = NullSafe.Text(Profile).Trim().ToLowerInvariant() switch
        {
            ProfileInsignia => ProfileInsignia,
            ProfileLan => ProfileLan,
            _ => ProfileDefault,
        };
        InsigniaPrimaryDns = NormalizeIpv4(InsigniaPrimaryDns, DefaultInsigniaPrimaryDns);
        InsigniaSecondaryDns = NormalizeIpv4(InsigniaSecondaryDns, DefaultInsigniaSecondaryDns);
        PcapInterface = SanitizeSingleLine(PcapInterface);
        NatForwardPorts = FormatPortForwards(ParsePortForwards(NatForwardPorts));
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

    /// <summary>Parses NAT port-forward rules, dropping malformed or duplicate entries.</summary>
    /// <param name="text">Semicolon-separated <c>host:guest:protocol</c> rules.</param>
    /// <returns>The valid rules in input order.</returns>
    internal static IReadOnlyList<(int HostPort, int GuestPort, string Protocol)> ParsePortForwards(
        string? text)
    {
        var result = new List<(int HostPort, int GuestPort, string Protocol)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in NullSafe.Text(text).Split(
                     [';', '\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = raw.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length is < 2 or > 3
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int host)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int guest)
                || host is < 1 or > 65535
                || guest is < 1 or > 65535)
            {
                continue;
            }

            string protocol = parts.Length == 3 ? parts[2].ToLowerInvariant() : "tcp";
            if (protocol is not ("tcp" or "udp"))
            {
                continue;
            }

            string canonical = host.ToString(CultureInfo.InvariantCulture)
                               + ":" + guest.ToString(CultureInfo.InvariantCulture)
                               + ":" + protocol;
            if (seen.Add(canonical))
            {
                result.Add((host, guest, protocol));
            }
        }

        return result;
    }

    /// <summary>Formats parsed NAT port-forward rules back into settings text.</summary>
    /// <param name="rules">Parsed rules.</param>
    /// <returns>The canonical semicolon-separated text.</returns>
    internal static string FormatPortForwards(
        IReadOnlyList<(int HostPort, int GuestPort, string Protocol)> rules)
    {
        var parts = new List<string>(rules.Count);
        foreach ((int host, int guest, string protocol) in rules)
        {
            parts.Add(
                host.ToString(CultureInfo.InvariantCulture)
                + ":" + guest.ToString(CultureInfo.InvariantCulture)
                + ":" + protocol);
        }

        return string.Join("; ", parts);
    }

    private static string SanitizeSingleLine(string? value)
    {
        string text = NullSafe.Text(value).Trim();
        return text.AsSpan().IndexOfAny(['\0', '\r', '\n']) >= 0 ? string.Empty : text;
    }

    private static string NormalizeIpv4(string? value, string fallback)
    {
        return IsValidIpv4(value) ? value!.Trim() : fallback;
    }
}
