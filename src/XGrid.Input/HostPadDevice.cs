namespace XGrid.Input;

/// <summary>
/// One host pad the active shell backend can see. <see cref="Slot"/> is the
/// value stored in the player assignment: an SDL connected-gamepad index when
/// SDL3 is active (including on Windows), or an XInput user index when Windows
/// falls back to XInput.
/// </summary>
/// <param name="Slot">Backend slot index.</param>
/// <param name="Name">Friendly device name, or the backend label when it has none.</param>
/// <param name="Backend">Backend name, <c>XInput</c> or <c>SDL</c>.</param>
public sealed record HostPadDevice(int Slot, string Name, string Backend);
