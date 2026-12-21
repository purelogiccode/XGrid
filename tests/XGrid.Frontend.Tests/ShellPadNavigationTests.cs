using XGrid.Frontend.Avalonia.Services;
using XGrid.Input;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell controller navigation mapping: edge-triggered face buttons,
/// repeating directions, the Back+Start shell chord and report consumption.
/// </summary>
public sealed class ShellPadNavigationTests
{
    [Fact]
    public void DpadStep_RisesOnceAndRepeatsWhileHeld()
    {
        var navigation = new ShellPadNavigation();
        HostPad up = Pad(buttons: 0x0001);

        Assert.Equal(ShellPadCommand.DirectionUp, navigation.Update(up, 0));
        Assert.Equal(ShellPadCommand.None, navigation.Update(up, 100));
        Assert.Equal(ShellPadCommand.DirectionUp, navigation.Update(up, ShellPadNavigation.DirectionRepeatDelayMilliseconds));
        Assert.Equal(
            ShellPadCommand.None,
            navigation.Update(up, ShellPadNavigation.DirectionRepeatDelayMilliseconds + 10));
        Assert.Equal(
            ShellPadCommand.DirectionUp,
            navigation.Update(
                up,
                ShellPadNavigation.DirectionRepeatDelayMilliseconds
                + ShellPadNavigation.DirectionRepeatIntervalMilliseconds));

        Assert.Equal(ShellPadCommand.None, navigation.Update(HostPad.Neutral, 600));
        Assert.Equal(ShellPadCommand.DirectionUp, navigation.Update(up, 650));
    }

    [Fact]
    public void LeftStick_UsesHysteresisAndDominantAxis()
    {
        var navigation = new ShellPadNavigation();
        short press = ShellPadNavigation.StickPressThreshold;
        short release = ShellPadNavigation.StickReleaseThreshold;

        Assert.Equal(
            ShellPadCommand.DirectionRight,
            navigation.Update(Pad(sticks: [press, 0, 0, 0]), 0));
        Assert.Equal(
            ShellPadCommand.None,
            navigation.Update(Pad(sticks: [release, 0, 0, 0]), 20));
        Assert.Equal(
            ShellPadCommand.DirectionUp,
            navigation.Update(Pad(sticks: [0, press, 0, 0]), 40));
        Assert.Equal(
            ShellPadCommand.DirectionUp,
            navigation.Update(
                Pad(sticks: [0, press, 0, 0]),
                40 + ShellPadNavigation.DirectionRepeatDelayMilliseconds));
    }

    [Fact]
    public void LeftStick_ReleasesWhenDeflectionDropsBelowTheReleaseThreshold()
    {
        var navigation = new ShellPadNavigation();
        short press = ShellPadNavigation.StickPressThreshold;

        short negativePress = (short)-press;
        short negativeBelowRelease = -(ShellPadNavigation.StickReleaseThreshold - 1);
        Assert.Equal(
            ShellPadCommand.DirectionLeft,
            navigation.Update(Pad(sticks: [negativePress, 0, 0, 0]), 0));
        Assert.Equal(
            ShellPadCommand.None,
            navigation.Update(
                Pad(sticks: [negativeBelowRelease, 0, 0, 0]),
                ShellPadNavigation.DirectionRepeatDelayMilliseconds));
        Assert.Equal(
            ShellPadCommand.DirectionLeft,
            navigation.Update(Pad(sticks: [negativePress, 0, 0, 20000]), 700));
    }

    [Fact]
    public void FaceOutputs_EmitOnlyOnTheRisingEdge()
    {
        var navigation = new ShellPadNavigation();
        Assert.Equal(ShellPadCommand.Accept, navigation.Update(Press(PadAction.A), 0));
        Assert.Equal(ShellPadCommand.None, navigation.Update(Press(PadAction.A), 50));
        Assert.Equal(ShellPadCommand.None, navigation.Update(HostPad.Neutral, 100));
        Assert.Equal(ShellPadCommand.Accept, navigation.Update(Press(PadAction.A), 150));

        Assert.Equal(ShellPadCommand.Back, navigation.Update(Press(PadAction.B), 200));
        Assert.Equal(ShellPadCommand.ActionMenu, navigation.Update(Press(PadAction.Y), 250));
        Assert.Equal(ShellPadCommand.PreviousSection, navigation.Update(Press(PadAction.Black), 300));
        Assert.Equal(ShellPadCommand.NextSection, navigation.Update(Press(PadAction.White), 350));
        Assert.Equal(ShellPadCommand.TogglePause, navigation.Update(Pad(buttons: 0x0010), 400));
    }

    [Fact]
    public void BackAndStartTogether_EmitTheShellChordInsteadOfBackOrPause()
    {
        var navigation = new ShellPadNavigation();
        HostPad chord = Pad(buttons: 0x0030);
        HostPad start = Pad(buttons: 0x0010);
        HostPad back = Pad(buttons: 0x0020);

        Assert.Equal(ShellPadCommand.ShellChord, navigation.Update(chord, 0));
        Assert.True(navigation.IsChordHeld);
        Assert.Equal(ShellPadCommand.None, navigation.Update(chord, 50));
        Assert.Equal(ShellPadCommand.None, navigation.Update(start, 100));
        Assert.True(navigation.IsChordHeld);
        Assert.Equal(ShellPadCommand.None, navigation.Update(start, 150));
        Assert.True(navigation.IsChordHeld);
        Assert.Equal(ShellPadCommand.None, navigation.Update(HostPad.Neutral, 200));
        Assert.False(navigation.IsChordHeld);

        Assert.Equal(ShellPadCommand.Back, navigation.Update(back, 250));
        Assert.Equal(ShellPadCommand.None, navigation.Update(HostPad.Neutral, 300));
        Assert.Equal(ShellPadCommand.TogglePause, navigation.Update(start, 350));
        Assert.Equal(ShellPadCommand.None, navigation.Update(HostPad.Neutral, 400));
        Assert.Equal(ShellPadCommand.ShellChord, navigation.Update(chord, 450));
    }

    [Fact]
    public void MaskShellControls_ClearsOnlyShellOwnedInputsWithoutMutatingTheReport()
    {
        var analog = new byte[]
        {
            255,
            255,
            200,
            255,
            255,
            255,
            180,
            190,
        };
        var sticks = new short[] { 20000, -20000, 1234, 5678 };
        var pad = new HostPad(
            0x0001 | 0x0010 | 0x0020 | 0x0040 | 0x0080,
            analog,
            sticks);

        HostPad masked = ShellPadNavigation.MaskShellControls(pad);

        Assert.Equal(0x00C0, masked.Buttons);
        Assert.Equal(0, masked.Analog[0]);
        Assert.Equal(0, masked.Analog[1]);
        Assert.Equal(0, masked.Analog[3]);
        Assert.Equal(0, masked.Analog[4]);
        Assert.Equal(0, masked.Analog[5]);
        Assert.Equal(200, masked.Analog[2]);
        Assert.Equal(180, masked.Analog[6]);
        Assert.Equal(190, masked.Analog[7]);
        Assert.Equal(0, masked.Sticks[0]);
        Assert.Equal(0, masked.Sticks[1]);
        Assert.Equal(1234, masked.Sticks[2]);
        Assert.Equal(5678, masked.Sticks[3]);
        Assert.Equal(255, analog[0]);
        Assert.Equal(20000, sticks[0]);

        HostPad chord = ShellPadNavigation.MaskChord(pad);
        Assert.Equal(
            (ushort)(pad.Buttons & ~(0x0010 | 0x0020)),
            chord.Buttons);
    }

    [Fact]
    public void HasShellControl_IgnoresUnrelatedGameInput()
    {
        Assert.False(ShellPadNavigation.HasShellControl(HostPad.Neutral));

        var unrelated = new HostPad(
            0x0040,
            new byte[] { 0, 0, 200, 0, 0, 0, 180, 190 },
            new short[] { 0, 0, 12000, 8000 });
        Assert.False(ShellPadNavigation.HasShellControl(unrelated));
        HostPad unchanged = ShellPadNavigation.MaskShellControls(unrelated);
        Assert.Equal(unrelated.Buttons, unchanged.Buttons);
        Assert.Same(unrelated.Analog, unchanged.Analog);
        Assert.Same(unrelated.Sticks, unchanged.Sticks);

        Assert.True(ShellPadNavigation.HasShellControl(Pad(buttons: 0x0001)));
        Assert.True(ShellPadNavigation.HasShellControl(Press(PadAction.A)));
        Assert.True(ShellPadNavigation.HasShellControl(Pad(sticks: [15000, 0, 0, 0])));
    }

    [Fact]
    public void Reset_DropsHeldStateAndRearmsTheChord()
    {
        var navigation = new ShellPadNavigation();
        HostPad up = Pad(buttons: 0x0001);
        HostPad chord = Pad(buttons: 0x0030);

        Assert.Equal(ShellPadCommand.DirectionUp, navigation.Update(up, 0));
        Assert.Equal(ShellPadCommand.ShellChord, navigation.Update(chord, 20));
        navigation.Reset();

        Assert.False(navigation.IsChordHeld);
        Assert.Equal(ShellPadCommand.ShellChord, navigation.Update(chord, 40));
        navigation.Reset();
        Assert.Equal(ShellPadCommand.DirectionUp, navigation.Update(up, 60));
    }

    private static HostPad Pad(ushort buttons = 0, short[]? sticks = null)
    {
        return new HostPad(buttons, new byte[HostPad.AnalogCount], sticks ?? new short[HostPad.StickCount]);
    }

    private static HostPad Press(PadAction action)
    {
        var analog = new byte[HostPad.AnalogCount];
        analog[PadActions.AnalogIndex(action)] = 255;
        return new HostPad(0, analog, new short[HostPad.StickCount]);
    }
}
