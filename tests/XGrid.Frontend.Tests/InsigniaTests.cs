using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Insignia profile settings, Live title catalog and connectivity probe.</summary>
public sealed class InsigniaTests
{
    [Fact]
    public void NetworkSettings_DefaultsAndNormalization()
    {
        var settings = new NetworkSettings();
        Assert.Equal(NetworkSettings.ProfileDefault, settings.Profile);
        Assert.Equal("46.101.64.175", settings.InsigniaPrimaryDns);
        Assert.Equal("8.8.8.8", settings.InsigniaSecondaryDns);

        settings.Profile = "insignia";
        settings.InsigniaPrimaryDns = " 1.1.1.1 ";
        settings.InsigniaSecondaryDns = "not-an-ip";
        settings.Normalize();

        Assert.Equal(NetworkSettings.ProfileInsignia, settings.Profile);
        Assert.Equal("1.1.1.1", settings.InsigniaPrimaryDns);
        Assert.Equal(NetworkSettings.DefaultInsigniaSecondaryDns, settings.InsigniaSecondaryDns);

        settings.Profile = "unknown";
        settings.InsigniaPrimaryDns = "::1";
        settings.Normalize();
        Assert.Equal(NetworkSettings.ProfileDefault, settings.Profile);
        Assert.Equal(NetworkSettings.DefaultInsigniaPrimaryDns, settings.InsigniaPrimaryDns);
        Assert.False(NetworkSettings.IsValidIpv4("999.1.1.1"));
        Assert.True(NetworkSettings.IsValidIpv4("46.101.64.175"));
    }

    [Fact]
    public void Settings_CloneAndRoundTripTheNetworkProfile()
    {
        var settings = new EmulatorSettings
        {
            Network = new NetworkSettings
            {
                Profile = NetworkSettings.ProfileInsignia,
                InsigniaPrimaryDns = "10.0.0.53",
                InsigniaSecondaryDns = "1.1.1.1",
            },
        };

        EmulatorSettings copy = settings.Clone();

        Assert.Equal(NetworkSettings.ProfileInsignia, copy.Network.Profile);
        Assert.Equal("10.0.0.53", copy.Network.InsigniaPrimaryDns);
        Assert.Equal("1.1.1.1", copy.Network.InsigniaSecondaryDns);
        Assert.NotSame(settings.Network, copy.Network);
    }

    [Fact]
    public void Catalog_MatchesLiveTitlesByIdAndName()
    {
        Assert.Equal(216, InsigniaCatalog.Count);
        Assert.True(InsigniaCatalog.IsSupported(0x4D530064, "Halo 2"));
        Assert.True(InsigniaCatalog.IsSupported(0, "Halo 2 (USA)"));
        Assert.True(InsigniaCatalog.IsSupported(0, "Conker: Live & Reloaded"));
        Assert.False(InsigniaCatalog.IsSupported(0x12345678, "Not A Live Title"));
        Assert.Equal("https://insignia.live/connect/xbox", InsigniaCatalog.AccountUrl);
    }

    [Fact]
    public async Task Probe_ReportsReadyDhcpDnsAndTcp()
    {
        var probe = new FakeProbe(new InsigniaDnsOutcome(true, "46.101.64.175", "ok"), null);
        var request = new InsigniaProbeRequest(true, false, false, "46.101.64.175", "8.8.8.8");

        InsigniaProbeResult result = await InsigniaDiagnostics.ProbeAsync(request, probe);

        Assert.True(result.DnsReachable);
        Assert.True(result.TcpReachable);
        Assert.Contains("ready on next launch", result.DhcpStatus, StringComparison.Ordinal);
        Assert.Contains("DNS 46.101.64.175: as.xboxlive.com -> 46.101.64.175", result.DnsStatus, StringComparison.Ordinal);
        Assert.Contains("TCP: connected to 46.101.64.175:80", result.TcpStatus, StringComparison.Ordinal);
        Assert.Equal(["46.101.64.175"], probe.QueriedServers);
    }

    [Fact]
    public async Task Probe_FallsBackToTheSecondaryResolver()
    {
        var probe = new FakeProbe(
            new InsigniaDnsOutcome(false, null, "timed out"),
            new InsigniaDnsOutcome(true, "46.101.64.175", "ok"));
        var request = new InsigniaProbeRequest(true, false, true, "46.101.64.175", "8.8.8.8");

        InsigniaProbeResult result = await InsigniaDiagnostics.ProbeAsync(request, probe);

        Assert.True(result.DnsReachable);
        Assert.Contains("active core NAT", result.DhcpStatus, StringComparison.Ordinal);
        Assert.Contains("fallback 8.8.8.8", result.DnsStatus, StringComparison.Ordinal);
        Assert.Equal(["46.101.64.175", "8.8.8.8"], probe.QueriedServers);
    }

    [Fact]
    public async Task Probe_ReportsUnreachableDnsAndSkipsTcp()
    {
        var probe = new FakeProbe(
            new InsigniaDnsOutcome(false, null, "timed out"),
            new InsigniaDnsOutcome(false, null, "timed out"));
        var request = new InsigniaProbeRequest(true, false, false, "46.101.64.175", "8.8.8.8");

        InsigniaProbeResult result = await InsigniaDiagnostics.ProbeAsync(request, probe);

        Assert.False(result.DnsReachable);
        Assert.False(result.TcpReachable);
        Assert.Contains("DNS unreachable", result.DnsStatus, StringComparison.Ordinal);
        Assert.Contains("TCP: skipped", result.TcpStatus, StringComparison.Ordinal);
        Assert.Null(probe.TcpAddress);
    }

    [Fact]
    public async Task Probe_InvalidDnsSkipsTheNetwork()
    {
        var probe = new FakeProbe(new InsigniaDnsOutcome(true, "1.1.1.1", "ok"), null);
        var request = new InsigniaProbeRequest(true, false, false, "not-an-ip", "8.8.8.8");

        InsigniaProbeResult result = await InsigniaDiagnostics.ProbeAsync(request, probe);

        Assert.False(result.DnsReachable);
        Assert.Empty(probe.QueriedServers);
        Assert.Contains("valid IPv4", result.DhcpStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_ReportsSystemLinkAndDisabledProfileStates()
    {
        var probe = new FakeProbe(new InsigniaDnsOutcome(true, "46.101.64.175", "ok"), null);
        InsigniaProbeResult disabled = await InsigniaDiagnostics.ProbeAsync(
            new InsigniaProbeRequest(false, false, false, "46.101.64.175", "8.8.8.8"), probe);
        Assert.Contains("profile is off", disabled.DhcpStatus, StringComparison.Ordinal);

        InsigniaProbeResult systemLink = await InsigniaDiagnostics.ProbeAsync(
            new InsigniaProbeRequest(true, true, true, "46.101.64.175", "8.8.8.8"), probe);
        Assert.Contains("System Link bridge is active", systemLink.DhcpStatus, StringComparison.Ordinal);

        InsigniaProbeResult lan = await InsigniaDiagnostics.ProbeAsync(
            new InsigniaProbeRequest(false, false, false, "46.101.64.175", "8.8.8.8", LanSelected: true),
            probe);
        Assert.Contains("LAN adapter profile", lan.DhcpStatus, StringComparison.Ordinal);
    }

    [Fact]
    public void DnsQueryAndAnswerParser_RoundTripAnARecord()
    {
        byte[] query = InsigniaDiagnostics.BuildDnsQuery("as.xboxlive.com", 0x1234);
        Assert.Equal(0x12, query[0]);
        Assert.Equal(0x34, query[1]);
        Assert.Equal(0x01, query[2]);
        Assert.Equal(0x00, query[3]);
        Assert.Contains((byte)2, query);
        Assert.Contains((byte)'a', query);
        Assert.Equal(0, query[^5]);
        Assert.Equal(1, query[^1]);

        byte[] response = BuildAnswer(query, 0x1234, [46, 101, 64, 175]);
        Assert.True(InsigniaDiagnostics.TryParseDnsAnswer(response, 0x1234, out string? address, out string detail));
        Assert.Equal("ok", detail);
        Assert.Equal("46.101.64.175", address);
        Assert.False(InsigniaDiagnostics.TryParseDnsAnswer(response, 0x9999, out _, out string mismatch));
        Assert.Contains("mismatch", mismatch, StringComparison.Ordinal);
    }

    private static byte[] BuildAnswer(byte[] query, ushort id, byte[] ip)
    {
        // Copy header and question, set QR + RA and one answer, append compressed A record.
        byte[] question = query[12..];
        var response = new byte[12 + question.Length + 16];
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), id);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2, 2), 0x8180);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(6, 2), 1);
        question.CopyTo(response, 12);
        int offset = 12 + question.Length;
        response[offset] = 0xC0;
        response[offset + 1] = 0x0C;
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(offset + 2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(offset + 4, 2), 1);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(offset + 6, 4), 60);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(offset + 10, 2), 4);
        ip.CopyTo(response, offset + 12);
        return response;
    }

    private sealed class FakeProbe(InsigniaDnsOutcome primary, InsigniaDnsOutcome? fallback) : IInsigniaNetworkProbe
    {
        public List<string> QueriedServers { get; } = [];

        public string? TcpAddress { get; private set; }

        public Task<InsigniaDnsOutcome> QueryDnsAsync(
            string server,
            string hostName,
            CancellationToken cancellationToken)
        {
            _ = hostName;
            _ = cancellationToken;
            QueriedServers.Add(server);
            return Task.FromResult(QueriedServers.Count == 1 || fallback is null ? primary : fallback);
        }

        public Task<string?> TryTcpAsync(
            string address,
            IReadOnlyList<int> ports,
            CancellationToken cancellationToken)
        {
            _ = ports;
            _ = cancellationToken;
            TcpAddress = address;
            return Task.FromResult<string?>(address + ":80");
        }
    }
}
