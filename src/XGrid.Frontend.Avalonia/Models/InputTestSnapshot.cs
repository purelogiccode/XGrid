using System;
using System.Collections.Generic;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>One labelled button in the input test panel.</summary>
/// <param name="Label">Short action name.</param>
/// <param name="Pressed">True while the button is active.</param>
public sealed record InputTestButton(string Label, bool Pressed);

/// <summary>
/// Projects a <see cref="HostPad"/> report into the button, stick and trigger
/// values shown by the input test panel. The projection is pure so the display
/// can be pinned by tests without a controller or an Avalonia window.
/// </summary>
public sealed class InputTestSnapshot
{
    private const int FaceButtonThreshold = 64;

    /// <summary>Creates a snapshot for one pad report.</summary>
    /// <param name="pad">Pad report to display.</param>
    /// <param name="triggerThresholdPercent">Value below which a trigger reports released.</param>
    public InputTestSnapshot(HostPad pad, int triggerThresholdPercent = GamepadMappingOptions.DefaultTriggerThresholdPercent)
    {
        ArgumentNullException.ThrowIfNull(pad.Analog);
        ArgumentNullException.ThrowIfNull(pad.Sticks);
        TriggerThresholdPercent = Math.Clamp(triggerThresholdPercent, 0, 100);
        A = FaceButton(pad, PadAction.A);
        B = FaceButton(pad, PadAction.B);
        X = FaceButton(pad, PadAction.X);
        Y = FaceButton(pad, PadAction.Y);
        White = FaceButton(pad, PadAction.White);
        Black = FaceButton(pad, PadAction.Black);
        DpadUp = Digital(pad, PadAction.DpadUp);
        DpadDown = Digital(pad, PadAction.DpadDown);
        DpadLeft = Digital(pad, PadAction.DpadLeft);
        DpadRight = Digital(pad, PadAction.DpadRight);
        Start = Digital(pad, PadAction.Start);
        Back = Digital(pad, PadAction.Back);
        LeftThumb = Digital(pad, PadAction.LeftThumb);
        RightThumb = Digital(pad, PadAction.RightThumb);
        LeftTriggerPercent = TriggerPercent(pad, PadAction.LeftTrigger);
        RightTriggerPercent = TriggerPercent(pad, PadAction.RightTrigger);
        LeftTrigger = LeftTriggerPercent >= TriggerThresholdPercent;
        RightTrigger = RightTriggerPercent >= TriggerThresholdPercent;
        LeftStickX = Axis(pad, 0);
        LeftStickY = Axis(pad, 1);
        RightStickX = Axis(pad, 2);
        RightStickY = Axis(pad, 3);

        var buttons = new List<InputTestButton>(PadActions.All.Count);
        foreach (PadAction action in PadActions.All)
        {
            buttons.Add(new InputTestButton(PadActions.DisplayName(action), IsPressed(action)));
        }

        Buttons = buttons;
    }

    /// <summary>Gets the neutral snapshot used before the first poll.</summary>
    public static InputTestSnapshot Neutral { get; } = new(HostPad.Neutral);

    /// <summary>Gets the trigger threshold used by <see cref="LeftTrigger"/> and <see cref="RightTrigger"/>.</summary>
    public int TriggerThresholdPercent { get; }

    /// <summary>Gets the labelled button badges rendered by the test panel.</summary>
    public IReadOnlyList<InputTestButton> Buttons { get; }

    /// <summary>Gets a value indicating whether A is pressed.</summary>
    public bool A { get; }

    /// <summary>Gets a value indicating whether B is pressed.</summary>
    public bool B { get; }

    /// <summary>Gets a value indicating whether X is pressed.</summary>
    public bool X { get; }

    /// <summary>Gets a value indicating whether Y is pressed.</summary>
    public bool Y { get; }

    /// <summary>Gets a value indicating whether White is pressed.</summary>
    public bool White { get; }

    /// <summary>Gets a value indicating whether Black is pressed.</summary>
    public bool Black { get; }

    /// <summary>Gets a value indicating whether D-pad up is pressed.</summary>
    public bool DpadUp { get; }

    /// <summary>Gets a value indicating whether D-pad down is pressed.</summary>
    public bool DpadDown { get; }

    /// <summary>Gets a value indicating whether D-pad left is pressed.</summary>
    public bool DpadLeft { get; }

    /// <summary>Gets a value indicating whether D-pad right is pressed.</summary>
    public bool DpadRight { get; }

    /// <summary>Gets a value indicating whether Start is pressed.</summary>
    public bool Start { get; }

    /// <summary>Gets a value indicating whether Back is pressed.</summary>
    public bool Back { get; }

    /// <summary>Gets a value indicating whether the left thumb click is pressed.</summary>
    public bool LeftThumb { get; }

    /// <summary>Gets a value indicating whether the right thumb click is pressed.</summary>
    public bool RightThumb { get; }

    /// <summary>Gets a value indicating whether the left trigger passed the threshold.</summary>
    public bool LeftTrigger { get; }

    /// <summary>Gets a value indicating whether the right trigger passed the threshold.</summary>
    public bool RightTrigger { get; }

    /// <summary>Gets the left trigger travel, 0 to 100.</summary>
    public double LeftTriggerPercent { get; }

    /// <summary>Gets the right trigger travel, 0 to 100.</summary>
    public double RightTriggerPercent { get; }

    /// <summary>Gets the left stick X axis, -1 to 1.</summary>
    public double LeftStickX { get; }

    /// <summary>Gets the left stick Y axis, -1 to 1.</summary>
    public double LeftStickY { get; }

    /// <summary>Gets the right stick X axis, -1 to 1.</summary>
    public double RightStickX { get; }

    /// <summary>Gets the right stick Y axis, -1 to 1.</summary>
    public double RightStickY { get; }

    /// <summary>Gets a readable left-stick position.</summary>
    public string LeftStickText => $"X {LeftStickX:0.00}  Y {LeftStickY:0.00}";

    /// <summary>Gets a readable right-stick position.</summary>
    public string RightStickText => $"X {RightStickX:0.00}  Y {RightStickY:0.00}";

    /// <summary>Returns true when one of the sixteen pad actions is active.</summary>
    /// <param name="action">Pad action to test.</param>
    public bool IsPressed(PadAction action)
    {
        return action switch
        {
            PadAction.A => A,
            PadAction.B => B,
            PadAction.X => X,
            PadAction.Y => Y,
            PadAction.DpadUp => DpadUp,
            PadAction.DpadDown => DpadDown,
            PadAction.DpadLeft => DpadLeft,
            PadAction.DpadRight => DpadRight,
            PadAction.Start => Start,
            PadAction.Back => Back,
            PadAction.White => White,
            PadAction.Black => Black,
            PadAction.LeftThumb => LeftThumb,
            PadAction.RightThumb => RightThumb,
            PadAction.LeftTrigger => LeftTrigger,
            PadAction.RightTrigger => RightTrigger,
            _ => false,
        };
    }

    private static bool Digital(HostPad pad, PadAction action)
    {
        return (pad.Buttons & PadActions.DigitalMask(action)) != 0;
    }

    private static bool FaceButton(HostPad pad, PadAction action)
    {
        int index = PadActions.AnalogIndex(action);
        return index >= 0 && index < pad.Analog.Length && pad.Analog[index] > FaceButtonThreshold;
    }

    private static double TriggerPercent(HostPad pad, PadAction action)
    {
        int index = PadActions.AnalogIndex(action);
        return index >= 0 && index < pad.Analog.Length ? pad.Analog[index] * 100.0 / 255.0 : 0;
    }

    private static double Axis(HostPad pad, int index)
    {
        return index < pad.Sticks.Length ? Math.Clamp(pad.Sticks[index] / 32767.0, -1, 1) : 0;
    }
}
