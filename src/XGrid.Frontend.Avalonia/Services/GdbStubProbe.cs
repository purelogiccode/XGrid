using System;
using System.Net.NetworkInformation;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>The shell's view of the QEMU gdbstub socket.</summary>
public enum GdbStubState
{
    /// <summary>The port is closed, or the host cannot inspect TCP state.</summary>
    Unavailable,

    /// <summary>The core is listening, but no debugger is attached.</summary>
    Listening,

    /// <summary>A debugger holds an established connection to the stub.</summary>
    Attached,
}

/// <summary>
/// Reads the host TCP table to show whether the gdbstub is listening and
/// whether a debugger is attached. The shell never connects to the stub.
/// </summary>
public static class GdbStubProbe
{
    /// <summary>Probes one gdbstub port.</summary>
    /// <param name="port">The TCP port the core was told to listen on.</param>
    /// <returns>The current socket state.</returns>
    public static GdbStubState Probe(int port)
    {
        if (port is < 1 or > 65535)
        {
            return GdbStubState.Unavailable;
        }

        try
        {
            IPGlobalProperties properties = IPGlobalProperties.GetIPGlobalProperties();
            foreach (TcpConnectionInformation connection in properties.GetActiveTcpConnections())
            {
                if (connection.LocalEndPoint.Port == port
                    && connection.State == TcpState.Established)
                {
                    return GdbStubState.Attached;
                }
            }

            foreach (var listener in properties.GetActiveTcpListeners())
            {
                if (listener.Port == port)
                {
                    return GdbStubState.Listening;
                }
            }
        }
        catch (NetworkInformationException)
        {
            return GdbStubState.Unavailable;
        }
        catch (PlatformNotSupportedException)
        {
            return GdbStubState.Unavailable;
        }

        return GdbStubState.Unavailable;
    }
}
