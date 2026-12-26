using System;
using System.Collections.Generic;

namespace XGrid.Input;

/// <summary>
/// Creates the host pad backend for the current platform. SDL3 is preferred on
/// every host because it reads XInput/Xbox pads alongside DirectInput/HID
/// PlayStation controllers (DualShock and DualSense) and exposes them through
/// one normalized gamepad API; on Windows the native XInput reader remains the
/// fallback when the bundled SDL3 runtime cannot be loaded. Both backends
/// publish the same <see cref="HostPad"/> records and rumble strengths, so
/// player slots, bindings and the core input contract do not depend on which
/// one is active.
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
            if (SdlGamepadReader.TryEnumerateDevices(out IReadOnlyList<HostPadDevice> sdlDevices))
            {
                return sdlDevices;
            }

            return EnumerateXInput();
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

        if (OperatingSystem.IsWindows())
        {
            var sdl = new SdlGamepadReader(slot);
            if (sdl.IsAvailable)
            {
                problem = null;
                return sdl;
            }

            string? sdlProblem = sdl.Problem;
            sdl.Dispose();

            var xinput = new XInputGamepadReader(slot);
            if (xinput.IsAvailable)
            {
                problem = null;
                return xinput;
            }

            problem = sdlProblem ?? xinput.Problem;
            xinput.Dispose();
            return null;
        }

        var reader = new SdlGamepadReader(slot);
        if (reader.IsAvailable)
        {
            problem = null;
            return reader;
        }

        problem = reader.Problem;
        reader.Dispose();
        return null;
    }

    private static List<HostPadDevice> EnumerateXInput()
    {
        var probe = new XInputGamepadReader();
        bool available = probe.IsAvailable;
        probe.Dispose();
        if (!available)
        {
            return [];
        }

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
