using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Live input test panel: button state, sticks, trigger travel, rumble, active
/// slot and backend for one player.
/// </summary>
public sealed class InputTestViewModel : ObservableObject
{
    private static readonly KeyedOption[] PlayerChoices =
    [
        new("1", "Player 1"),
        new("2", "Player 2"),
        new("3", "Player 3"),
        new("4", "Player 4"),
    ];

    private readonly Func<int, InputPreview>? _preview;
    private readonly Func<int, bool>? _pulse;
    private KeyedOption _selectedPlayer;
    private InputTestSnapshot _snapshot = InputTestSnapshot.Neutral;
    private string _backendText = "No controller";
    private string _deviceText = string.Empty;
    private string _statusText = "Waiting for the first poll.";
    private double _leftTriggerPercent;
    private double _rightTriggerPercent;
    private double _rumbleLeftPercent;
    private double _rumbleRightPercent;
    private double _lastTriggerThreshold = GamepadMappingOptions.DefaultTriggerThresholdPercent;
    private bool _connected;
    private bool _available = true;

    /// <summary>Creates the panel.</summary>
    /// <param name="preview">Reads one player's current pad, or null when the panel is read-only.</param>
    /// <param name="pulse">Starts a short rumble pulse on one player, or null when unavailable.</param>
    public InputTestViewModel(
        Func<int, InputPreview>? preview,
        Func<int, bool>? pulse)
    {
        _preview = preview;
        _pulse = pulse;
        _selectedPlayer = PlayerChoices[0];
        PulseRumbleCommand = new RelayCommand(PulseRumble, () => CanPulse);
    }

    /// <summary>Gets the selectable players.</summary>
    public IReadOnlyList<KeyedOption> Players { get; } = PlayerChoices;

    /// <summary>Gets the command that pulses the selected pad's rumble motors.</summary>
    public IRelayCommand PulseRumbleCommand { get; }

    /// <summary>Gets or sets the player shown by the panel.</summary>
    public KeyedOption SelectedPlayer
    {
        get => _selectedPlayer;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (SetProperty(ref _selectedPlayer, value))
            {
                Refresh(_lastTriggerThreshold);
            }
        }
    }

    /// <summary>Gets the current mapped pad projection.</summary>
    public InputTestSnapshot Snapshot
    {
        get => _snapshot;
        private set => SetProperty(ref _snapshot, value);
    }

    /// <summary>Gets a value indicating whether a host pad answered the last poll.</summary>
    public bool Connected
    {
        get => _connected;
        private set
        {
            if (SetProperty(ref _connected, value))
            {
                OnPropertyChanged(nameof(CanPulse));
                PulseRumbleCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets a value indicating whether the shell can read pads on this host.</summary>
    public bool Available
    {
        get => _available;
        private set
        {
            if (SetProperty(ref _available, value))
            {
                OnPropertyChanged(nameof(CanPulse));
                PulseRumbleCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets a value indicating whether the rumble test button is enabled.</summary>
    public bool CanPulse => Available && Connected && _pulse is not null;

    /// <summary>Gets the backend and active slot line.</summary>
    public string BackendText
    {
        get => _backendText;
        private set => SetProperty(ref _backendText, value);
    }

    /// <summary>Gets the connected device name.</summary>
    public string DeviceText
    {
        get => _deviceText;
        private set => SetProperty(ref _deviceText, value);
    }

    /// <summary>Gets a short status or hint for the panel.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>Gets the left trigger travel, 0 to 100.</summary>
    public double LeftTriggerPercent
    {
        get => _leftTriggerPercent;
        private set => SetProperty(ref _leftTriggerPercent, value);
    }

    /// <summary>Gets the right trigger travel, 0 to 100.</summary>
    public double RightTriggerPercent
    {
        get => _rightTriggerPercent;
        private set => SetProperty(ref _rightTriggerPercent, value);
    }

    /// <summary>Gets the left rumble motor strength, 0 to 100.</summary>
    public double RumbleLeftPercent
    {
        get => _rumbleLeftPercent;
        private set => SetProperty(ref _rumbleLeftPercent, value);
    }

    /// <summary>Gets the right rumble motor strength, 0 to 100.</summary>
    public double RumbleRightPercent
    {
        get => _rumbleRightPercent;
        private set => SetProperty(ref _rumbleRightPercent, value);
    }

    /// <summary>Polls the selected player and updates the display.</summary>
    /// <param name="triggerThresholdPercent">Trigger threshold used by the edited profile.</param>
    public void Refresh(double triggerThresholdPercent)
    {
        _lastTriggerThreshold = Math.Clamp(triggerThresholdPercent, 0, 100);
        if (_preview is null)
        {
            Available = false;
            Connected = false;
            Snapshot = InputTestSnapshot.Neutral;
            BackendText = "Preview unavailable";
            DeviceText = string.Empty;
            StatusText = "Open a running console or an input editor to preview a controller.";
            LeftTriggerPercent = 0;
            RightTriggerPercent = 0;
            RumbleLeftPercent = 0;
            RumbleRightPercent = 0;
            return;
        }

        int player = PlayerNumber();
        InputPreview preview = _preview(player);
        Available = preview.Available;
        Connected = preview.Connected;
        Snapshot = new InputTestSnapshot(preview.Pad, (int)Math.Round(_lastTriggerThreshold));
        LeftTriggerPercent = Snapshot.LeftTriggerPercent;
        RightTriggerPercent = Snapshot.RightTriggerPercent;
        RumbleLeftPercent = preview.RumbleLeft * 100.0 / 65535.0;
        RumbleRightPercent = preview.RumbleRight * 100.0 / 65535.0;
        if (!preview.Available)
        {
            BackendText = "Core window";
            DeviceText = string.Empty;
            StatusText = "This launch reads pads in the core window; the shell preview is unavailable.";
            return;
        }

        if (!preview.Connected)
        {
            BackendText = string.IsNullOrWhiteSpace(preview.Backend)
                ? "No controller"
                : preview.Backend + " (no controller)";
            DeviceText = string.Empty;
            StatusText = "Connect a controller for " + PlayerName(player) + ".";
            return;
        }

        string slot = preview.Slot >= 0
            ? "slot " + (preview.Slot + 1).ToString(CultureInfo.InvariantCulture)
            : "assigning a slot";
        BackendText = preview.Backend + " - " + slot;
        DeviceText = string.IsNullOrWhiteSpace(preview.Device) ? string.Empty : preview.Device;
        StatusText = "Live from " + PlayerName(player) + ".";
    }

    private void PulseRumble()
    {
        if (!CanPulse)
        {
            return;
        }

        _ = _pulse?.Invoke(PlayerNumber());
    }

    private int PlayerNumber()
    {
        return int.TryParse(_selectedPlayer.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int player)
            ? Math.Clamp(player, 1, 4)
            : 1;
    }

    private static string PlayerName(int player)
    {
        return "player " + player.ToString(CultureInfo.InvariantCulture);
    }
}
