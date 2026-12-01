using System;
using System.Collections.Generic;
using Xunit;

namespace XGrid.Input.Tests;

/// <summary>
/// Pins the SDL-to-Xbox-report adapter: button order, trigger scaling and the
/// SDL-to-XInput Y-axis sign flip. The mapping is pure, so it runs without a
/// controller or the SDL runtime.
/// </summary>
public sealed class SdlPadMappingTests
{
    [Fact]
    public void NeutralInput_MapsToNeutralReport()
    {
        HostPad pad = SdlPadMapping.Map(SdlPadButton.None, 0, 0, 0, 0, 0, 0);

        Assert.True(pad.IsNeutral);
        Assert.Equal(0, pad.Buttons);
        Assert.All(pad.Analog, value => Assert.Equal(0, value));
        Assert.All(pad.Sticks, value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(SdlPadButton.DpadUp, XInputPadMapping.DpadUp)]
    [InlineData(SdlPadButton.DpadDown, XInputPadMapping.DpadDown)]
    [InlineData(SdlPadButton.DpadLeft, XInputPadMapping.DpadLeft)]
    [InlineData(SdlPadButton.DpadRight, XInputPadMapping.DpadRight)]
    [InlineData(SdlPadButton.Start, XInputPadMapping.Start)]
    [InlineData(SdlPadButton.Back, XInputPadMapping.Back)]
    [InlineData(SdlPadButton.LeftStick, XInputPadMapping.LeftThumb)]
    [InlineData(SdlPadButton.RightStick, XInputPadMapping.RightThumb)]
    public void DigitalButtons_PassThroughUnchanged(SdlPadButton button, ushort expected)
    {
        HostPad pad = SdlPadMapping.Map(button, 0, 0, 0, 0, 0, 0);

        Assert.Equal(expected, pad.Buttons);
        Assert.DoesNotContain(true, Array.ConvertAll(pad.Analog, value => value != 0));
    }

    [Theory]
    [InlineData(SdlPadButton.South, 0)]
    [InlineData(SdlPadButton.East, 1)]
    [InlineData(SdlPadButton.West, 2)]
    [InlineData(SdlPadButton.North, 3)]
    [InlineData(SdlPadButton.LeftShoulder, 4)]
    [InlineData(SdlPadButton.RightShoulder, 5)]
    public void FaceAndShoulderButtons_MapToAnalogBytes(SdlPadButton button, int expectedIndex)
    {
        HostPad pad = SdlPadMapping.Map(button, 0, 0, 0, 0, 0, 0);

        Assert.Equal(0, pad.Buttons);
        for (int i = 0; i < pad.Analog.Length; i++)
        {
            Assert.Equal(i == expectedIndex ? (byte)0xFF : (byte)0, pad.Analog[i]);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    [InlineData(16_384, 128)]
    [InlineData(32_767, 255)]
    public void Triggers_ScaleFromSdlToTheReportByte(short axis, byte expected)
    {
        Assert.Equal(expected, SdlPadMapping.ScaleTrigger(axis));
    }

    [Fact]
    public void Triggers_ReachTheAnalogBytes()
    {
        HostPad pad = SdlPadMapping.Map(SdlPadButton.None, 0, 0, 0, 0, 32_767, 32_767);

        Assert.Equal(255, pad.Analog[6]);
        Assert.Equal(255, pad.Analog[7]);
    }

    [Fact]
    public void StickYAxes_AreInvertedFromSdlToTheReport()
    {
        var options = new GamepadMappingOptions
        {
            LeftDeadZonePercent = 0,
            RightDeadZonePercent = 0,
        };

        HostPad pad = SdlPadMapping.Map(
            SdlPadButton.None,
            0,
            32_767,
            0,
            -32_768,
            0,
            0,
            options);

        Assert.Equal(-32_767, pad.Sticks[1]);
        Assert.Equal(32_767, pad.Sticks[3]);
    }

    [Fact]
    public void StickInversionOption_FlipsTheNormalizedAxisAgain()
    {
        var options = new GamepadMappingOptions
        {
            LeftDeadZonePercent = 0,
            RightDeadZonePercent = 0,
            InvertLeftY = true,
        };

        HostPad pad = SdlPadMapping.Map(SdlPadButton.None, 0, 32_767, 0, 0, 0, 0, options);

        Assert.Equal(32_767, pad.Sticks[1]);
    }

    [Fact]
    public void UserBindings_ApplyToSdlButtons()
    {
        var bindings = new Dictionary<PadAction, GamepadSource>(GamepadMappingOptions.DefaultBindings)
        {
            [PadAction.A] = GamepadSource.B,
            [PadAction.B] = GamepadSource.A,
        };
        var options = new GamepadMappingOptions { Bindings = bindings };

        HostPad pad = SdlPadMapping.Map(SdlPadButton.South, 0, 0, 0, 0, 0, 0, options);

        Assert.Equal(0, pad.Analog[0]);
        Assert.Equal(0xFF, pad.Analog[1]);
    }

    [Fact]
    public void DeadZone_AppliesAfterTheSdlSignFlip()
    {
        HostPad pad = SdlPadMapping.Map(SdlPadButton.None, 1_000, 0, 0, 0, 0, 0);

        Assert.Equal(0, pad.Sticks[0]);
    }
}
