using System;
using System.Collections.Generic;

namespace XGrid.Input;

/// <summary>
/// Creates the host pad backend for the current platform: XInput on Windows and
/// SDL3 elsewhere. Both backends publish the same <see cref="HostPad"/> records
/// and rumble strengths, so player slots, bindings and the core input contract do not
/// depend on which one is active.
/// </summary>
public static class HostPadReaders
{
    /// <summary>The number of player slots the shell can assign.</summary>
    public const int MaxSlots = 4;

    /// <summary>
    /// Creates a reader for one player slot.
    /// </summary>
    /// <param name="slot">Backend slot, 0 to <see cref="MaxSlots"/> - 1.</param>
    /// <returns>
    /// A reader when the platform backend loaded, or null when the platform has
    /// no usable backend. Callers keep the keyboard path working in that case.
    /// </returns>
    public static IHostPadReader? Create(int slot)
    {
        return Create(slot, out _);
    }

    /// <summary>
    /// Lists the pads the shell backend can see without opening them.
    /// </summary>
    /// <returns>
    /// Connected pads in slot order, or an empty list when the backend is
    /// unavailable or no controller is connected.
    /// </returns>
    public static IReadOnlyList<HostPadDevice> Enumerate()
    {
        if (OperatingSystem.IsWindows())
        {
            var xinput = new XInputGamepadReader();
            bool available = xinput.IsAvailable;
            xinput.Dispose();
            if (available)
            {
                var devices = new List<HostPadDevice>(MaxSlots);
                for (int slot = 0; slot < MaxSlots; slot++)
                {
                    using var reader = new XInputGamepadReader(slot);
                    if (reader.TryRead(out _))
                    {
                        devices.Add(new HostPadDevice(slot, "XInput", "XInput"));
                    }
                }

                return devices;
            }
        }

        return SdlGamepadReader.EnumerateDevices();
    }

    /// <summary>
    /// Creates a reader for one player slot and reports why the backend could
    /// not be used.
    /// </summary>
    /// <param name="slot">Backend slot, 0 to <see cref="MaxSlots"/> - 1.</param>
    /// <param name="problem">Receives the backend error, or null on success.</param>
    /// <returns>A reader when the platform backend loaded, or null otherwise.</returns>
    public static IHostPadReader? Create(int slot, out string? problem)
    {
        if (slot < 0 || slot >= MaxSlots)
        {
            problem = "Gamepad slot " + slot + " is outside the four player slots.";
            return null;
        }

        string? xinputProblem = null;
        if (OperatingSystem.IsWindows())
        {
            var xinput = new XInputGamepadReader(slot);
            if (xinput.IsAvailable)
            {
                problem = null;
                return xinput;
            }

            xinputProblem = xinput.Problem;
            xinput.Dispose();
        }

        var sdl = new SdlGamepadReader(slot);
        if (sdl.IsAvailable)
        {
            problem = null;
            return sdl;
        }

        problem = sdl.Problem ?? xinputProblem;
        sdl.Dispose();
        return null;
    }
}
