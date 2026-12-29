using Avalonia.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Input;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Steel Battalion default gamepad/keyboard translation.</summary>
public sealed class SteelBattalionInputTests
{
    private static HostPad Pad(
        byte a = 0,
        byte b = 0,
        byte x = 0,
        byte y = 0,
        byte black = 0,
        byte white = 0,
        byte lt = 0,
        byte rt = 0,
        ushort buttons = 0,
        short lx = 0,
        short ly = 0,
        short rx = 0,
        short ry = 0)
    {
        return new HostPad(buttons, [a, b, x, y, black, white, lt, rt], [lx, ly, rx, ry]);
    }

    private static bool Has(SbcPadState state, SteelBattalionButton button)
    {
        return (state.Buttons & (1ul << (int)button)) != 0;
    }

    [Fact]
    public void DefaultLayout_DoesNotUseReservedShellKeys()
    {
        foreach (Key key in SteelBattalionInputState.KeyboardDefaults.Keys)
        {
            Assert.False(KeyboardKeys.IsReserved(key), $"reserved key {key} is bound for Steel Battalion");
        }
    }

    [Fact]
    public void GamepadButtonsMapToTheMainControls()
    {
        var mapper = new SteelBattalionInputState();
        SbcPadState state = mapper.Update(
            Pad(
                a: 255,
                b: 255,
                x: 255,
                y: 255,
                lt: 128,
                rt: 255,
                buttons: 0x0010 | 0x0040 | 0x0020 | 0x0080,
                lx: 16384,
                ly: 0,
                rx: 16384,
                ry: -8192),
            null);

        Assert.True(Has(state, SteelBattalionButton.MainWeapon));
        Assert.True(Has(state, SteelBattalionButton.SubWeapon));
        Assert.True(Has(state, SteelBattalionButton.LockOn));
        Assert.True(Has(state, SteelBattalionButton.SightChange));
        Assert.True(Has(state, SteelBattalionButton.Start));
        Assert.True(Has(state, SteelBattalionButton.CockpitHatch));
        Assert.True(Has(state, SteelBattalionButton.Ignition));
        Assert.Equal(65535, state.LeftPedal); // left stick click = slide
        Assert.Equal(128 * 257, state.MiddlePedal);
        Assert.Equal(255 * 257, state.RightPedal);
        Assert.Equal(16384, state.Rotation);
        Assert.True(state.AimX > 128);
        Assert.True(state.AimY > 128);
        Assert.True((state.Flags & SbcPadState.PadAimFlag) != 0);
    }

    [Fact]
    public void LatchingControls_FlipOnPressAndStaySetAfterRelease()
    {
        var mapper = new SteelBattalionInputState();
        SbcPadState pressed = mapper.Update(Pad(buttons: 0x0020), null);

        Assert.True(Has(pressed, SteelBattalionButton.CockpitHatch));

        SbcPadState released = mapper.Update(Pad(), null);
        Assert.True(Has(released, SteelBattalionButton.CockpitHatch));

        SbcPadState secondPress = mapper.Update(Pad(buttons: 0x0020), null);
        Assert.False(Has(secondPress, SteelBattalionButton.CockpitHatch));
    }

    [Fact]
    public void KeyboardMapDrivesSystemsAxesAndLatches()
    {
        var mapper = new SteelBattalionInputState();

        SbcPadState enter = mapper.Update(Pad(), [Key.Enter]);
        Assert.True(Has(enter, SteelBattalionButton.Start));
        Assert.False(Has(mapper.Update(Pad(), []), SteelBattalionButton.Start));

        SbcPadState hatch = mapper.Update(Pad(), [Key.H]);
        Assert.True(Has(hatch, SteelBattalionButton.CockpitHatch));
        Assert.True(Has(mapper.Update(Pad(), []), SteelBattalionButton.CockpitHatch));

        SbcPadState filter = mapper.Update(Pad(), [Key.D6]);
        Assert.True(Has(filter, SteelBattalionButton.ToggleFilterControl));
        Assert.True(Has(mapper.Update(Pad(), []), SteelBattalionButton.ToggleFilterControl));
        mapper.Update(Pad(), [Key.D6]);
        Assert.False(Has(mapper.Update(Pad(), []), SteelBattalionButton.ToggleFilterControl));

        SbcPadState axes = mapper.Update(
            Pad(),
            [Key.A, Key.Up, Key.Right, Key.LeftShift, Key.S, Key.W]);
        Assert.Equal(-32767, axes.Rotation);
        Assert.Equal(-32767, axes.SightY);
        Assert.Equal(32767, axes.SightX);
        Assert.Equal(65535, axes.LeftPedal);
        Assert.Equal(65535, axes.MiddlePedal);
        Assert.Equal(65535, axes.RightPedal);
    }

    [Fact]
    public void GearAndTunerStepOnPressEdges()
    {
        var mapper = new SteelBattalionInputState();
        Assert.Equal(-1, mapper.Gear);
        Assert.Equal(0, mapper.Tuner);

        mapper.Update(Pad(), [Key.R]);
        Assert.Equal(1, mapper.Gear);
        mapper.Update(Pad(), []);
        mapper.Update(Pad(), [Key.R]);
        Assert.Equal(2, mapper.Gear);
        mapper.Update(Pad(), []);
        mapper.Update(Pad(), [Key.F]);
        Assert.Equal(1, mapper.Gear);
        mapper.Update(Pad(), []);
        mapper.Update(Pad(), [Key.F]);
        Assert.Equal(-1, mapper.Gear);
        mapper.Update(Pad(), []);
        mapper.Update(Pad(), [Key.F]);
        Assert.Equal(-2, mapper.Gear);

        mapper.Update(Pad(), [Key.Insert]);
        Assert.Equal(15, mapper.Tuner);
        mapper.Update(Pad(), []);
        mapper.Update(Pad(), [Key.Home]);
        Assert.Equal(0, mapper.Tuner);
    }

    [Fact]
    public void Reset_ClearsLatchesGearAndTuner()
    {
        var mapper = new SteelBattalionInputState();
        mapper.Update(Pad(), [Key.H, Key.R, Key.D6, Key.Home]);

        mapper.Reset();
        SbcPadState state = mapper.Update(Pad(), []);

        Assert.Equal(0ul, state.Buttons);
        Assert.Equal(-1, state.Gear);
        Assert.Equal(0, state.Tuner);
        Assert.Equal(128, state.AimX);
        Assert.Equal(128, state.AimY);
        Assert.Equal(0, state.Flags);
    }
}
