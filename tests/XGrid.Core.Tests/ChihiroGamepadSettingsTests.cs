using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the Chihiro cabinet gamepad mapping rules.</summary>
public sealed class ChihiroGamepadSettingsTests
{
    [Fact]
    public void DefaultsKeepTheCurrentCabinetLayout()
    {
        var settings = new ChihiroGamepadSettings();

        Assert.Equal(ChihiroGamepadSettings.BindingStart, settings.Start);
        Assert.Equal(ChihiroGamepadSettings.BindingLeftStick, settings.Service);
        Assert.Equal(ChihiroGamepadSettings.BindingBack, settings.Coin);
        Assert.Equal(ChihiroGamepadSettings.BindingRightStick, settings.Test);
        Assert.Equal(ChihiroGamepadSettings.BindingRightTrigger, settings.Trigger);
        Assert.Equal(ChihiroGamepadSettings.BindingA, settings.Body);
        Assert.Equal(ChihiroGamepadSettings.BindingB, settings.Change);
        Assert.Equal(ChihiroGamepadSettings.BindingLeftTrigger, settings.Reload);
        Assert.Equal(0, settings.DeadZonePercent);
        Assert.Equal(12, settings.AimDeadZonePercent);
        Assert.Equal(25, settings.TriggerThresholdPercent);
    }

    [Fact]
    public void NormalizeClampsPlayersDeadZoneAndThreshold()
    {
        var settings = new ChihiroGamepadSettings
        {
            Player1 = -3,
            Player2 = 8,
            DeadZonePercent = 90,
            AimDeadZonePercent = -8,
            TriggerThresholdPercent = -5,
            Start = 16,
            Body = 1000,
            Trigger = ChihiroGamepadSettings.BindingLeftTrigger,
        };

        settings.Normalize();

        Assert.Equal(0, settings.Player1);
        Assert.Equal(4, settings.Player2);
        Assert.Equal(50, settings.DeadZonePercent);
        Assert.Equal(0, settings.AimDeadZonePercent);
        Assert.Equal(0, settings.TriggerThresholdPercent);
        Assert.Equal(ChihiroGamepadSettings.BindingNone, settings.Start);
        Assert.Equal(ChihiroGamepadSettings.BindingNone, settings.Body);
        Assert.Equal(ChihiroGamepadSettings.BindingLeftTrigger, settings.Trigger);
    }
}
