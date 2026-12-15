using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Owns the optional native tray icon and its native menu. The controller only
/// exposes Show, Pause/Resume, Power off and Quit; it never touches the console
/// picture or the core directly, it invokes shell callbacks on the UI thread.
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly Action _show;
    private readonly Action _togglePause;
    private readonly Action _powerOff;
    private readonly Action _quit;
    private TrayIcons? _icons;
    private TrayIcon? _icon;
    private NativeMenuItem? _pauseItem;
    private NativeMenuItem? _powerItem;

    /// <summary>Creates the controller with shell callbacks.</summary>
    /// <param name="show">Restore and focus the shell window.</param>
    /// <param name="togglePause">Pause or resume the console.</param>
    /// <param name="powerOff">Stop the running console.</param>
    /// <param name="quit">Exit XGrid completely.</param>
    public TrayIconController(Action show, Action togglePause, Action powerOff, Action quit)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(togglePause);
        ArgumentNullException.ThrowIfNull(powerOff);
        ArgumentNullException.ThrowIfNull(quit);
        _show = show;
        _togglePause = togglePause;
        _powerOff = powerOff;
        _quit = quit;
    }

    /// <summary>Gets a value indicating whether the tray icon is currently installed.</summary>
    public bool IsActive => _icon is not null;

    /// <summary>
    /// Creates or removes the tray icon to match the settings and updates its
    /// menu state. Safe to call repeatedly and when no desktop lifetime exists.
    /// </summary>
    /// <param name="settings">Current shell settings.</param>
    /// <param name="running">True while a console session is active.</param>
    /// <param name="paused">True while the console is paused.</param>
    /// <returns>True when the tray icon is active afterwards.</returns>
    public bool Apply(EmulatorSettings settings, bool running, bool paused)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool wanted = TrayPolicy.IsActive(settings);
        if (!wanted)
        {
            Remove();
            return false;
        }

        if (_icon is null && !Create())
        {
            return false;
        }

        Update(running, paused);
        return _icon is not null;
    }

    /// <summary>Updates the pause/power labels and enabled state.</summary>
    /// <param name="running">True while a console session is active.</param>
    /// <param name="paused">True while the console is paused.</param>
    public void Update(bool running, bool paused)
    {
        TrayMenuState state = TrayMenuState.From(running, paused);
        if (_icon is not null)
        {
            _icon.ToolTipText = state.Tooltip;
        }

        if (_pauseItem is not null)
        {
            _pauseItem.Header = state.PauseLabel;
            _pauseItem.IsEnabled = state.CanPause;
        }

        if (_powerItem is not null)
        {
            _powerItem.IsEnabled = state.CanPowerOff;
        }
    }

    /// <summary>Removes the tray icon and releases its native resources.</summary>
    public void Dispose()
    {
        Remove();
    }

    private bool Create()
    {
        Application? application = Application.Current;
        if (application is null)
        {
            return false;
        }

        try
        {
            _pauseItem = new NativeMenuItem("Pause") { Command = new RelayCommand(_togglePause) };
            _powerItem = new NativeMenuItem("Power off") { Command = new RelayCommand(_powerOff) };
            var showItem = new NativeMenuItem("Show XGrid") { Command = new RelayCommand(_show) };
            var quitItem = new NativeMenuItem("Quit") { Command = new RelayCommand(_quit) };
            var menu = new NativeMenu();
            menu.Add(showItem);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(_pauseItem);
            menu.Add(_powerItem);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(quitItem);

            using Stream iconStream = AssetLoader.Open(new Uri("avares://XGrid/Assets/xgrid-icon.png"));
            var icon = new TrayIcon
            {
                ToolTipText = "XGrid",
                Menu = menu,
                Icon = new WindowIcon(iconStream),
            };
            icon.Clicked += OnIconClicked;
            var icons = new TrayIcons { icon };
            TrayIcon.SetIcons(application, icons);
            _icons = icons;
            _icon = icon;
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or NotSupportedException
                                              or ArgumentException
                                              or IOException)
        {
            Serilog.Log.Debug(exception, "The tray icon could not be created on this desktop");
            Remove();
            return false;
        }
    }

    private void OnIconClicked(object? sender, EventArgs e)
    {
        _show();
    }

    private void Remove()
    {
        if (_icon is not null)
        {
            _icon.Clicked -= OnIconClicked;
            _icon = null;
        }

        if (_icons is not null)
        {
            if (Application.Current is { } application)
            {
                try
                {
                    TrayIcon.SetIcons(application, new TrayIcons());
                }
                catch (InvalidOperationException)
                {
                    // The desktop lifetime may already be tearing down.
                }
            }

            _icons = null;
        }

        _pauseItem = null;
        _powerItem = null;
    }
}
