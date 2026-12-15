using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the tray menu state and close/minimize-to-tray lifecycle decisions.</summary>
public sealed class TrayPolicyTests
{
    [Fact]
    public void MenuState_TracksStoppedRunningAndPausedStates()
    {
        TrayMenuState stopped = TrayMenuState.From(running: false, paused: false);
        Assert.Equal("Pause", stopped.PauseLabel);
        Assert.False(stopped.CanPause);
        Assert.False(stopped.CanPowerOff);
        Assert.Contains("Ready", stopped.Tooltip, System.StringComparison.Ordinal);

        TrayMenuState running = TrayMenuState.From(running: true, paused: false);
        Assert.Equal("Pause", running.PauseLabel);
        Assert.True(running.CanPause);
        Assert.True(running.CanPowerOff);

        TrayMenuState paused = TrayMenuState.From(running: true, paused: true);
        Assert.Equal("Resume", paused.PauseLabel);
        Assert.True(paused.CanPause);
        Assert.True(paused.CanPowerOff);
    }

    [Fact]
    public void CloseDecision_HidesOnlyWhenTrayAndCloseToTrayAreActive()
    {
        var settings = new EmulatorSettings { EnableTrayIcon = true, CloseToTray = true };

        Assert.Equal(
            TrayCloseDecision.HideToTray,
            TrayPolicy.DecideClose(settings, trayActive: true, forceQuit: false));
        Assert.Equal(
            TrayCloseDecision.CloseApplication,
            TrayPolicy.DecideClose(settings, trayActive: true, forceQuit: true));
        Assert.Equal(
            TrayCloseDecision.CloseApplication,
            TrayPolicy.DecideClose(settings, trayActive: false, forceQuit: false));

        settings.CloseToTray = false;
        Assert.Equal(
            TrayCloseDecision.CloseApplication,
            TrayPolicy.DecideClose(settings, trayActive: true, forceQuit: false));
    }

    [Fact]
    public void MinimizeDecision_RequiresTrayAndMinimizeToTray()
    {
        var settings = new EmulatorSettings { EnableTrayIcon = true, MinimizeToTray = true };

        Assert.True(TrayPolicy.ShouldHideOnMinimize(settings, trayActive: true));
        Assert.False(TrayPolicy.ShouldHideOnMinimize(settings, trayActive: false));
        settings.MinimizeToTray = false;
        Assert.False(TrayPolicy.ShouldHideOnMinimize(settings, trayActive: true));
    }

    [Fact]
    public void Controller_DisabledInSettings_IsInactiveAndSafeWithoutADesktop()
    {
        using var controller = new TrayIconController(
            static () => { },
            static () => { },
            static () => { },
            static () => { });
        var settings = new EmulatorSettings { EnableTrayIcon = false };

        Assert.False(controller.Apply(settings, running: true, paused: false));
        Assert.False(controller.IsActive);
        controller.Update(running: true, paused: true);
    }
}
