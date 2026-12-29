using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Main shell window; maps keyboard input to the emulated Xbox pad.</summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A Window's lifetime is the process's; timers are stopped in the Closed handler, the only point Avalonia offers.")]
public partial class MainWindow : Window
{
    private readonly HashSet<Key> _pressed = [];
    private readonly ShellPadNavigation _shellPadNavigation = new();
    private readonly Func<HostPad, HostPad> _primaryPadFilter;
    private ShellPadCommand _pendingShellPadCommands;
    private Window? _pendingPadDialog;
    private bool _fastForwardKeyDown;
    private Key _fastForwardKey = Key.None;
    private DispatcherTimer? _padTimer;
    private WindowState _restoreState = WindowState.Normal;

    /// <summary>Creates the window and installs global key handlers and the controller poll.</summary>
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Bubble);
        // Space is the playback shortcut, not a button activation, while a
        // game runs. Tunnel so a focused toolbar button cannot swallow it.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        Closed += OnClosed;
        DataContextChanged += OnDataContextChanged;
        PropertyChanged += OnWindowPropertyChanged;

        // ~60 Hz: XInputGetState is a cheap driver query and the emulation thread
        // only consumes the result once per batch.
        _primaryPadFilter = FilterPrimaryPad;
        _padTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, OnPadTimer);
        _padTimer.Start();
    }

    private MainWindowViewModel? _subscribedViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel.EscapeRequested -= OnEscapeRequested;
        }

        _subscribedViewModel = DataContext as MainWindowViewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            _subscribedViewModel.EscapeRequested += OnEscapeRequested;
            ApplyUiScale();
            ApplyShortcutGestures();
            _subscribedViewModel.SyncFrontendWindow();
            _subscribedViewModel.SetShellFocused(IsActive);
            _subscribedViewModel.SetShellMinimized(WindowState == WindowState.Minimized);
        }
    }

    /// <summary>
    /// Runs the shell Esc sequence when the core's game window reports an Esc
    /// press, so the sequence works from either window.
    /// </summary>
    private void OnEscapeRequested(object? sender, EventArgs e)
    {
        HandleEscape();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(MainWindowViewModel.IsRunning), StringComparison.Ordinal)
            && _subscribedViewModel is { IsRunning: false }
            && WindowState == WindowState.FullScreen)
        {
            // Closing a game always returns to the windowed game list; a
            // fullscreen library with no game would strand the shell chrome.
            ToggleFullscreen();
        }

        if (string.Equals(e.PropertyName, nameof(MainWindowViewModel.IsRunning), StringComparison.Ordinal)
            && _subscribedViewModel is { IsRunning: true }
            && WindowState == WindowState.FullScreen)
        {
            // The picture lives in the core's own top-level window. Leaving
            // the fullscreen shell now releases its topmost flag before that
            // window appears, so the game can take the foreground instead of
            // opening behind the frontend.
            ToggleFullscreen();
        }

        if (string.Equals(e.PropertyName, nameof(MainWindowViewModel.UiScalePercent), StringComparison.Ordinal))
        {
            ApplyUiScale();
            return;
        }

        if (string.Equals(e.PropertyName, nameof(MainWindowViewModel.ShortcutMap), StringComparison.Ordinal))
        {
            ApplyShortcutGestures();
            return;
        }

        if (!string.Equals(e.PropertyName, nameof(MainWindowViewModel.LogDockText), StringComparison.Ordinal))
        {
            return;
        }

        // The dock always shows the newest line, like a console tail.
        Dispatcher.UIThread.Post(
            () => LogScroll.ScrollToEnd(LogDockTextBox),
            DispatcherPriority.Background);
    }

    // ---- Menu and toolbar handlers -----------------------------------------

    private void OnMenuOpenDisc(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => _ = viewModel.OpenDiscCommand.ExecuteAsync(null));
    }

    private void OnMenuOpenChihiroDisc(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => _ = viewModel.OpenChihiroDiscCommand.ExecuteAsync(null));
    }

    private void OnMenuChooseDisc(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => _ = viewModel.OpenDiscCommand.ExecuteAsync(null));
    }

    private void OnMenuExit(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnMenuPower(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.TogglePowerCommand.Execute(null));
    }

    private void OnMenuStop(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.StopSessionCommand.Execute(null));
    }

    private void OnMenuNetplay(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.OpenNetplayCommand.Execute(null));
    }

    private void OnMenuScreenshot(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.SaveScreenshotCommand.Execute(null));
    }

    private void OnMenuSaveState(object? sender, RoutedEventArgs e)
    {
        int slot = MenuSlot(sender);
        ExecuteShellCommand(viewModel => viewModel.SaveStateToSlot(slot));
    }

    private void OnMenuLoadState(object? sender, RoutedEventArgs e)
    {
        int slot = MenuSlot(sender);
        ExecuteShellCommand(viewModel => viewModel.LoadStateFromSlot(slot));
    }

    private void OnMenuDeleteState(object? sender, RoutedEventArgs e)
    {
        int slot = MenuSlot(sender);
        ExecuteShellCommand(viewModel => viewModel.DeleteStateInSlot(slot));
    }

    /// <summary>Reads the slot number a save-state menu item carries.</summary>
    private static int MenuSlot(object? sender)
    {
        return sender is MenuItem { Tag: string text }
               && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
            ? slot
            : 0;
    }

    private void OnMenuOpenConfigFolder(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.OpenConfigFolderCommand.Execute(null));
    }

    private void OnMenuOpenScreenshotsFolder(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.OpenScreenshotsFolderCommand.Execute(null));
    }

    private void OnMenuToggleLogDock(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.ToggleLogDockCommand.Execute(null));
    }

    private void OnMenuLibrary(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.Library));
    }

    private void OnMenuHistory(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.History));
    }

    private void OnMenuScreenshots(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.Screenshots));
    }

    private void OnMenuSaveStates(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.SaveStates));
    }

    private void OnMenuTasStudio(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.TasStudio));
    }

    private void OnMenuPatches(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.Patches));
    }

    private void OnMenuMemory(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel =>
        {
            viewModel.Memory.FilterTo(null);
            viewModel.NavigateTo(PageKind.Memory);
        });
    }

    private void OnMenuSettings(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.Settings));
    }

    private void OnMenuMemoryCards(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.MemoryCards));
    }

    private void OnMenuHdd(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.Hdd));
    }

    private void OnMenuLogs(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.Logs));
    }

    private void OnMenuAbout(object? sender, RoutedEventArgs e)
    {
        ExecuteShellCommand(static viewModel => viewModel.NavigateTo(PageKind.About));
    }

    private void OnMenuFullscreen(object? sender, RoutedEventArgs e)
    {
        ToggleFullscreenForGame();
    }

    private void OnPadTimer(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            // The view model polls the assigned slots and publishes all four
            // pads for the whole session. The game runs in its own window, so
            // shell focus must not zero the pads; keyboard input is cleared
            // separately when the shell loses focus. The filter observes the
            // player-1 report first so shell navigation and the shell chord can
            // be consumed without changing the other players' reports.
            _pendingShellPadCommands = ShellPadCommand.None;
            _pendingPadDialog = null;
            viewModel.PollGamepads(_primaryPadFilter);
            ApplyShellPadCommands();
        }
    }

    /// <summary>
    /// Observes player 1's host report for shell focus navigation and the
    /// Back+Start shell chord, returning the report that should reach the core.
    /// </summary>
    private HostPad FilterPrimaryPad(HostPad pad)
    {
        _pendingShellPadCommands = ShellPadCommand.None;
        _pendingPadDialog = null;
        ShellPadCommand commands = _shellPadNavigation.Update(pad, Environment.TickCount64);
        MainWindowViewModel? viewModel = DataContext as MainWindowViewModel;
        bool running = viewModel?.IsRunning == true;
        Window? dialog = FindActiveOwnedDialog();
        if (dialog is not null)
        {
            _pendingPadDialog = dialog;
            _pendingShellPadCommands = commands & ~ShellPadCommand.ShellChord;
            return running ? ShellPadNavigation.MaskShellControls(pad) : pad;
        }

        if (IsActive)
        {
            _pendingShellPadCommands = commands & ~ShellPadCommand.ShellChord;
            return running ? ShellPadNavigation.MaskShellControls(pad) : pad;
        }

        if (!running)
        {
            return pad;
        }

        if ((commands & ShellPadCommand.ShellChord) != ShellPadCommand.None)
        {
            _pendingShellPadCommands = ShellPadCommand.ShellChord;
        }

        return _shellPadNavigation.IsChordHeld ? ShellPadNavigation.MaskChord(pad) : pad;
    }

    private Window? FindActiveOwnedDialog()
    {
        Window? fallback = null;
        foreach (Window owned in OwnedWindows)
        {
            if (!owned.IsVisible)
            {
                continue;
            }

            if (owned.IsActive)
            {
                return owned;
            }

            fallback = owned;
        }

        if (fallback is not null)
        {
            return fallback;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (Window window in desktop.Windows)
            {
                if (ReferenceEquals(window, this) || !window.IsVisible)
                {
                    continue;
                }

                if (window.IsActive)
                {
                    return window;
                }

                fallback ??= window;
            }
        }

        return fallback;
    }

    private void ApplyShellPadCommands()
    {
        ShellPadCommand commands = _pendingShellPadCommands;
        if (commands == ShellPadCommand.None)
        {
            return;
        }

        if (_pendingPadDialog is { } dialog)
        {
            HandleDialogPad(dialog, commands);
            return;
        }

        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (IsActive)
        {
            HandleShellPad(viewModel, commands);
            return;
        }

        if ((commands & ShellPadCommand.ShellChord) != ShellPadCommand.None)
        {
            HandleShellPadBack(viewModel);
        }
    }

    private static void HandleDialogPad(Window dialog, ShellPadCommand commands)
    {
        if (TryGetPadDirection(commands) is { } direction)
        {
            if (!ShellPadFocus.HasValidFocus(dialog, out _))
            {
                ShellPadFocus.EnsureFocus(dialog);
            }
            else
            {
                ShellPadFocus.Move(dialog, direction);
            }
        }

        if ((commands & ShellPadCommand.Accept) != ShellPadCommand.None)
        {
            if (!ShellPadFocus.HasValidFocus(dialog, out IInputElement? focused))
            {
                ShellPadFocus.EnsureFocus(dialog);
            }
            else
            {
                ShellPadFocus.Activate(focused);
            }
        }

        if ((commands & ShellPadCommand.Back) != ShellPadCommand.None)
        {
            ShellPadFocus.CancelDialog(dialog);
        }
    }

    private void HandleShellPad(MainWindowViewModel viewModel, ShellPadCommand commands)
    {
        if (TryGetPadDirection(commands) is { } direction)
        {
            if (!ShellPadFocus.HasValidFocus(this, out _))
            {
                _ = EnsureShellPadFocus(viewModel, out _);
            }
            else
            {
                _ = ShellPadFocus.Move(this, direction);
            }
        }

        if ((commands & ShellPadCommand.PreviousSection) != ShellPadCommand.None)
        {
            _ = TryHandleShellSection(viewModel, -1);
        }

        if ((commands & ShellPadCommand.NextSection) != ShellPadCommand.None)
        {
            _ = TryHandleShellSection(viewModel, 1);
        }

        if ((commands & ShellPadCommand.ActionMenu) != ShellPadCommand.None)
        {
            _ = TryHandleShellActionMenu(viewModel);
        }

        if ((commands & ShellPadCommand.TogglePause) != ShellPadCommand.None
            && viewModel.IsRunning
            && viewModel.TogglePauseCommand.CanExecute(null))
        {
            viewModel.TogglePauseCommand.Execute(null);
        }

        if ((commands & ShellPadCommand.Accept) != ShellPadCommand.None
            && EnsureShellPadFocus(viewModel, out IInputElement? focused)
            && focused is not null)
        {
            if (!LibraryPageView.TryAcceptFocusedPad(focused))
            {
                _ = ShellPadFocus.Activate(focused);
            }
        }

        if ((commands & ShellPadCommand.Back) != ShellPadCommand.None)
        {
            HandleShellPadBack(viewModel);
        }
    }

    private void HandleShellPadBack(MainWindowViewModel viewModel)
    {
        if (!viewModel.IsRunning)
        {
            if (viewModel.SelectedNavigationItem?.Kind is { } kind && kind != PageKind.Library)
            {
                viewModel.NavigateTo(PageKind.Library);
                return;
            }

            _ = LibraryPageView.ClosePadActionMenu();
            return;
        }

        if (!viewModel.IsLibraryPage && !viewModel.IsGamePage)
        {
            viewModel.NavigateTo(PageKind.Library);
            return;
        }

        if (!viewModel.IsPaused && viewModel.TogglePauseCommand.CanExecute(null))
        {
            viewModel.TogglePauseCommand.Execute(null);
            return;
        }

        viewModel.StopSessionAndShowLibrary();
        if (!IsActive)
        {
            _ = WindowActivation.BringToForeground(this);
        }
    }

    private bool EnsureShellPadFocus(MainWindowViewModel viewModel, out IInputElement? focused)
    {
        if (ShellPadFocus.HasValidFocus(this, out focused))
        {
            return true;
        }

        focused = null;
        return viewModel.SelectedNavigationItem?.Kind switch
        {
            PageKind.Library => LibraryPageView.FocusDefaultPadTarget(),
            PageKind.Settings => SettingsPageView.FocusDefaultPadTarget(),
            _ => ShellPadFocus.EnsureFocus(this),
        };
    }

    private bool TryHandleShellSection(MainWindowViewModel viewModel, int delta)
    {
        return viewModel.SelectedNavigationItem?.Kind switch
        {
            PageKind.Settings => SettingsPageView.CyclePadSection(delta),
            PageKind.Library => delta > 0
                ? LibraryPageView.FocusPadActionMenu()
                : LibraryPageView.FocusDefaultPadTarget(),
            _ => false,
        };
    }

    private bool TryHandleShellActionMenu(MainWindowViewModel viewModel)
    {
        return viewModel.SelectedNavigationItem?.Kind == PageKind.Library
               && LibraryPageView.TogglePadActionMenu();
    }

    private static ShellPadDirection? TryGetPadDirection(ShellPadCommand commands)
    {
        if ((commands & ShellPadCommand.DirectionUp) != ShellPadCommand.None)
        {
            return ShellPadDirection.Up;
        }

        if ((commands & ShellPadCommand.DirectionDown) != ShellPadCommand.None)
        {
            return ShellPadDirection.Down;
        }

        if ((commands & ShellPadCommand.DirectionLeft) != ShellPadCommand.None)
        {
            return ShellPadDirection.Left;
        }

        return (commands & ShellPadCommand.DirectionRight) != ShellPadCommand.None
            ? ShellPadDirection.Right
            : null;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _padTimer?.Stop();
        _padTimer = null;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None
            || IsTypingTarget()
            || DataContext is not MainWindowViewModel viewModel
            || viewModel.Settings.IsCapturingKey
            || !viewModel.IsRunning
            || !viewModel.IsShortcutFor(ShortcutAction.ToggleFastForward, e.Key))
        {
            return;
        }

        // One press cycles 4x -> 8x -> normal. Keep the physical-key latch so
        // the OS key repeat does not cycle while held.
        if (_fastForwardKeyDown)
        {
            e.Handled = true;
            return;
        }

        _fastForwardKeyDown = true;
        _fastForwardKey = e.Key;
        viewModel.ToggleFastForward();
        e.Handled = true;
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_fastForwardKeyDown || e.Key != _fastForwardKey)
        {
            return;
        }

        _fastForwardKeyDown = false;
        _fastForwardKey = Key.None;
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Key == Key.O)
            {
                ExecuteShellCommand(static viewModel => _ = viewModel.OpenDiscCommand.ExecuteAsync(null));
                e.Handled = true;
                return;
            }

            if (e.Key == Key.S)
            {
                ExecuteShellCommand(static viewModel =>
                {
                    if (viewModel.SelectedNavigationItem?.Kind == PageKind.Settings)
                    {
                        viewModel.Settings.SaveCommand.Execute(null);
                    }
                });
                e.Handled = true;
                return;
            }

            if (e.Key == Key.E)
            {
                ExecuteShellCommand(static viewModel => viewModel.EjectDiscCommand.Execute(null));
                e.Handled = true;
                return;
            }

        }

        if (IsTypingTarget())
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            HandleEscape();
            e.Handled = true;
            return;
        }

        if (DataContext is MainWindowViewModel shortcutViewModel
            && shortcutViewModel.TryMatchShortcut(e.Key, out ShortcutAction shortcut))
        {
            e.Handled = true;
            if (shortcut == ShortcutAction.ToggleFullscreen)
            {
                ToggleFullscreenForGame();
            }
            else
            {
                shortcutViewModel.ExecuteShortcut(shortcut);
            }

            return;
        }

        if (DataContext is not MainWindowViewModel { IsRunning: true } viewModel)
        {
            return;
        }

        if (viewModel.TryMapKey(e.Key, out _))
        {
            _pressed.Add(e.Key);
            PublishKeyboard();
            e.Handled = true;
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (IsTypingTarget())
        {
            return;
        }

        if (_pressed.Remove(e.Key))
        {
            PublishKeyboard();
            e.Handled = true;
        }
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        _subscribedViewModel?.SyncFrontendWindow();
        _subscribedViewModel?.SetShellFocused(true);
        if (OperatingSystem.IsWindows() && WindowState == WindowState.FullScreen)
        {
            // Keep the active fullscreen picture above the Windows taskbar.
            Topmost = true;
        }
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _subscribedViewModel?.SetShellFocused(false);
        if (OperatingSystem.IsWindows())
        {
            // Fullscreen only needs to cover the taskbar while the shell owns
            // the foreground. Clearing it here lets a dialog or another
            // application appear above the window. OnActivated restores it on
            // return.
            Topmost = false;
        }

        // A key released in another window never reaches this one; clear the
        // latch so the next fast-forward press cycles normally. The chosen
        // speed stays until the key is pressed again, paused, or the session ends.
        _fastForwardKeyDown = false;
        _fastForwardKey = Key.None;

        if (_pressed.Count == 0)
        {
            return;
        }

        _pressed.Clear();
        PublishKeyboard();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty || _subscribedViewModel is null)
        {
            return;
        }

        bool minimized = WindowState == WindowState.Minimized;
        _subscribedViewModel.SetShellMinimized(minimized);
        if (minimized)
        {
            _subscribedViewModel.NotifyShellMinimized();
        }
    }

    private void ApplyUiScale()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        double scale = Math.Clamp(
            viewModel.UiScalePercent,
            EmulatorSettings.MinUiScalePercent,
            EmulatorSettings.MaxUiScalePercent) / 100.0;
        RootScale.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void ApplyShortcutGestures()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        ShortcutSettings map = viewModel.ShortcutMap;
        SetMenuGesture(PowerMenuItem, map, ShortcutAction.PowerToggle);
        SetMenuGesture(PauseMenuItem, map, ShortcutAction.PauseToggle);
        SetMenuGesture(StepFrameMenuItem, map, ShortcutAction.StepFrame);
        SetMenuGesture(FastForwardMenuItem, map, ShortcutAction.ToggleFastForward);
        SetMenuGesture(QuickSaveMenuItem, map, ShortcutAction.QuickSave);
        SetMenuGesture(QuickLoadMenuItem, map, ShortcutAction.QuickLoad);
        SetMenuGesture(ScreenshotMenuItem, map, ShortcutAction.SaveScreenshot);
        SetMenuGesture(RecordingMenuItem, map, ShortcutAction.ToggleRecording);
        SetMenuGesture(EmulationFullscreenMenuItem, map, ShortcutAction.ToggleFullscreen);
        SetMenuGesture(ViewFullscreenMenuItem, map, ShortcutAction.ToggleFullscreen);
    }

    private static void SetMenuGesture(MenuItem item, ShortcutSettings map, ShortcutAction action)
    {
        item.InputGesture = map.TryGetKey(action, out Key key) ? new KeyGesture(key) : null;
    }

    private bool IsTypingTarget()
    {
        return FocusManager.GetFocusedElement() is TextBox or ComboBox or Slider;
    }

    private void ExecuteShellCommand(Action<MainWindowViewModel> command)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            command(viewModel);
        }
    }

    /// <summary>
    /// Routes the fullscreen shortcut to the core's separate game window when
    /// one is running, or toggles the shell otherwise.
    /// </summary>
    public void ToggleFullscreenForGame()
    {
        if (DataContext is MainWindowViewModel viewModel
            && viewModel.TryToggleGameFullscreen())
        {
            return;
        }

        ToggleFullscreen();
    }

    /// <summary>Switches the shell to fullscreen (CLI launch, menu or F11).</summary>
    public void EnterFullscreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            return;
        }

        _restoreState = WindowState;
        WindowState = WindowState.FullScreen;
        if (OperatingSystem.IsWindows() && IsActive)
        {
            // Windows leaves the taskbar above a borderless fullscreen window.
            // A topmost window covers it; OnDeactivated clears the flag so a
            // dialog or another application can still come to the front.
            Topmost = true;
        }

        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.IsFullscreen = true;
            if (viewModel.IsRunning)
            {
                // Fullscreen belongs to the game, like the 5DO emulation view.
                viewModel.NavigateTo(PageKind.Game);
            }
        }
    }

    /// <summary>Toggles the shell between windowed and fullscreen presentation.</summary>
    public void ToggleFullscreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _restoreState == WindowState.FullScreen ? WindowState.Normal : _restoreState;
            if (OperatingSystem.IsWindows())
            {
                Topmost = false;
            }

            if (DataContext is MainWindowViewModel viewModel)
            {
                viewModel.IsFullscreen = false;
            }
        }
        else
        {
            EnterFullscreen();
        }
    }

    /// <summary>
    /// Esc sequence: pause and leave fullscreen, stop the console and show the
    /// library, then close the shell. A console that cannot pause leaves
    /// fullscreen first so Esc always has a visible effect.
    /// </summary>
    private void HandleEscape()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            ToggleFullscreen();
            return;
        }

        bool fullscreen = WindowState == WindowState.FullScreen;
        switch (FullscreenEscape.Decide(
                    viewModel.IsRunning,
                    viewModel.IsPaused,
                    viewModel.HasPlayback,
                    fullscreen,
                    viewModel.IsLibraryPage))
        {
            case FullscreenEscapeAction.PauseAndLeaveFullscreen:
                viewModel.TogglePauseCommand.Execute(null);
                if (fullscreen)
                {
                    ToggleFullscreen();
                }

                if (viewModel.IsPaused)
                {
                    viewModel.ShowToast("Paused. Press Esc again to return to the library.");
                }
                else
                {
                    viewModel.ShowToast("Pause is not available; use Stop to end the console.");
                }

                break;

            case FullscreenEscapeAction.StopAndShowLibrary:
                if (fullscreen)
                {
                    ToggleFullscreen();
                }

                viewModel.StopSessionAndShowLibrary();

                // The core window is closing; the next Esc must reach the shell
                // so the third press can close XGrid.
                if (OperatingSystem.IsWindows())
                {
                    _ = WindowActivation.BringToForeground(this);
                }

                break;

            case FullscreenEscapeAction.CloseApplication:
                viewModel.RequestQuit();
                break;

            case FullscreenEscapeAction.LeaveFullscreen:
                if (fullscreen)
                {
                    ToggleFullscreen();
                }

                break;
        }
    }

    private void PublishKeyboard()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SetKeyboardKeys(_pressed);
        }
    }
}
