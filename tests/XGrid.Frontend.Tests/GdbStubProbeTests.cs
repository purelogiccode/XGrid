using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the host-side gdbstub socket probe used by the Developer page.</summary>
public sealed class GdbStubProbeTests
{
    [Fact]
    public void Probe_ReportsAnInvalidPortAsUnavailable()
    {
        Assert.Equal(GdbStubState.Unavailable, GdbStubProbe.Probe(0));
        Assert.Equal(GdbStubState.Unavailable, GdbStubProbe.Probe(65536));
    }

    [Fact]
    public async Task Probe_DistinguishesListeningFromAttached()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.Equal(GdbStubState.Listening, GdbStubProbe.Probe(port));

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            using TcpClient accepted = await listener.AcceptTcpClientAsync();

            Assert.Equal(GdbStubState.Attached, GdbStubProbe.Probe(port));
        }
        finally
        {
            listener.Stop();
        }
    }
}
