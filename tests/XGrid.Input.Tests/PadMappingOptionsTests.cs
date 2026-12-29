using System.Collections.Generic;
using Xunit;

namespace XGrid.Input.Tests;

/// <summary>
/// Pins the user-configurable part of the gamepad translation: action
/// rebinding, dead zones, trigger threshold, Y inversion and stick swapping.
/// </summary>
public sealed class PadMappingOptionsTests
{
    [Fact]
    public void DefaultBindings_KeepTheIdentityLayoutAndShouldersAsBlackWhite()
    {
        Assert.Equal(GamepadSource.A, GamepadMappingOptions.DefaultBindings[PadAction.A]);
        Assert.Equal(GamepadSource.RightShoulder, GamepadMappingOptions.DefaultBindings[PadAction.White]);
        Assert.Equal(GamepadSource.LeftShoulder, GamepadMappingOptions.DefaultBindings[PadAction.Black]);
        Assert.Equal(GamepadSource.LeftTrigger, GamepadMappingOptions.DefaultBindings[PadAction.LeftTrigger]);
    }

    [Fact]
    public void CustomBinding_CanDriveAFaceButtonFromATrigger()
    {
        var options = new GamepadMappingOptions
        {
            Bindings = new Dictionary<PadAction, GamepadSource>
            {
                [PadAction.A] = GamepadSource.RightTrigger,
            },
        };

        HostPad pad = XInputPadMapping.Map(0, 0, 200, 0, 0, 0, 0, options);

        Assert.Equal(200, pad.Analog[0]);
    }

    [Fact]
    public void CustomBinding_CanDriveADigitalButtonFromAFaceButton()
    {
        var options = new GamepadMappingOptions
        {
            Bindings = new Dictionary<PadAction, GamepadSource>
            {
                [PadAction.DpadUp] = GamepadSource.A,
            },
        };

        HostPad pad = XInputPadMapping.Map(XInputPadMapping.ButtonA, 0, 0, 0, 0, 0, 0, options);

        Assert.Equal(XInputPadMapping.DpadUp, pad.Buttons);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(127, 127)]
    [InlineData(128, 128)]
    [InlineData(255, 255)]
    public void TriggerThresholdPercent_IsApplied(byte raw, byte expected)
    {
        var options = new GamepadMappingOptions { TriggerThresholdPercent = 50 };

        HostPad pad = XInputPadMapping.Map(0, raw, raw, 0, 0, 0, 0, options);

        Assert.Equal(expected, pad.Analog[6]);
        Assert.Equal(expected, pad.Analog[7]);
    }

    [Fact]
    public void InvertLeftY_FlipsOnlyTheLeftStick()
    {
        var options = new GamepadMappingOptions { InvertLeftY = true };

        HostPad pad = XInputPadMapping.Map(0, 0, 0, 10000, 20000, 30000, 32000, options);

        Assert.Equal(10000, pad.Sticks[0]);
        Assert.Equal(-20000, pad.Sticks[1]);
        Assert.Equal(30000, pad.Sticks[2]);
        Assert.Equal(32000, pad.Sticks[3]);
    }

    [Fact]
    public void SwapSticks_SwapsBothAxes()
    {
        var options = new GamepadMappingOptions { SwapSticks = true };

        HostPad pad = XInputPadMapping.Map(0, 0, 0, 10000, 20000, 30000, 32000, options);

        Assert.Equal(30000, pad.Sticks[0]);
        Assert.Equal(32000, pad.Sticks[1]);
        Assert.Equal(10000, pad.Sticks[2]);
        Assert.Equal(20000, pad.Sticks[3]);
    }

    [Fact]
    public void SwapFaceButtons_SwapsAbAndXyBeforeBindings()
    {
        var options = new GamepadMappingOptions { SwapFaceButtons = true };

        HostPad a = XInputPadMapping.Map(XInputPadMapping.ButtonA, 0, 0, 0, 0, 0, 0, options);
        HostPad b = XInputPadMapping.Map(XInputPadMapping.ButtonB, 0, 0, 0, 0, 0, 0, options);
        HostPad x = XInputPadMapping.Map(XInputPadMapping.ButtonX, 0, 0, 0, 0, 0, 0, options);
        HostPad y = XInputPadMapping.Map(XInputPadMapping.ButtonY, 0, 0, 0, 0, 0, 0, options);

        Assert.Equal(0, a.Analog[0]);
        Assert.Equal(0xFF, a.Analog[1]);
        Assert.Equal(0xFF, b.Analog[0]);
        Assert.Equal(0, b.Analog[1]);
        Assert.Equal(0, x.Analog[2]);
        Assert.Equal(0xFF, x.Analog[3]);
        Assert.Equal(0xFF, y.Analog[2]);
        Assert.Equal(0, y.Analog[3]);
    }

    [Fact]
    public void SquareGate_StretchesADiagonalToFullOnBothAxes()
    {
        var round = new GamepadMappingOptions { LeftDeadZonePercent = 0, RightDeadZonePercent = 0 };
        var square = new GamepadMappingOptions
        {
            LeftDeadZonePercent = 0,
            RightDeadZonePercent = 0,
            LeftStickSquare = true,
        };

        HostPad roundPad = XInputPadMapping.Map(0, 0, 0, 23170, 23170, 0, 0, round);
        HostPad squarePad = XInputPadMapping.Map(0, 0, 0, 23170, 23170, 0, 0, square);
        HostPad halfSquare = XInputPadMapping.Map(0, 0, 0, 16384, 16384, 0, 0, square);
        HostPad axis = XInputPadMapping.Map(0, 0, 0, 20000, 0, 0, 0, square);

        Assert.Equal(23170, roundPad.Sticks[0]);
        Assert.Equal(23170, roundPad.Sticks[1]);
        Assert.Equal(32767, squarePad.Sticks[0]);
        Assert.Equal(32767, squarePad.Sticks[1]);
        Assert.InRange(halfSquare.Sticks[0], 23160, 23180);
        Assert.InRange(halfSquare.Sticks[1], 23160, 23180);
        Assert.Equal(20000, axis.Sticks[0]);
        Assert.Equal(0, axis.Sticks[1]);
    }

    [Fact]
    public void SquareGate_StillAppliesTheRadialDeadZone()
    {
        var options = new GamepadMappingOptions { LeftStickSquare = true };

        HostPad inside = XInputPadMapping.Map(0, 0, 0, 5000, 5000, 0, 0, options);

        Assert.Equal(0, inside.Sticks[0]);
        Assert.Equal(0, inside.Sticks[1]);
    }

    [Fact]
    public void ZeroDeadZone_PassesSmallAxes()
    {
        var options = new GamepadMappingOptions { LeftDeadZonePercent = 0, RightDeadZonePercent = 0 };

        HostPad pad = XInputPadMapping.Map(0, 0, 0, 1, 1, 1, 1, options);

        Assert.Equal(1, pad.Sticks[0]);
        Assert.Equal(1, pad.Sticks[1]);
        Assert.Equal(1, pad.Sticks[2]);
        Assert.Equal(1, pad.Sticks[3]);
    }

    [Fact]
    public void PadStateBuilder_MapsDigitalAndAnalogActions()
    {
        var values = new Dictionary<PadAction, byte>
        {
            [PadAction.A] = 200,
            [PadAction.B] = 100,
            [PadAction.DpadLeft] = 255,
            [PadAction.Start] = 0,
        };

        HostPad pad = PadStateBuilder.Build(values, [100, -100, 0, 0]);

        Assert.Equal(200, pad.Analog[0]);
        Assert.Equal(100, pad.Analog[1]);
        Assert.Equal(XInputPadMapping.DpadLeft, pad.Buttons);
        Assert.Equal(0, pad.Buttons & XInputPadMapping.Start);
        Assert.Equal(100, pad.Sticks[0]);
        Assert.Equal(-100, pad.Sticks[1]);
    }
}

