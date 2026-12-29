using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Edits the optional input profile attached to one title: keyboard and gamepad
/// bindings, player-to-port assignment, dead zones, trigger threshold,
/// inversion and stick swap.
/// </summary>
public sealed class TitleInputEditorViewModel : ObservableObject
{
    private readonly InputSettings _global;
    private InputSettings _profile;
    private bool _useProfile;
    private double _leftDeadZone;
    private double _rightDeadZone;
    private double _triggerThreshold;
    private bool _invertLeftY;
    private bool _invertRightY;
    private bool _swapSticks;
    private bool _swapFaceButtons;
    private bool _leftStickSquare;
    private bool _rightStickSquare;
    private KeyedOption _selectedMouseStick;
    private double _mouseSensitivity = GamepadMappingOptions.DefaultMouseSensitivityPercent;

    /// <summary>Creates the editor.</summary>
    /// <param name="title">Title override being edited.</param>
    /// <param name="global">Saved global input configuration.</param>
    public TitleInputEditorViewModel(TitleOverride title, InputSettings global)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(global);
        _global = global.Clone();
        _profile = title.Input?.Clone() ?? _global.Clone();
        _useProfile = title.Input is not null;
        GamepadSourceOptions =
        [
            .. GamepadSources.All.Select(source => new KeyedOption(source.ToString(), GamepadSources.DisplayName(source))),
        ];
        _selectedMouseStick = InputChoices.MouseStickOptions[0];
        LoadInput(_profile);
        CopyGlobalCommand = new RelayCommand(CopyGlobal);
        ResetDefaultsCommand = new RelayCommand(ResetDefaults);
    }

    /// <summary>Gets the selectable gamepad sources.</summary>
    public IReadOnlyList<KeyedOption> GamepadSourceOptions { get; }

    /// <summary>Gets the selectable mouse stick targets.</summary>
    public IReadOnlyList<KeyedOption> MouseStickOptions { get; } = InputChoices.MouseStickOptions;

    /// <summary>Gets the selectable mouse button bindings for one action.</summary>
    public IReadOnlyList<KeyedOption> MouseButtonOptions { get; } = InputChoices.MouseButtonOptions;

    /// <summary>Gets the keyboard binding rows.</summary>
    public ObservableCollection<KeyboardBindingItem> KeyboardBindings { get; } = [];

    /// <summary>Gets the gamepad binding rows.</summary>
    public ObservableCollection<GamepadBindingItem> GamepadBindings { get; } = [];

    /// <summary>Gets the player-to-port assignment rows.</summary>
    public ObservableCollection<PlayerPadItem> PlayerPads { get; } = [];

    /// <summary>Gets the command that copies the global input configuration into the profile.</summary>
    public IRelayCommand CopyGlobalCommand { get; }

    /// <summary>Gets the command that restores the shipped input defaults.</summary>
    public IRelayCommand ResetDefaultsCommand { get; }

    /// <summary>Gets or sets a value indicating whether this title uses its own input profile.</summary>
    public bool UseProfile
    {
        get => _useProfile;
        set
        {
            if (SetProperty(ref _useProfile, value))
            {
                OnPropertyChanged(nameof(IsProfileEnabled));
                OnPropertyChanged(nameof(ProfileState));
                OnPropertyChanged(nameof(ProfileHint));
            }
        }
    }

    /// <summary>Gets a value indicating whether the profile controls are enabled.</summary>
    public bool IsProfileEnabled => UseProfile;

    /// <summary>Gets the short state line shown beside the switch.</summary>
    public string ProfileState => UseProfile ? "This title uses its own input profile." : "Inherits the global input configuration.";

    /// <summary>Gets the supporting text under the switch.</summary>
    public string ProfileHint =>
        UseProfile
            ? "The profile applies when this title starts and is discarded when the console powers off."
            : "Turn this on to override bindings, player assignment, dead zones and stick options for this title.";

    /// <summary>Gets or sets the left-stick radial dead zone.</summary>
    public double LeftDeadZone
    {
        get => _leftDeadZone;
        set => SetProperty(ref _leftDeadZone, value);
    }

    /// <summary>Gets or sets the right-stick radial dead zone.</summary>
    public double RightDeadZone
    {
        get => _rightDeadZone;
        set => SetProperty(ref _rightDeadZone, value);
    }

    /// <summary>Gets or sets the trigger press threshold.</summary>
    public double TriggerThreshold
    {
        get => _triggerThreshold;
        set => SetProperty(ref _triggerThreshold, value);
    }

    /// <summary>Gets or sets a value indicating whether the left stick Y axis is inverted.</summary>
    public bool InvertLeftY
    {
        get => _invertLeftY;
        set => SetProperty(ref _invertLeftY, value);
    }

    /// <summary>Gets or sets a value indicating whether the right stick Y axis is inverted.</summary>
    public bool InvertRightY
    {
        get => _invertRightY;
        set => SetProperty(ref _invertRightY, value);
    }

    /// <summary>Gets or sets a value indicating whether the sticks are swapped.</summary>
    public bool SwapSticks
    {
        get => _swapSticks;
        set => SetProperty(ref _swapSticks, value);
    }

    /// <summary>Gets or sets a value indicating whether the face buttons use a Nintendo layout.</summary>
    public bool SwapFaceButtons
    {
        get => _swapFaceButtons;
        set => SetProperty(ref _swapFaceButtons, value);
    }

    /// <summary>Gets or sets a value indicating whether the left stick uses a square gate.</summary>
    public bool LeftStickSquare
    {
        get => _leftStickSquare;
        set => SetProperty(ref _leftStickSquare, value);
    }

    /// <summary>Gets or sets a value indicating whether the right stick uses a square gate.</summary>
    public bool RightStickSquare
    {
        get => _rightStickSquare;
        set => SetProperty(ref _rightStickSquare, value);
    }

    /// <summary>Gets or sets the stick the mouse moves.</summary>
    public KeyedOption SelectedMouseStick
    {
        get => _selectedMouseStick;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            SetProperty(ref _selectedMouseStick, value);
        }
    }

    /// <summary>Gets or sets the mouse-to-stick sensitivity (10 to 400%).</summary>
    public double MouseSensitivity
    {
        get => _mouseSensitivity;
        set => SetProperty(ref _mouseSensitivity, value);
    }

    /// <summary>Gets the binding row waiting for a key, if any.</summary>
    public KeyboardBindingItem? CapturingBinding => KeyboardBindings.FirstOrDefault(item => item.IsCapturing);

    /// <summary>Gets a value indicating whether a binding row is capturing a key.</summary>
    public bool IsCapturingKey => CapturingBinding is not null;

    /// <summary>Applies the profile state to a title override.</summary>
    /// <param name="title">Destination override.</param>
    public void ApplyTo(TitleOverride title)
    {
        ArgumentNullException.ThrowIfNull(title);
        title.Input = UseProfile ? BuildInputSettings() : null;
    }

    /// <summary>Captures the next key while a binding row is armed.</summary>
    /// <param name="key">Pressed key.</param>
    /// <returns>True when the key was consumed.</returns>
    public bool CaptureKey(Key key)
    {
        KeyboardBindingItem? item = CapturingBinding;
        if (item is null)
        {
            return false;
        }

        if (key == Key.Escape)
        {
            item.IsCapturing = false;
        }
        else
        {
            item.Capture(key);
        }

        OnPropertyChanged(nameof(CapturingBinding));
        OnPropertyChanged(nameof(IsCapturingKey));
        return true;
    }

    /// <summary>Projects the editor back into a normalized input configuration.</summary>
    public InputSettings BuildInputSettings()
    {
        var input = new InputSettings
        {
            Keyboard = KeyboardBindings.ToDictionary(
                item => item.Action.ToString(),
                item => item.Keys,
                StringComparer.OrdinalIgnoreCase),
            Gamepad = GamepadBindings.ToDictionary(
                item => item.Action.ToString(),
                item => item.SelectedSource.Key,
                StringComparer.OrdinalIgnoreCase),
            MouseButtons = GamepadBindings.ToDictionary(
                item => item.Action.ToString(),
                item => item.SelectedMouseSource.Key,
                StringComparer.OrdinalIgnoreCase),
            PlayerGamepads = [.. PlayerPads.Select(item => item.ToSlot())],
            ControllerKinds = [.. PlayerPads.Select(item => item.ToControllerKind())],
            LeftDeadZonePercent = (int)Math.Round(LeftDeadZone),
            RightDeadZonePercent = (int)Math.Round(RightDeadZone),
            TriggerThresholdPercent = (int)Math.Round(TriggerThreshold),
            InvertLeftY = InvertLeftY,
            InvertRightY = InvertRightY,
            SwapSticks = SwapSticks,
            SwapFaceButtons = SwapFaceButtons,
            LeftStickSquare = LeftStickSquare,
            RightStickSquare = RightStickSquare,
            MouseStick = SelectedMouseStick.Key,
            MouseSensitivityPercent = (int)Math.Round(MouseSensitivity),
        };
        input.Normalize();
        return input;
    }

    private void CopyGlobal()
    {
        _profile = _global.Clone();
        LoadInput(_profile);
        UseProfile = true;
    }

    private void ResetDefaults()
    {
        _profile = new InputSettings();
        LoadInput(_profile);
        UseProfile = true;
    }

    private void LoadInput(InputSettings input)
    {
        KeyboardBindings.Clear();
        foreach (PadAction action in PadActions.All)
        {
            string keys = input.Keyboard.TryGetValue(action.ToString(), out string? stored)
                ? stored
                : InputDefaults.DefaultKeyboard(action);
            KeyboardBindings.Add(new KeyboardBindingItem(action, keys, BeginCapture));
        }

        GamepadBindings.Clear();
        foreach (PadAction action in PadActions.All)
        {
            string sourceName = input.Gamepad.TryGetValue(action.ToString(), out string? stored)
                ? stored
                : InputDefaults.DefaultGamepad(action);
            _ = GamepadSources.TryParse(sourceName, out GamepadSource source);
            string mouseButton = input.MouseButtons.TryGetValue(action.ToString(), out string? storedMouse)
                ? storedMouse
                : string.Empty;
            GamepadBindings.Add(new GamepadBindingItem(
                action,
                source,
                GamepadSourceOptions,
                MouseButtonOptions,
                mouseButton));
        }

        PlayerPads.Clear();
        int[]? slots = input.PlayerGamepads;
        string[] kinds = XemuControllerKinds.NormalizePorts(input.ControllerKinds);
        for (int port = 0; port < 4; port++)
        {
            int slot = slots is not null && port < slots.Length ? slots[port] : port;
            PlayerPads.Add(new PlayerPadItem(port + 1, slot, kinds[port]));
        }

        LeftDeadZone = input.LeftDeadZonePercent;
        RightDeadZone = input.RightDeadZonePercent;
        TriggerThreshold = input.TriggerThresholdPercent;
        InvertLeftY = input.InvertLeftY;
        InvertRightY = input.InvertRightY;
        SwapSticks = input.SwapSticks;
        SwapFaceButtons = input.SwapFaceButtons;
        LeftStickSquare = input.LeftStickSquare;
        RightStickSquare = input.RightStickSquare;
        SelectedMouseStick = InputChoices.SelectMouseStick(input.MouseStick);
        MouseSensitivity = input.MouseSensitivityPercent;
        OnPropertyChanged(nameof(CapturingBinding));
        OnPropertyChanged(nameof(IsCapturingKey));
    }

    private void BeginCapture(KeyboardBindingItem item)
    {
        foreach (KeyboardBindingItem binding in KeyboardBindings)
        {
            binding.IsCapturing = false;
        }

        item.IsCapturing = true;
        OnPropertyChanged(nameof(CapturingBinding));
        OnPropertyChanged(nameof(IsCapturingKey));
    }
}
