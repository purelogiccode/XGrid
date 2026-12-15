using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>What closing the shell window should do.</summary>
public enum TrayCloseDecision
{
    /// <summary>Stop the session and close the application.</summary>
    CloseApplication,

    /// <summary>Cancel the close and hide the shell to the tray.</summary>
    HideToTray,
}

/// <summary>The labels and enabled state of the tray menu for one shell state.</summary>
/// <param name="Tooltip">Tray icon tooltip.</param>
/// <param name="PauseLabel">Pause or resume menu label.</param>
/// <param name="CanPause">True when the console can be paused or resumed.</param>
/// <param name="CanPowerOff">True when a console session is running.</param>
public readonly record struct TrayMenuState(
    string Tooltip,
    string PauseLabel,
    bool CanPause,
    bool CanPowerOff)
{
    /// <summary>Builds the menu state for the current session state.</summary>
    /// <param name="running">True while a console session is active.</param>
    /// <param name="paused">True while the console is paused.</param>
    /// <returns>The tray menu labels and flags.</returns>
    public static TrayMenuState From(bool running, bool paused)
    {
        if (!running)
        {
            return new TrayMenuState("XGrid - Ready", "Pause", false, false);
        }

        return paused
            ? new TrayMenuState("XGrid - Paused", "Resume", true, true)
            : new TrayMenuState("XGrid - Running", "Pause", true, true);
    }
}

/// <summary>Decision helpers for the optional tray icon and close/minimize behavior.</summary>
public static class TrayPolicy
{
    /// <summary>Returns true when the tray icon should be present.</summary>
    /// <param name="settings">Current settings.</param>
    /// <returns>True when the tray icon is enabled.</returns>
    public static bool IsActive(EmulatorSettings settings)
    {
        return settings.EnableTrayIcon;
    }

    /// <summary>Decides whether a close request hides the shell instead of exiting.</summary>
    /// <param name="settings">Current settings.</param>
    /// <param name="trayActive">True when the tray icon host is active.</param>
    /// <param name="forceQuit">True when the user chose Quit or the app is shutting down.</param>
    /// <returns>The close decision.</returns>
    public static TrayCloseDecision DecideClose(EmulatorSettings settings, bool trayActive, bool forceQuit)
    {
        return trayActive && settings.CloseToTray && !forceQuit
            ? TrayCloseDecision.HideToTray
            : TrayCloseDecision.CloseApplication;
    }

    /// <summary>Returns true when minimizing should hide the shell to the tray.</summary>
    /// <param name="settings">Current settings.</param>
    /// <param name="trayActive">True when the tray icon host is active.</param>
    /// <returns>True when the window should hide instead of sitting on the taskbar.</returns>
    public static bool ShouldHideOnMinimize(EmulatorSettings settings, bool trayActive)
    {
        return trayActive && settings.MinimizeToTray;
    }
}
