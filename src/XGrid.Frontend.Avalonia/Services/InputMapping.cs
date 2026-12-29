using System;
using System.Collections.Generic;
using Avalonia.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Input;
using XGridMouseButton = XGrid.Input.MouseButton;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Projects the persisted input settings onto the pure input mapping.</summary>
public static class InputMapping
{
    /// <summary>Builds the gamepad options for a launch/poll.</summary>
    /// <param name="settings">Input settings.</param>
    public static GamepadMappingOptions Create(InputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var bindings = new Dictionary<PadAction, GamepadSource>();
        foreach (PadAction action in PadActions.All)
        {
            if (settings.Gamepad.TryGetValue(action.ToString(), out string? source)
                && GamepadSources.TryParse(source, out GamepadSource parsed))
            {
                bindings[action] = parsed;
            }
            else
            {
                bindings[action] = GamepadMappingOptions.DefaultBindings[action];
            }
        }

        return new GamepadMappingOptions
        {
            LeftDeadZonePercent = settings.LeftDeadZonePercent,
            RightDeadZonePercent = settings.RightDeadZonePercent,
            TriggerThresholdPercent = settings.TriggerThresholdPercent,
            InvertLeftY = settings.InvertLeftY,
            InvertRightY = settings.InvertRightY,
            SwapSticks = settings.SwapSticks,
            SwapFaceButtons = settings.SwapFaceButtons,
            LeftStickSquare = settings.LeftStickSquare,
            RightStickSquare = settings.RightStickSquare,
            MouseStick = MouseStickTargets.TryParse(settings.MouseStick, out MouseStickTarget mouseStick)
                ? mouseStick
                : MouseStickTarget.Off,
            MouseSensitivityPercent = Math.Clamp(
                settings.MouseSensitivityPercent,
                GamepadMappingOptions.MouseSensitivityMinPercent,
                GamepadMappingOptions.MouseSensitivityMaxPercent),
            Bindings = bindings,
        };
    }

    /// <summary>
    /// Returns true when the core game window should capture the mouse: the
    /// mouse moves a stick or at least one mouse button drives an action.
    /// </summary>
    /// <param name="settings">Input settings.</param>
    public static bool WantsMouseCapture(InputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // Light gun and Steel Battalion ports aim with the pointer over the
        // core window; capturing the mouse for a stick would take it away.
        foreach (string kind in XemuControllerKinds.NormalizePorts(settings.ControllerKinds))
        {
            if (string.Equals(kind, XemuControllerKinds.LightGun, StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, XemuControllerKinds.SteelBattalion, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (MouseStickTargets.TryParse(settings.MouseStick, out MouseStickTarget mouseStick)
            && mouseStick != MouseStickTarget.Off)
        {
            return true;
        }

        foreach (PadAction action in PadActions.All)
        {
            if (settings.MouseButtons.TryGetValue(action.ToString(), out string? button)
                && MouseButtons.TryParse(button, out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Maps a keyboard key to the first action bound to it.</summary>
    /// <param name="settings">Input settings.</param>
    /// <param name="key">Pressed key.</param>
    /// <param name="action">Mapped action.</param>
    public static bool TryMapKey(InputSettings settings, Key key, out PadAction action)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (KeyboardKeys.IsReserved(key))
        {
            action = default;
            return false;
        }

        foreach (PadAction candidate in PadActions.All)
        {
            if (!settings.Keyboard.TryGetValue(candidate.ToString(), out string? keys))
            {
                continue;
            }

            foreach (Key bound in KeyboardKeys.ParseList(keys))
            {
                if (bound == key)
                {
                    action = candidate;
                    return true;
                }
            }
        }

        action = default;
        return false;
    }

    /// <summary>Overlays the pressed keyboard keys on a gamepad report.</summary>
    /// <param name="gamepad">Gamepad report.</param>
    /// <param name="settings">Input settings.</param>
    /// <param name="pressed">Pressed keys.</param>
    public static HostPad MergeKeyboard(HostPad gamepad, InputSettings settings, IEnumerable<Key> pressed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(pressed);
        ushort buttons = gamepad.Buttons;
        var analog = (byte[])gamepad.Analog.Clone();
        foreach (Key key in pressed)
        {
            if (TryMapKey(settings, key, out PadAction action))
            {
                PadStateBuilder.Apply(action, 255, ref buttons, analog);
            }
        }

        return new HostPad(buttons, analog, (short[])gamepad.Sticks.Clone());
    }

    /// <summary>Overlays held mouse buttons on a pad report.</summary>
    /// <param name="gamepad">Gamepad report after keyboard and stick merging.</param>
    /// <param name="settings">Input settings carrying the mouse button bindings.</param>
    /// <param name="held">Mouse buttons currently held.</param>
    public static HostPad MergeMouseButtons(HostPad gamepad, InputSettings settings, MouseButtonMask held)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ushort buttons = gamepad.Buttons;
        var analog = (byte[])gamepad.Analog.Clone();
        if (held != MouseButtonMask.None)
        {
            foreach (PadAction action in PadActions.All)
            {
                if (!settings.MouseButtons.TryGetValue(action.ToString(), out string? name)
                    || !MouseButtons.TryParse(name, out XGridMouseButton button)
                    || (held & MouseButtons.Mask(button)) == MouseButtonMask.None)
                {
                    continue;
                }

                PadStateBuilder.Apply(action, 255, ref buttons, analog);
            }
        }

        return new HostPad(buttons, analog, (short[])gamepad.Sticks.Clone());
    }

    /// <summary>Replaces one stick's axes with the mouse-mapped position.</summary>
    /// <param name="gamepad">Gamepad report.</param>
    /// <param name="target">Stick the mouse moves.</param>
    /// <param name="x">Horizontal axis, -32767 to 32767.</param>
    /// <param name="y">Vertical axis, -32767 to 32767.</param>
    public static HostPad MergeMouseStick(HostPad gamepad, MouseStickTarget target, short x, short y)
    {
        var sticks = (short[])gamepad.Sticks.Clone();
        if (target == MouseStickTarget.Left)
        {
            sticks[0] = x;
            sticks[1] = y;
        }
        else if (target == MouseStickTarget.Right)
        {
            sticks[2] = x;
            sticks[3] = y;
        }

        return new HostPad(gamepad.Buttons, (byte[])gamepad.Analog.Clone(), sticks);
    }
}
