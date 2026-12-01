using System;

namespace XGrid.Input;

/// <summary>SDL3 gamepad buttons, in the order of <c>SDL_GamepadButton</c>.</summary>
[Flags]
public enum SdlPadButton : ushort
{
    /// <summary>No button held.</summary>
    None = 0,

    /// <summary>Bottom face button (A on an Xbox pad).</summary>
    South = 1 << 0,

    /// <summary>Right face button (B).</summary>
    East = 1 << 1,

    /// <summary>Left face button (X).</summary>
    West = 1 << 2,

    /// <summary>Top face button (Y).</summary>
    North = 1 << 3,

    /// <summary>Back/View button.</summary>
    Back = 1 << 4,

    /// <summary>Guide/Home button.</summary>
    Guide = 1 << 5,

    /// <summary>Start/Menu button.</summary>
    Start = 1 << 6,

    /// <summary>Left stick click.</summary>
    LeftStick = 1 << 7,

    /// <summary>Right stick click.</summary>
    RightStick = 1 << 8,

    /// <summary>Left shoulder.</summary>
    LeftShoulder = 1 << 9,

    /// <summary>Right shoulder.</summary>
    RightShoulder = 1 << 10,

    /// <summary>D-pad up.</summary>
    DpadUp = 1 << 11,

    /// <summary>D-pad down.</summary>
    DpadDown = 1 << 12,

    /// <summary>D-pad left.</summary>
    DpadLeft = 1 << 13,

    /// <summary>D-pad right.</summary>
    DpadRight = 1 << 14,
}

/// <summary>
/// Translates SDL3 gamepad state into the emulated Xbox pad report.
/// </summary>
/// <remarks>
/// SDL and XInput describe the same pad with different signs and ranges, so
/// this adapter normalises the SDL fields into XInput's shape and reuses
/// <see cref="XInputPadMapping"/> for bindings, dead zones and report layout.
/// SDL stick Y is positive down; the Xbox report and XInput are positive up,
/// so both Y axes are negated first. SDL triggers are 0..32767 and become the
/// report's 0..255 analog bytes.
/// </remarks>
public static class SdlPadMapping
{
    /// <summary>Translates raw SDL fields into a pad report with default options.</summary>
    /// <param name="buttons">Held buttons.</param>
    /// <param name="leftX">Left stick X, -32768 to 32767.</param>
    /// <param name="leftY">Left stick Y, -32768 to 32767, positive down.</param>
    /// <param name="rightX">Right stick X, -32768 to 32767.</param>
    /// <param name="rightY">Right stick Y, -32768 to 32767, positive down.</param>
    /// <param name="leftTrigger">Left trigger, 0 to 32767.</param>
    /// <param name="rightTrigger">Right trigger, 0 to 32767.</param>
    /// <returns>The equivalent Xbox pad report.</returns>
    public static HostPad Map(
        SdlPadButton buttons,
        short leftX,
        short leftY,
        short rightX,
        short rightY,
        short leftTrigger,
        short rightTrigger)
    {
        return Map(buttons, leftX, leftY, rightX, rightY, leftTrigger, rightTrigger, null);
    }

    /// <summary>Translates raw SDL fields into a pad report with user bindings.</summary>
    /// <param name="buttons">Held buttons.</param>
    /// <param name="leftX">Left stick X, -32768 to 32767.</param>
    /// <param name="leftY">Left stick Y, -32768 to 32767, positive down.</param>
    /// <param name="rightX">Right stick X, -32768 to 32767.</param>
    /// <param name="rightY">Right stick Y, -32768 to 32767, positive down.</param>
    /// <param name="leftTrigger">Left trigger, 0 to 32767.</param>
    /// <param name="rightTrigger">Right trigger, 0 to 32767.</param>
    /// <param name="options">Bindings and axis options, or null for defaults.</param>
    /// <returns>The equivalent Xbox pad report.</returns>
    public static HostPad Map(
        SdlPadButton buttons,
        short leftX,
        short leftY,
        short rightX,
        short rightY,
        short leftTrigger,
        short rightTrigger,
        GamepadMappingOptions? options)
    {
        ushort xinputButtons = 0;
        if ((buttons & SdlPadButton.South) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.ButtonA;
        }

        if ((buttons & SdlPadButton.East) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.ButtonB;
        }

        if ((buttons & SdlPadButton.West) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.ButtonX;
        }

        if ((buttons & SdlPadButton.North) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.ButtonY;
        }

        if ((buttons & SdlPadButton.Back) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.Back;
        }

        if ((buttons & SdlPadButton.Start) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.Start;
        }

        if ((buttons & SdlPadButton.LeftStick) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.LeftThumb;
        }

        if ((buttons & SdlPadButton.RightStick) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.RightThumb;
        }

        if ((buttons & SdlPadButton.LeftShoulder) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.LeftShoulder;
        }

        if ((buttons & SdlPadButton.RightShoulder) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.RightShoulder;
        }

        if ((buttons & SdlPadButton.DpadUp) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.DpadUp;
        }

        if ((buttons & SdlPadButton.DpadDown) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.DpadDown;
        }

        if ((buttons & SdlPadButton.DpadLeft) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.DpadLeft;
        }

        if ((buttons & SdlPadButton.DpadRight) != SdlPadButton.None)
        {
            xinputButtons |= XInputPadMapping.DpadRight;
        }

        return XInputPadMapping.Map(
            xinputButtons,
            ScaleTrigger(leftTrigger),
            ScaleTrigger(rightTrigger),
            leftX,
            Negate(leftY),
            rightX,
            Negate(rightY),
            options);
    }

    /// <summary>Scales an SDL trigger axis to the report's 0..255 analog byte.</summary>
    /// <param name="axis">SDL trigger value, 0 to 32767.</param>
    /// <returns>The scaled trigger value.</returns>
    public static byte ScaleTrigger(short axis)
    {
        int value = Math.Clamp((int)axis, 0, short.MaxValue);
        return (byte)(((value * 255) + 16_383) / short.MaxValue);
    }

    private static short Negate(short value)
    {
        return value == short.MinValue ? short.MaxValue : (short)-value;
    }
}
