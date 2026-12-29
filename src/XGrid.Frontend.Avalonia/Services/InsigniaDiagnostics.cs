using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>The shell state supplied to an Insignia connectivity check.</summary>
/// <param name="InsigniaSelected">True when the Insignia profile is selected.</param>
/// <param name="SystemLinkActive">True when a System Link room is active.</param>
/// <param name="Running">True while a console session is running.</param>
/// <param name="PrimaryDns">Configured primary resolver.</param>
/// <param name="SecondaryDns">Configured public fallback resolver.</param>
/// <param name="LanSelected">True when the LAN adapter (pcap) profile is selected.</param>
public sealed record InsigniaProbeRequest(
    bool InsigniaSelected,
    bool SystemLinkActive,
    bool Running,
    string PrimaryDns,
    string SecondaryDns,
    bool LanSelected = false);

/// <summary>The three status lines returned by the Insignia check.</summary>
/// <param name="DhcpStatus">Guest DHCP profile status.</param>
/// <param name="DnsStatus">Resolver query result.</param>
/// <param name="TcpStatus">TCP reachability result.</param>
/// <param name="DnsReachable">True when the primary or secondary resolver answered.</param>
/// <param name="TcpReachable">True when a TCP connection to the resolved service host succeeded.</param>
public sealed record InsigniaProbeResult(
    string DhcpStatus,
    string DnsStatus,
    string TcpStatus,
    bool DnsReachable,
    bool TcpReachable);

/// <summary>One DNS query result from the probe seam.</summary>
/// <param name="Success">True when an answer was parsed.</param>
/// <param name="Address">The resolved IPv4 address, or null.</param>
/// <param name="Detail">A short diagnostic reason.</param>
internal sealed record InsigniaDnsOutcome(bool Success, string? Address, string Detail);

/// <summary>The network seam used by unit tests to drive the Insignia check.</summary>
internal interface IInsigniaNetworkProbe
{
    /// <summary>Queries one resolver for a host address.</summary>
    /// <param name="server">IPv4 resolver address.</param>
    /// <param name="hostName">Host name to resolve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The query outcome.</returns>
    Task<InsigniaDnsOutcome> QueryDnsAsync(string server, string hostName, CancellationToken cancellationToken);

    /// <summary>Attempts a TCP connection to one address and port list.</summary>
    /// <param name="address">Resolved IPv4 address.</param>
    /// <param name="ports">Candidate TCP ports.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The connected endpoint text, or null when none connected.</returns>
    Task<string?> TryTcpAsync(string address, IReadOnlyList<int> ports, CancellationToken cancellationToken);
}

/// <summary>
/// Host-side Insignia diagnostics used by the Settings > Network test action.
/// It reports the guest DHCP profile, sends a real DNS query for an Xbox Live
/// service host through the configured resolver and checks TCP reachability to
/// the resolved address. It never stores or transmits account credentials.
/// </summary>
public static class InsigniaDiagnostics
{
    /// <summary>The Xbox Live authentication host used for the DNS probe.</summary>
    public const string ProbeHost = "as.xboxlive.com";

    private static readonly int[] TcpPorts = [80, 443, 3074];

    /// <summary>Runs the Insignia check against the real network.</summary>
    /// <param name="request">Current profile and resolver state.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The three status lines and reachability flags.</returns>
    public static Task<InsigniaProbeResult> ProbeAsync(
        InsigniaProbeRequest request,
        CancellationToken cancellationToken = default)
    {
        return ProbeAsync(request, new SocketInsigniaNetworkProbe(), cancellationToken);
    }

    internal static async Task<InsigniaProbeResult> ProbeAsync(
        InsigniaProbeRequest request,
        IInsigniaNetworkProbe probe,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(probe);
        string primary = request.PrimaryDns.Trim();
        string secondary = request.SecondaryDns.Trim();
        bool primaryValid = NetworkSettings.IsValidIpv4(primary);
        bool secondaryValid = NetworkSettings.IsValidIpv4(secondary);
        if (!primaryValid || !secondaryValid)
        {
            const string invalid = "Enter valid IPv4 addresses for both resolvers first.";
            return new InsigniaProbeResult(
                "Guest DHCP: not tested - " + invalid,
                "DNS: skipped - " + invalid,
                "TCP: skipped - " + invalid,
                DnsReachable: false,
                TcpReachable: false);
        }

        string dhcpStatus = DescribeDhcp(request, primary);
        InsigniaDnsOutcome primaryOutcome = await probe
            .QueryDnsAsync(primary, ProbeHost, cancellationToken)
            .ConfigureAwait(false);
        InsigniaDnsOutcome effective = primaryOutcome;
        string dnsStatus;
        if (primaryOutcome.Success && !string.IsNullOrWhiteSpace(primaryOutcome.Address))
        {
            dnsStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"DNS {primary}: {ProbeHost} -> {primaryOutcome.Address}.");
        }
        else if (!string.Equals(primary, secondary, StringComparison.Ordinal))
        {
            InsigniaDnsOutcome fallback = await probe
                .QueryDnsAsync(secondary, ProbeHost, cancellationToken)
                .ConfigureAwait(false);
            if (fallback.Success && !string.IsNullOrWhiteSpace(fallback.Address))
            {
                effective = fallback;
                dnsStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"DNS {primary} failed ({primaryOutcome.Detail}); fallback {secondary}: {ProbeHost} -> {fallback.Address}.");
            }
            else
            {
                dnsStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"DNS unreachable: {primary} ({primaryOutcome.Detail}); {secondary} ({fallback.Detail}). Check the internet connection and DNS hijacking.");
            }
        }
        else
        {
            dnsStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"DNS unreachable: {primary} ({primaryOutcome.Detail}).");
        }

        bool dnsReachable = effective.Success && !string.IsNullOrWhiteSpace(effective.Address);
        string tcpStatus;
        bool tcpReachable;
        if (!dnsReachable)
        {
            tcpStatus = "TCP: skipped because DNS did not resolve an address for " + ProbeHost + ".";
            tcpReachable = false;
        }
        else
        {
            string? connected = await probe
                .TryTcpAsync(effective.Address!, TcpPorts, cancellationToken)
                .ConfigureAwait(false);
            tcpReachable = !string.IsNullOrWhiteSpace(connected);
            tcpStatus = tcpReachable
                ? "TCP: connected to " + connected + "."
                : "TCP: could not connect to " + effective.Address + " on port 80, 443 or 3074.";
        }

        return new InsigniaProbeResult(dhcpStatus, dnsStatus, tcpStatus, dnsReachable, tcpReachable);
    }

    private static string DescribeDhcp(InsigniaProbeRequest request, string primary)
    {
        if (!request.InsigniaSelected)
        {
            return request.LanSelected
                ? "Guest DHCP: LAN adapter profile is selected; the console uses the pcap bridge and no Insignia DNS override."
                : "Guest DHCP: Insignia profile is off; normal launches use the core NAT default DNS.";
        }

        if (request.SystemLinkActive)
        {
            return "Guest DHCP: System Link bridge is active; Insignia DNS is not applied to a System Link launch.";
        }

        return request.Running
            ? "Guest DHCP: active core NAT (guest 10.0.2.15/24, gateway 10.0.2.2, DNS " + primary
              + "). Restart the game if it was launched before enabling this profile."
            : "Guest DHCP: ready on next launch (core NAT DHCP 10.0.2.15/24, gateway 10.0.2.2, DNS "
              + primary + ").";
    }

    internal static byte[] BuildDnsQuery(string hostName, ushort transactionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
        byte[] labels = Encoding.ASCII.GetBytes(hostName);
        var query = new List<byte>(12 + labels.Length + 6)
        {
            (byte)(transactionId >> 8),
            (byte)transactionId,
            0x01, 0x00,
            0x00, 0x01,
            0x00, 0x00,
            0x00, 0x00,
            0x00, 0x00,
        };
        int start = 0;
        for (int index = 0; index <= labels.Length; index++)
        {
            if (index == labels.Length || labels[index] == (byte)'.')
            {
                int length = index - start;
                if (length is <= 0 or > 63)
                {
                    throw new ArgumentException("Invalid DNS host name.", nameof(hostName));
                }

                query.Add((byte)length);
                for (int offset = start; offset < index; offset++)
                {
                    query.Add(labels[offset]);
                }

                start = index + 1;
            }
        }

        query.Add(0x00);
        query.Add(0x00);
        query.Add(0x01);
        query.Add(0x00);
        query.Add(0x01);
        return query.ToArray();
    }

    internal static bool TryParseDnsAnswer(
        byte[] response,
        ushort transactionId,
        out string? address,
        out string detail)
    {
        address = null;
        detail = "malformed response";
        if (response.Length < 12)
        {
            return false;
        }

        ushort responseId = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(0, 2));
        if (responseId != transactionId)
        {
            detail = "transaction id mismatch";
            return false;
        }

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2, 2));
        if ((flags & 0x8000) == 0)
        {
            detail = "not a response";
            return false;
        }

        int rcode = flags & 0x000F;
        if (rcode != 0)
        {
            detail = "resolver returned RCODE " + rcode.ToString(CultureInfo.InvariantCulture);
            return false;
        }

        int questionCount = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(4, 2));
        int answerCount = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6, 2));
        int offset = 12;
        for (int question = 0; question < questionCount; question++)
        {
            if (!TrySkipName(response, ref offset) || offset + 4 > response.Length)
            {
                return false;
            }

            offset += 4;
        }

        for (int answer = 0; answer < answerCount; answer++)
        {
            if (!TrySkipName(response, ref offset) || offset + 10 > response.Length)
            {
                return false;
            }

            int type = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset, 2));
            int klass = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 2, 2));
            int dataLength = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 8, 2));
            offset += 10;
            if (offset + dataLength > response.Length)
            {
                return false;
            }

            if (type == 1 && klass == 1 && dataLength == 4)
            {
                address = new IPAddress(response.AsSpan(offset, 4).ToArray()).ToString();
                detail = "ok";
                return true;
            }

            offset += dataLength;
        }

        detail = "no A record";
        return false;
    }

    private static bool TrySkipName(byte[] data, ref int offset)
    {
        int guard = 0;
        while (offset < data.Length && guard++ < 128)
        {
            byte length = data[offset];
            if (length == 0)
            {
                offset++;
                return true;
            }

            if ((length & 0xC0) == 0xC0)
            {
                offset += 2;
                return offset <= data.Length;
            }

            if ((length & 0xC0) != 0 || offset + 1 + length > data.Length)
            {
                return false;
            }

            offset += 1 + length;
        }

        return false;
    }

    private sealed class SocketInsigniaNetworkProbe : IInsigniaNetworkProbe
    {
        public async Task<InsigniaDnsOutcome> QueryDnsAsync(
            string server,
            string hostName,
            CancellationToken cancellationToken)
        {
            if (!IPAddress.TryParse(server, out IPAddress? address))
            {
                return new InsigniaDnsOutcome(false, null, "invalid address");
            }

            ushort id = (ushort)(Environment.TickCount64 & 0xFFFF);
            byte[] query = BuildDnsQuery(hostName, id);
            try
            {
                using var client = new UdpClient(address.AddressFamily);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                _ = await client
                    .SendAsync(query, new IPEndPoint(address, 53), timeout.Token)
                    .ConfigureAwait(false);
                UdpReceiveResult reply = await client.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                bool parsed = TryParseDnsAnswer(reply.Buffer, id, out string? resolved, out string detail);
                return new InsigniaDnsOutcome(parsed, resolved, detail);
            }
            catch (OperationCanceledException)
            {
                return new InsigniaDnsOutcome(false, null, "timed out");
            }
            catch (SocketException exception)
            {
                return new InsigniaDnsOutcome(false, null, exception.SocketErrorCode.ToString());
            }
            catch (ObjectDisposedException)
            {
                return new InsigniaDnsOutcome(false, null, "cancelled");
            }
        }

        public async Task<string?> TryTcpAsync(
            string address,
            IReadOnlyList<int> ports,
            CancellationToken cancellationToken)
        {
            if (!IPAddress.TryParse(address, out IPAddress? parsed))
            {
                return null;
            }

            foreach (int port in ports)
            {
                using var client = new TcpClient(parsed.AddressFamily);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    await client.ConnectAsync(parsed, port, timeout.Token).ConfigureAwait(false);
                    if (client.Connected)
                    {
                        return parsed + ":" + port.ToString(CultureInfo.InvariantCulture);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Try the next port.
                }
                catch (SocketException)
                {
                    // Try the next port.
                }
            }

            return null;
        }
    }
}
