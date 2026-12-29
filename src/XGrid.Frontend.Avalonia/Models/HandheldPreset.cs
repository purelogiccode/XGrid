using System;
using XGrid.Core.Xemu;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Named shell configurations for couch and handheld play. The handheld
/// preset picks the core fullscreen start, a conservative internal resolution
/// scale and window size, the shipped Xbox controller bindings and the
/// big-picture couch library layout.
/// </summary>
public static class HandheldPreset
{
    /// <summary>The internal resolution multiplier chosen for handheld displays.</summary>
    public const int SurfaceScale = 2;

    /// <summary>The core window startup size chosen for 16:10 handheld displays.</summary>
    public const string StartupSize = "1280x800";

    /// <summary>
    /// Applies the handheld preset to a settings snapshot. Keyboard bindings
    /// and unrelated emulation, audio, network and library state are preserved.
    /// </summary>
    /// <param name="settings">Settings to update in place.</param>
    public static void Apply(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Graphics.FullscreenOnStartup = true;
        settings.Graphics.FullscreenExclusive = false;
        settings.Graphics.SurfaceScale = SurfaceScale;
        settings.Graphics.StartupSize = StartupSize;
        settings.CouchLayout = true;
        ApplyInput(settings.Input);
        settings.Normalize();
    }

    /// <summary>
    /// Applies the standard handheld controller map and stick defaults to an
    /// input snapshot without changing keyboard bindings.
    /// </summary>
    /// <param name="input">Input settings to update in place.</param>
    public static void ApplyInput(InputSettings input)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.Gamepad = InputDefaults.Gamepad();
        input.PlayerGamepads = [0, 1, 2, 3];
        input.ControllerKinds = XemuControllerKinds.Defaults();
        input.LeftDeadZonePercent = GamepadMappingOptions.DefaultLeftDeadZonePercent;
        input.RightDeadZonePercent = GamepadMappingOptions.DefaultRightDeadZonePercent;
        input.TriggerThresholdPercent = GamepadMappingOptions.DefaultTriggerThresholdPercent;
        input.InvertLeftY = false;
        input.InvertRightY = false;
        input.SwapSticks = false;
        input.SwapFaceButtons = false;
        input.LeftStickSquare = false;
        input.RightStickSquare = false;
        input.MouseStick = MouseStickTargets.Key(MouseStickTarget.Off);
        input.MouseSensitivityPercent = GamepadMappingOptions.DefaultMouseSensitivityPercent;
        input.MouseButtons = InputDefaults.MouseButtons();
        input.Normalize();
    }
}
