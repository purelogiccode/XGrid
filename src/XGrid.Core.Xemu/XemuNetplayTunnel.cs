using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// The two loopback UDP ports that connect one core to the shell's network-play
/// bridge. The core binds <paramref name="CorePort"/> and sends Ethernet frames
/// to <paramref name="BridgePort"/>; the bridge binds the latter and sends
/// frames back to the former.
/// </summary>
/// <param name="CorePort">Loopback UDP port the core receives frames on.</param>
/// <param name="BridgePort">Loopback UDP port the bridge listens on.</param>
public sealed record XemuNetplayTunnel(int CorePort, int BridgePort)
{
    /// <summary>Validates both ports.</summary>
    /// <returns>True when the pair is usable.</returns>
    public bool IsValid()
    {
        return CorePort is >= 1 and <= 65535
               && BridgePort is >= 1 and <= 65535
               && CorePort != BridgePort;
    }

    /// <summary>Throws when the port pair is not usable.</summary>
    /// <exception cref="ArgumentException">Thrown when a port is invalid or the ports match.</exception>
    public void EnsureValid()
    {
        if (!IsValid())
        {
            throw new ArgumentException(
                $"The network-play tunnel needs two different UDP ports (got {CorePort} and {BridgePort}).");
        }
    }
}
