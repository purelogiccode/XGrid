using System;
using System.Net;
using System.Net.Sockets;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>Finds two loopback UDP ports for xemu and the local bridge.</summary>
internal static class NetplayPortAllocator
{
    /// <summary>Allocates two different loopback UDP ports.</summary>
    /// <returns>The core bind port and the bridge port.</returns>
    internal static (int CorePort, int BridgePort) Allocate()
    {
        for (int attempt = 0; attempt < 32; attempt++)
        {
            int corePort = FindFreePort();
            int bridgePort = FindFreePort();
            if (corePort != bridgePort)
            {
                return (corePort, bridgePort);
            }
        }

        throw new InvalidOperationException("Could not allocate two loopback UDP ports for network play.");
    }

    private static int FindFreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }
}
