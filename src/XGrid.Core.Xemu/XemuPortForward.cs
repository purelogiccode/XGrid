namespace XGrid.Core.Xemu;

/// <summary>One host-to-guest port forward for the core's user-mode NAT.</summary>
/// <param name="HostPort">Host TCP or UDP port to listen on.</param>
/// <param name="GuestPort">Guest port that receives the forwarded connection.</param>
/// <param name="Protocol">Transport protocol, <c>tcp</c> or <c>udp</c>.</param>
public sealed record XemuPortForward(int HostPort, int GuestPort, string Protocol);
