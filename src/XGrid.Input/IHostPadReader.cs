using System;

namespace XGrid.Input;

/// <summary>
/// A host gamepad backend that produces the emulated Xbox pad report and
/// accepts rumble output. Implementations are platform-specific: SDL3 on
/// Windows, Linux and macOS, with the native Windows XInput reader as the
/// fallback when SDL3 is unavailable.
/// </summary>
/// <remarks>
/// Reader instances are not thread-safe: construct and poll them on the UI
/// thread. A reader stays valid while its pad is unplugged, so hot-plugging the
/// same device lets polling resume without rebuilding the player assignment.
/// </remarks>
public interface IHostPadReader : IDisposable
{
    /// <summary>Gets whether the host backend loaded successfully.</summary>
    bool IsAvailable { get; }

    /// <summary>Gets the configured slot this reader represents, or -1 when it scans.</summary>
    int Slot { get; }

    /// <summary>Gets the slot of the last connected pad, or -1 when none is connected.</summary>
    int AssignedSlot { get; }

    /// <summary>Gets the backend name shown in logs, such as <c>XInput</c> or <c>SDL</c>.</summary>
    string BackendName { get; }

    /// <summary>Gets the connected pad's friendly name, or null when the backend has none.</summary>
    string? DeviceName { get; }

    /// <summary>Gets why the backend is unavailable, or null when it loaded.</summary>
    string? Problem { get; }

    /// <summary>
    /// Polls for controller state.
    /// </summary>
    /// <param name="pad">Receives the translated pad report when a controller is connected.</param>
    /// <param name="options">Bindings and axis options, or null for defaults.</param>
    /// <returns><c>true</c> when a controller reported state, <c>false</c> otherwise.</returns>
    bool TryRead(out HostPad pad, GamepadMappingOptions? options = null);

    /// <summary>Sets the two rumble motors on the connected pad.</summary>
    /// <param name="left">Left motor strength, 0..65535.</param>
    /// <param name="right">Right motor strength, 0..65535.</param>
    /// <returns><c>true</c> when the backend accepted the update.</returns>
    bool TrySetVibration(int left, int right);

    /// <summary>Stops both rumble motors on the connected pad.</summary>
    void StopVibration();
}
