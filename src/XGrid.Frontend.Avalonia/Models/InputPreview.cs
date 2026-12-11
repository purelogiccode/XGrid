using XGrid.Input;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// One live snapshot for the input test panel: the mapped pad, the host backend
/// and slot driving it, and the rumble strengths the core last requested.
/// </summary>
public sealed class InputPreview
{
    /// <summary>Creates a preview.</summary>
    /// <param name="pad">Mapped pad report.</param>
    /// <param name="connected">True when a host pad answered the poll.</param>
    /// <param name="available">True when the shell can read pads on this host.</param>
    /// <param name="backend">Backend name, such as <c>XInput</c> or <c>SDL</c>.</param>
    /// <param name="device">Friendly device name when the backend has one.</param>
    /// <param name="slot">Assigned host slot, or -1 when no pad is connected.</param>
    /// <param name="rumbleLeft">Left motor strength, 0 to 65535.</param>
    /// <param name="rumbleRight">Right motor strength, 0 to 65535.</param>
    public InputPreview(
        HostPad pad,
        bool connected,
        bool available,
        string backend,
        string? device,
        int slot,
        int rumbleLeft,
        int rumbleRight)
    {
        Pad = pad;
        Connected = connected;
        Available = available;
        Backend = backend;
        Device = device;
        Slot = slot;
        RumbleLeft = rumbleLeft;
        RumbleRight = rumbleRight;
    }

    /// <summary>Gets a snapshot for a host where the shell cannot read pads.</summary>
    public static InputPreview Unavailable { get; } = new(
        HostPad.Neutral,
        connected: false,
        available: false,
        backend: string.Empty,
        device: null,
        slot: -1,
        rumbleLeft: 0,
        rumbleRight: 0);

    /// <summary>Gets the mapped pad report.</summary>
    public HostPad Pad { get; }

    /// <summary>Gets a value indicating whether a host pad answered the poll.</summary>
    public bool Connected { get; }

    /// <summary>Gets a value indicating whether the shell can read pads on this host.</summary>
    public bool Available { get; }

    /// <summary>Gets the backend name, such as <c>XInput</c> or <c>SDL</c>.</summary>
    public string Backend { get; }

    /// <summary>Gets the friendly device name when the backend has one.</summary>
    public string? Device { get; }

    /// <summary>Gets the assigned host slot, or -1 when no pad is connected.</summary>
    public int Slot { get; }

    /// <summary>Gets the left motor strength, 0 to 65535.</summary>
    public int RumbleLeft { get; }

    /// <summary>Gets the right motor strength, 0 to 65535.</summary>
    public int RumbleRight { get; }
}
