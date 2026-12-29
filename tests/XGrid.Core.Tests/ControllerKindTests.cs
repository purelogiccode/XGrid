using System;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the controller-kind keys, driver names and SBC wire packing.</summary>
public sealed class ControllerKindTests
{
    [Fact]
    public void NormalizePorts_FillsMissingEntriesAndRepairsUnknownValues()
    {
        string[] kinds = XemuControllerKinds.NormalizePorts(
            [XemuControllerKinds.LightGun, "unknown", null!, XemuControllerKinds.SteelBattalion]);

        Assert.Equal(
            [
                XemuControllerKinds.LightGun,
                XemuControllerKinds.Gamepad,
                XemuControllerKinds.Gamepad,
                XemuControllerKinds.SteelBattalion,
            ],
            kinds);
        Assert.Equal(XemuControllerKinds.Defaults(), XemuControllerKinds.NormalizePorts(null));
        Assert.Equal(XemuControllerKinds.Defaults(), XemuControllerKinds.NormalizePorts(["urns"]));
    }

    [Theory]
    [InlineData(XemuControllerKinds.Gamepad, "usb-xbox-gamepad")]
    [InlineData(XemuControllerKinds.ControllerS, "usb-xbox-gamepad-s")]
    [InlineData(XemuControllerKinds.SteeringWheel, "usb-xbox-wheel")]
    [InlineData(XemuControllerKinds.LightGun, "usb-xbox-lightgun")]
    [InlineData(XemuControllerKinds.SteelBattalion, "usb-xbox-steel-battalion")]
    public void DriverName_MatchesTheCoreDeviceTypes(string kind, string driver)
    {
        Assert.Equal(driver, XemuControllerKinds.DriverName(kind));
        Assert.True(XemuControllerKinds.IsValid(kind));
    }

    [Fact]
    public void IsValid_RejectsUnknownKinds()
    {
        Assert.False(XemuControllerKinds.IsValid(null));
        Assert.False(XemuControllerKinds.IsValid("arcade_stick"));
        Assert.Equal(XemuControllerKinds.Gamepad, XemuControllerKinds.Normalize(null));
    }

    [Fact]
    public void SbcPadState_PacksTheNativeLayoutIntoSevenWords()
    {
        var state = new SbcPadState
        {
            Buttons = 1ul | (1ul << 38),
            AimX = 128,
            AimY = 200,
            Rotation = -12345,
            SightX = 32767,
            SightY = -32768,
            LeftPedal = 0x1234,
            MiddlePedal = 0x5678,
            RightPedal = 0x9abc,
            Tuner = 15,
            Gear = -2,
            Flags = SbcPadState.PadAimFlag,
        };

        Span<uint> words = stackalloc uint[SbcPadState.WordCount];
        state.WriteWords(words);

        ushort rotation = unchecked((ushort)-12345);
        ushort sightX = 32767;
        ushort sightY = unchecked((ushort)-32768);

        Assert.Equal(1u, words[0]);
        Assert.Equal(0x40u | (128u << 8) | (200u << 16) | (15u << 24), words[1]);
        Assert.Equal(rotation | ((uint)sightX << 16), words[2]);
        Assert.Equal(sightY | (0xfeu << 16) | (1u << 24), words[3]);
        Assert.Equal(0x56781234u, words[4]);
        Assert.Equal(0x00009abcu, words[5]);
        Assert.Equal(0u, words[6]);

        SbcPadState decoded = SbcPadState.ReadWords(words);
        Assert.Equal(state, decoded);
    }

    [Fact]
    public void SbcPadState_NeutralIsCenteredAndInNeutralGear()
    {
        SbcPadState neutral = SbcPadState.Neutral;

        Assert.Equal(0ul, neutral.Buttons);
        Assert.Equal(128, neutral.AimX);
        Assert.Equal(128, neutral.AimY);
        Assert.Equal(-1, neutral.Gear);
        Assert.Equal(0, neutral.Tuner);
        Assert.NotEqual(default, neutral);
    }

    [Fact]
    public void SbcPadState_RejectsShortBuffers()
    {
        uint[] words = new uint[2];
        Assert.Throws<ArgumentException>(() => new SbcPadState().WriteWords(words));
        Assert.Throws<ArgumentException>(() => SbcPadState.ReadWords(words));
    }

    [Fact]
    public void LaunchSettings_ValidateRejectsUnknownOrWrongLengthControllerKinds()
    {
        var shortList = new XemuLaunchSettings
        {
            ControllerKinds = [XemuControllerKinds.LightGun],
        };
        Assert.Contains(shortList.Validate(), message => message.Contains("must list 4 ports", StringComparison.Ordinal));

        var unknown = new XemuLaunchSettings
        {
            ControllerKinds = [XemuControllerKinds.Gamepad, "arcade_stick", XemuControllerKinds.Gamepad, XemuControllerKinds.Gamepad],
        };
        Assert.Contains(unknown.Validate(), message => message.Contains("arcade_stick", StringComparison.Ordinal));

        Assert.False(XemuControllerKinds.IsValid("arcade_stick"));
    }
}
