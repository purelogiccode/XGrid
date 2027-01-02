using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Views;
using XGrid.Input;
using XGrid.Localization;
using XGrid.Xbe;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One selectable option in a settings drop-down: a persisted key and a label.</summary>
/// <remarks>Creates an option.</remarks>
/// <param name="key">Value persisted in the settings file.</param>
/// <param name="label">Text shown in the drop-down.</param>
public sealed class KeyedOption(string key, string label)
{
    /// <summary>Gets the persisted key.</summary>
    public string Key { get; } = key;

    /// <summary>Gets the display label.</summary>
    public string Label { get; } = label;
}

/// <summary>One per-title override row in the settings list.</summary>
public sealed class TitleOverrideItem : ObservableObject
{
    private static readonly KeyedOption[] RamChoices =
    [
        new(string.Empty, "inherit"),
        new("64", "64 MB"),
        new("128", "128 MB"),
        new("256", "256 MB (experimental)"),
    ];

    private TitleOverride _value;
    private KeyedOption _selectedRam;
    private KeyedOption _selectedRenderer;
    private KeyedOption _selectedFiltering;
    private KeyedOption _selectedFilter;

    /// <summary>Creates a row for a launched image path or an XBE title id.</summary>
    /// <param name="key">Override dictionary key (image path or <c>title:XXXXXXXX</c>).</param>
    /// <param name="value">Persisted override values.</param>
    /// <param name="remove">Removal callback.</param>
    /// <param name="rendererKeys">Renderers the selected core reports.</param>
    /// <param name="titleName">Certificate title name when the key is a title id.</param>
    /// <param name="tune">Callback that opens the full per-title tuning window.</param>
    public TitleOverrideItem(
        string key,
        TitleOverride value,
        Action<TitleOverrideItem> remove,
        IReadOnlyList<string> rendererKeys,
        string? titleName = null,
        Func<TitleOverrideItem, Task>? tune = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(rendererKeys);
        Path = key;
        TitleName = titleName ?? string.Empty;
        _value = value.Clone();
        _value.Normalize();
        RendererOptions =
        [
            new KeyedOption(string.Empty, "inherit"),
            .. rendererKeys.Select(renderer => new KeyedOption(renderer, ShortRendererLabel(renderer))),
        ];
        FilteringOptions =
        [
            new KeyedOption(string.Empty, "inherit"),
            new KeyedOption(GraphicsSettings.FilterLinear, "Linear"),
            new KeyedOption(GraphicsSettings.FilterNearest, "Nearest"),
        ];
        FilterOptions =
        [
            new KeyedOption(string.Empty, "inherit"),
            .. XemuPresentationFilter.All.Select(filter => new KeyedOption(filter.Key, filter.Label)),
        ];
        _selectedRam = PickRam(_value.RamMb);
        _selectedRenderer = Pick(RendererOptions, _value.Graphics?.Renderer);
        _selectedFiltering = Pick(FilteringOptions, _value.Graphics?.Filtering);
        _selectedFilter = Pick(FilterOptions, _value.Filter);
        ApplyShortcutSelections();
        RemoveCommand = new RelayCommand(() => remove(this));
        TuneCommand = tune is null
            ? new AsyncRelayCommand(static () => Task.CompletedTask)
            : new AsyncRelayCommand(() => tune(this));
    }

    /// <summary>Gets the override key (an image path, or <c>title:XXXXXXXX</c> for a title-id key).</summary>
    public string Path { get; }

    /// <summary>Gets the certificate title name when this row is keyed by title id (may be empty).</summary>
    private string TitleName { get; }

    /// <summary>Gets the label shown in the list: the title name, the title id, or the file name.</summary>
    public string DisplayName
    {
        get
        {
            if (EmulatorSettings.TryParseTitleIdKey(Path, out uint titleId))
            {
                string id = "Title " + titleId.ToString("X8", CultureInfo.InvariantCulture);
                return TitleName.Length == 0 ? id : TitleName + " (" + id + ")";
            }

            return System.IO.Path.GetFileName(Path);
        }
    }

    /// <summary>Gets the muted second line: the image path, or the title-key rule.</summary>
    public string PathText => EmulatorSettings.IsTitleIdKey(Path) ? "applies wherever this title id is launched" : Path;

    /// <summary>Gets a one-line description of the values the title overrides.</summary>
    public string Summary => _value.Describe();

    /// <summary>Gets a value indicating whether the title carries its own input profile.</summary>
    public bool HasCustomInput => _value.HasInput;

    /// <summary>Gets the command that removes this override.</summary>
    public IRelayCommand RemoveCommand { get; }

    /// <summary>Gets the command that opens the full per-title tuning window.</summary>
    public IAsyncRelayCommand TuneCommand { get; }

    /// <summary>Gets the guest-memory choices this row can pick from ("inherit", "64", "128").</summary>
    public IReadOnlyList<KeyedOption> RamOptions { get; } = RamChoices;

    /// <summary>Gets the renderer choices this row can pick from ("inherit" plus the core's renderers).</summary>
    public IReadOnlyList<KeyedOption> RendererOptions { get; }

    /// <summary>Gets the core texture-filter choices this row can pick from ("inherit", linear, nearest).</summary>
    public IReadOnlyList<KeyedOption> FilteringOptions { get; }

    /// <summary>Gets the presentation-filter choices this row can pick from ("inherit" plus the shell filters).</summary>
    public IReadOnlyList<KeyedOption> FilterOptions { get; }

    /// <summary>Gets or sets the guest memory this title uses (the "inherit" row keeps the global one).</summary>
    public KeyedOption SelectedRam
    {
        get => _selectedRam;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _selectedRam, value))
            {
                return;
            }

            _value.RamMb = int.TryParse(
                               value.Key,
                               NumberStyles.Integer,
                               CultureInfo.InvariantCulture,
                               out int ram)
                ? ram
                : null;
            NotifySummaryChanged();
        }
    }

    /// <summary>Gets or sets the renderer this title uses (the "inherit" row keeps the global one).</summary>
    public KeyedOption SelectedRenderer
    {
        get => _selectedRenderer;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _selectedRenderer, value))
            {
                return;
            }

            SetGraphics(graphics => graphics.Renderer = OptionalKey(value));
            NotifySummaryChanged();
        }
    }

    /// <summary>Gets or sets the core texture filter this title uses.</summary>
    public KeyedOption SelectedFiltering
    {
        get => _selectedFiltering;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _selectedFiltering, value))
            {
                return;
            }

            SetGraphics(graphics => graphics.Filtering = OptionalKey(value));
            NotifySummaryChanged();
        }
    }

    /// <summary>Gets or sets the presentation filter this title uses.</summary>
    public KeyedOption SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _selectedFilter, value))
            {
                return;
            }

            _value.Filter = OptionalKey(value);
            NotifySummaryChanged();
        }
    }

    /// <summary>Projects the row back into the persisted model.</summary>
    public TitleOverride ToOverride()
    {
        return _value.Clone();
    }

    /// <summary>Replaces the row from a tuned value and refreshes the shortcut selectors.</summary>
    /// <param name="value">New override value.</param>
    public void LoadFrom(TitleOverride value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value.Clone();
        _value.Normalize();
        _selectedRam = PickRam(_value.RamMb);
        _selectedRenderer = Pick(RendererOptions, _value.Graphics?.Renderer);
        _selectedFiltering = Pick(FilteringOptions, _value.Graphics?.Filtering);
        _selectedFilter = Pick(FilterOptions, _value.Filter);
        ApplyShortcutSelections();
        OnPropertyChanged(nameof(SelectedRam));
        OnPropertyChanged(nameof(SelectedRenderer));
        OnPropertyChanged(nameof(SelectedFiltering));
        OnPropertyChanged(nameof(SelectedFilter));
        NotifySummaryChanged();
    }

    private static KeyedOption PickRam(int? ram)
    {
        return RamChoices.FirstOrDefault(
                   option => option.Key.Length > 0
                       && int.TryParse(
                           option.Key,
                           NumberStyles.Integer,
                           CultureInfo.InvariantCulture,
                           out int candidate)
                       && candidate == ram)
               ?? RamChoices[0];
    }

    private static KeyedOption Pick(IReadOnlyList<KeyedOption> options, string? key)
    {
        return options.FirstOrDefault(
            option => option.Key.Length > 0
                && string.Equals(option.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? options[0];
    }

    private static string? OptionalKey(KeyedOption option)
    {
        return option.Key.Length == 0 ? null : option.Key;
    }

    private void ApplyShortcutSelections()
    {
        _value.RamMb = int.TryParse(
                           _selectedRam.Key,
                           NumberStyles.Integer,
                           CultureInfo.InvariantCulture,
                           out int ram)
            ? ram
            : null;
        _value.Filter = OptionalKey(_selectedFilter);
        SetGraphics(graphics => graphics.Renderer = OptionalKey(_selectedRenderer));
        SetGraphics(graphics => graphics.Filtering = OptionalKey(_selectedFiltering));
    }

    private void SetGraphics(Action<TitleGraphicsOverride> set)
    {
        _value.Graphics ??= new TitleGraphicsOverride();
        set(_value.Graphics);
        if (_value.Graphics.IsEmpty)
        {
            _value.Graphics = null;
        }
    }

    private void NotifySummaryChanged()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasCustomInput));
    }

    private static string ShortRendererLabel(string key)
    {
        return key switch
        {
            GraphicsSettings.RendererAuto => "Auto",
            GraphicsSettings.RendererOpenGl => "OpenGL",
            GraphicsSettings.RendererVulkan => "Vulkan",
            GraphicsSettings.RendererNull => "Null",
            _ => key,
        };
    }
}

/// <summary>One player's host-pad slot assignment in Settings → Input.</summary>
public sealed class PlayerPadItem : ObservableObject
{
    private static readonly KeyedOption[] Choices =
    [
        new("-1", "No gamepad"),
        new("0", "Controller 1"),
        new("1", "Controller 2"),
        new("2", "Controller 3"),
        new("3", "Controller 4"),
    ];

    private static readonly KeyedOption[] KindChoices =
    [
        new(XemuControllerKinds.Gamepad, "Xbox Controller"),
        new(XemuControllerKinds.ControllerS, "Xbox Controller S"),
        new(XemuControllerKinds.SteeringWheel, "Steering wheel"),
        new(XemuControllerKinds.LightGun, "Light gun"),
        new(XemuControllerKinds.SteelBattalion, "Steel Battalion controller"),
    ];

    private KeyedOption _selected;
    private KeyedOption _selectedKind;

    /// <summary>Creates an assignment row.</summary>
    /// <param name="player">Player number, 1 to 4.</param>
    /// <param name="slot">Host pad slot, or -1 for none.</param>
    /// <param name="controllerKind">Emulated controller kind for this port.</param>
    public PlayerPadItem(int player, int slot, string? controllerKind = null)
    {
        Label = "Player " + player.ToString(CultureInfo.InvariantCulture);
        _selected = Choices.FirstOrDefault(
            option => int.TryParse(
                          option.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                      && value == slot)
            ?? Choices[0];
        string kind = XemuControllerKinds.Normalize(controllerKind);
        _selectedKind = KindChoices.FirstOrDefault(
            option => string.Equals(option.Key, kind, StringComparison.Ordinal)) ?? KindChoices[0];
    }

    /// <summary>Gets the label shown in the list.</summary>
    public string Label { get; }

    /// <summary>Gets the selectable slots.</summary>
    public IReadOnlyList<KeyedOption> Options { get; } = Choices;

    /// <summary>Gets the selectable emulated controller types.</summary>
    public IReadOnlyList<KeyedOption> KindOptions { get; } = KindChoices;

    /// <summary>Gets or sets the selected slot.</summary>
    public KeyedOption Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    /// <summary>Gets or sets the selected emulated controller type.</summary>
    public KeyedOption SelectedKind
    {
        get => _selectedKind;
        set => SetProperty(ref _selectedKind, value);
    }

    /// <summary>Projects the row back into the persisted slot (-1 for none).</summary>
    public int ToSlot()
    {
        return int.TryParse(_selected.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
            ? slot
            : -1;
    }

    /// <summary>Projects the row back into the persisted controller kind.</summary>
    public string ToControllerKind()
    {
        return XemuControllerKinds.Normalize(_selectedKind.Key);
    }
}

/// <summary>One host controller the settings page can see.</summary>
public sealed class DetectedPadItem
{
    /// <summary>Creates a row from an enumerated backend device.</summary>
    /// <param name="device">Device reported by the active host backend.</param>
    public DetectedPadItem(HostPadDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        DisplayName = "Controller "
            + (device.Slot + 1).ToString(CultureInfo.InvariantCulture)
            + " - "
            + device.Name;
    }

    /// <summary>Gets the display label with the slot and friendly name.</summary>
    public string DisplayName { get; }
}

/// <summary>One configurable shell shortcut row.</summary>
public sealed class ShortcutBindingItem : ObservableObject
{
    private string _keyName;
    private bool _isCapturing;

    /// <summary>Creates a shortcut row.</summary>
    /// <param name="action">Shell shortcut action.</param>
    /// <param name="actionName">Display name for the action.</param>
    /// <param name="keyName">Stored key name.</param>
    /// <param name="capture">Callback that arms key capture for this row.</param>
    /// <param name="reset">Callback that restores this row's default.</param>
    public ShortcutBindingItem(
        ShortcutAction action,
        string actionName,
        string keyName,
        Action<ShortcutBindingItem> capture,
        Action<ShortcutBindingItem> reset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionName);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(reset);
        Action = action;
        ActionName = actionName;
        _keyName = keyName;
        CaptureCommand = new RelayCommand(() => capture(this));
        ResetCommand = new RelayCommand(() => reset(this));
    }

    /// <summary>Gets the shell shortcut action.</summary>
    public ShortcutAction Action { get; }

    /// <summary>Gets the display name for the action.</summary>
    public string ActionName { get; }

    /// <summary>Gets or sets the stored key name.</summary>
    public string KeyName
    {
        get => _keyName;
        set
        {
            if (SetProperty(ref _keyName, value))
            {
                OnPropertyChanged(nameof(KeysDisplay));
            }
        }
    }

    /// <summary>Gets the display text for the shortcut.</summary>
    public string KeysDisplay => _isCapturing
        ? "Press a key..."
        : KeyboardKeys.TryParse(_keyName, out Key key)
            ? KeyboardKeys.Format(key)
            : "Unbound";

    /// <summary>Gets or sets a value indicating whether the next key press binds this row.</summary>
    public bool IsCapturing
    {
        get => _isCapturing;
        set
        {
            if (SetProperty(ref _isCapturing, value))
            {
                OnPropertyChanged(nameof(KeysDisplay));
            }
        }
    }

    /// <summary>Gets the command that starts key capture.</summary>
    public IRelayCommand CaptureCommand { get; }

    /// <summary>Gets the command that restores the default key.</summary>
    public IRelayCommand ResetCommand { get; }
}

/// <summary>One keyboard binding row: an action and its comma-separated keys.</summary>
public sealed class KeyboardBindingItem : ObservableObject
{
    private string _keys;
    private bool _isCapturing;

    /// <summary>Creates a binding row.</summary>
    /// <param name="action">Pad action.</param>
    /// <param name="keys">Stored key list.</param>
    /// <param name="capture">Callback that starts key capture for this row.</param>
    public KeyboardBindingItem(PadAction action, string keys, Action<KeyboardBindingItem> capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        Action = action;
        ActionName = PadActions.DisplayName(action);
        _keys = keys;
        CaptureCommand = new RelayCommand(() => capture(this));
        ClearCommand = new RelayCommand(() =>
        {
            Keys = string.Empty;
            IsCapturing = false;
        });
    }

    /// <summary>Gets the pad action.</summary>
    public PadAction Action { get; }

    /// <summary>Gets the display label for the action.</summary>
    public string ActionName { get; }

    /// <summary>Gets or sets the stored key list.</summary>
    public string Keys
    {
        get => _keys;
        set
        {
            if (SetProperty(ref _keys, value))
            {
                OnPropertyChanged(nameof(KeysDisplay));
            }
        }
    }

    /// <summary>Gets the display text for the binding.</summary>
    public string KeysDisplay => _isCapturing ? "Press a key..." : KeyboardKeys.Describe(_keys);

    /// <summary>Gets or sets a value indicating whether the next key press binds this row.</summary>
    public bool IsCapturing
    {
        get => _isCapturing;
        set
        {
            if (SetProperty(ref _isCapturing, value))
            {
                OnPropertyChanged(nameof(KeysDisplay));
            }
        }
    }

    /// <summary>Gets the command that starts key capture.</summary>
    public IRelayCommand CaptureCommand { get; }

    /// <summary>Gets the command that clears the binding.</summary>
    public IRelayCommand ClearCommand { get; }

    /// <summary>Binds one captured key.</summary>
    /// <param name="key">Captured key.</param>
    public void Capture(Key key)
    {
        Keys = KeyboardKeys.Format(key);
        IsCapturing = false;
    }
}

/// <summary>One Chihiro cabinet binding row: an action and its SDL scancode.</summary>
public sealed class ChihiroBindingItem : ObservableObject
{
    private readonly Func<int> _get;
    private readonly Action<int> _set;
    private bool _isCapturing;

    /// <summary>Creates a cabinet binding row.</summary>
    /// <param name="actionName">Display label.</param>
    /// <param name="get">Reads the current binding.</param>
    /// <param name="set">Stores a new binding.</param>
    /// <param name="capture">Starts key capture for this row.</param>
    public ChihiroBindingItem(
        string actionName,
        Func<int> get,
        Action<int> set,
        Action<ChihiroBindingItem> capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ActionName = actionName;
        _get = get;
        _set = set;
        CaptureCommand = new RelayCommand(() => capture(this));
        ClearCommand = new RelayCommand(() => Reset(0));
    }

    /// <summary>Gets the display label.</summary>
    public string ActionName { get; }

    /// <summary>Gets the current binding.</summary>
    public int Scancode => _get();

    /// <summary>Gets the display text for the binding.</summary>
    public string KeysDisplay => _isCapturing ? "Press a key..." : ChihiroKeys.Describe(_get());

    /// <summary>Gets or sets a value indicating whether the next key press binds this row.</summary>
    public bool IsCapturing
    {
        get => _isCapturing;
        set
        {
            if (SetProperty(ref _isCapturing, value))
            {
                OnPropertyChanged(nameof(KeysDisplay));
            }
        }
    }

    /// <summary>Gets the command that starts key capture.</summary>
    public IRelayCommand CaptureCommand { get; }

    /// <summary>Gets the command that clears the binding.</summary>
    public IRelayCommand ClearCommand { get; }

    /// <summary>Stores a captured physical key.</summary>
    /// <param name="key">Captured key.</param>
    public void Capture(PhysicalKey key)
    {
        int scancode = ChihiroKeys.ToScancode(key);
        if (scancode != 0)
        {
            _set(scancode);
            OnPropertyChanged(nameof(KeysDisplay));
        }

        IsCapturing = false;
    }

    /// <summary>Sets a binding directly.</summary>
    /// <param name="scancode">SDL scancode, mouse binding or 0.</param>
    public void Reset(int scancode)
    {
        _set(scancode);
        IsCapturing = false;
        OnPropertyChanged(nameof(KeysDisplay));
    }
}

/// <summary>One Chihiro gamepad button row: an action and its SDL source.</summary>
public sealed class ChihiroGamepadBindingItem : ObservableObject
{
    private readonly Func<int> _get;
    private readonly Action<int> _set;
    private KeyedOption _selectedSource;

    /// <summary>Creates a cabinet gamepad binding row.</summary>
    /// <param name="actionName">Display label.</param>
    /// <param name="get">Reads the current binding.</param>
    /// <param name="set">Stores a new binding.</param>
    /// <param name="sources">Selectable sources.</param>
    public ChihiroGamepadBindingItem(
        string actionName,
        Func<int> get,
        Action<int> set,
        IReadOnlyList<KeyedOption> sources)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
        {
            throw new ArgumentException("At least one source is required.", nameof(sources));
        }

        ActionName = actionName;
        Sources = sources;
        _get = get;
        _set = set;
        _selectedSource = sources.FirstOrDefault(
            option => string.Equals(option.Key, get().ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            ?? sources[0];
    }

    /// <summary>Gets the display label.</summary>
    public string ActionName { get; }

    /// <summary>Gets the selectable sources.</summary>
    public IReadOnlyList<KeyedOption> Sources { get; }

    /// <summary>Gets or sets the selected source.</summary>
    public KeyedOption SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (ReferenceEquals(value, null) || !SetProperty(ref _selectedSource, value))
            {
                return;
            }

            _ = int.TryParse(value.Key, NumberStyles.None,
                CultureInfo.InvariantCulture, out int code);
            _set(code);
        }
    }

    /// <summary>Reloads the selected source from the underlying settings.</summary>
    public void Refresh()
    {
        string code = _get().ToString(CultureInfo.InvariantCulture);
        SelectedSource = Sources.FirstOrDefault(
            option => string.Equals(option.Key, code, StringComparison.Ordinal)) ?? Sources[0];
        OnPropertyChanged(nameof(SelectedSource));
    }
}

/// <summary>One gamepad binding row: an action and its physical gamepad and mouse sources.</summary>
public sealed class GamepadBindingItem : ObservableObject
{
    private KeyedOption _selectedSource;
    private KeyedOption _selectedMouseSource;

    /// <summary>Creates a gamepad binding row.</summary>
    /// <param name="action">Pad action.</param>
    /// <param name="source">Bound gamepad source.</param>
    /// <param name="sources">Selectable gamepad sources.</param>
    /// <param name="mouseSources">Selectable mouse button sources.</param>
    /// <param name="mouseButton">Bound mouse button name, or empty for none.</param>
    public GamepadBindingItem(
        PadAction action,
        GamepadSource source,
        IReadOnlyList<KeyedOption> sources,
        IReadOnlyList<KeyedOption> mouseSources,
        string mouseButton)
    {
        Action = action;
        ActionName = PadActions.DisplayName(action);
        Sources = sources;
        MouseSources = mouseSources;
        _selectedSource = sources.FirstOrDefault(option => string.Equals(option.Key, source.ToString(), StringComparison.Ordinal))
            ?? sources[0];
        _selectedMouseSource = mouseSources.FirstOrDefault(option =>
                                   string.Equals(option.Key, mouseButton, StringComparison.OrdinalIgnoreCase))
                               ?? mouseSources[0];
    }

    /// <summary>Gets the pad action.</summary>
    public PadAction Action { get; }

    /// <summary>Gets the display label for the action.</summary>
    public string ActionName { get; }

    /// <summary>Gets the selectable gamepad sources.</summary>
    public IReadOnlyList<KeyedOption> Sources { get; }

    /// <summary>Gets the selectable mouse button sources.</summary>
    public IReadOnlyList<KeyedOption> MouseSources { get; }

    /// <summary>Gets or sets the selected gamepad source.</summary>
    public KeyedOption SelectedSource
    {
        get => _selectedSource;
        set => SetProperty(ref _selectedSource, value);
    }

    /// <summary>Gets or sets the selected mouse button source.</summary>
    public KeyedOption SelectedMouseSource
    {
        get => _selectedMouseSource;
        set => SetProperty(ref _selectedMouseSource, value);
    }
}

/// <summary>A library folder row with a remove command.</summary>
public sealed class LibraryFolderItem
{
    /// <summary>Creates a folder row.</summary>
    public LibraryFolderItem(string path, Action<string> remove)
    {
        Path = path;
        RemoveCommand = new RelayCommand(() => remove(Path));
    }

    /// <summary>Gets the folder path.</summary>
    public string Path { get; }

    /// <summary>Gets the remove command.</summary>
    public IRelayCommand RemoveCommand { get; }
}

/// <summary>Settings page: firmware, storage, session, xemu core options, appearance, and library.</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    /// <summary>Gets the community mods card title.</summary>
    public string CommunityModsTitle { get; } = "Community mods";

    /// <summary>Gets the community mods help text.</summary>
    public string CommunityModsHint { get; } = "The core reads optional user-supplied .ips and .JMP patches for default.xbe plus mod.txt and files/ overlays from the mods folder when a title starts. Put each mod under mods/<TITLEID>.<version>/ or mods/<TITLEID>/; XGrid never bundles or downloads mods. Untouched files stay mapped to the original disc, and patches apply before the title boots.";

    /// <summary>Gets the mods folder button label.</summary>
    public string ModsFolderLabel { get; } = "Mods folder";

    /// <summary>Gets the mods folder button tooltip.</summary>
    public string OpenModsFolderToolTip { get; } = "Show the folder that holds user-supplied community mods";

    [ObservableProperty]
    private string _biosPath = string.Empty;

    [ObservableProperty]
    private string _mcpxRomPath = string.Empty;

    [ObservableProperty]
    private string _eepromPath = string.Empty;

    [ObservableProperty]
    private string _hddPath = string.Empty;

    [ObservableProperty]
    private string _dvdPath = string.Empty;

    [ObservableProperty]
    private bool _chihiroEnabled;

    [ObservableProperty]
    private string _chihiroFirmwareDirectory = string.Empty;

    [ObservableProperty]
    private bool _chihiroLinkEnabled;

    [ObservableProperty]
    private int _chihiroLinkCabinets = 2;

    [ObservableProperty]
    private int _chihiroLinkCabinet = 1;

    [ObservableProperty]
    private string _chihiroLinkHost = string.Empty;

    [ObservableProperty]
    private int _chihiroLinkPort = 9100;

    [ObservableProperty]
    private bool _chihiroConverting;

    [ObservableProperty]
    private string _chihiroConvertStatus = string.Empty;

    [ObservableProperty]
    private int _ramMb = 64;

    [ObservableProperty]
    private bool _skipBootAnimation;

    [ObservableProperty]
    private bool _hardFpu = true;

    [ObservableProperty]
    private bool _cacheShaders = true;

    [ObservableProperty]
    private KeyedOption? _selectedCpuClock;

    /// <summary>Gets the CPU clock cap choices.</summary>
    public IReadOnlyList<KeyedOption> CpuClockOptions { get; } =
    [
        new(XemuCpuClock.Off, "Off (uncapped)"),
        new(XemuCpuClock.Stock, "Stock Xbox (733 MHz)"),
        new(XemuCpuClock.Boost, "1.4 GHz (modded)"),
    ];

    [ObservableProperty]
    private int _mediaReadahead = EmulatorSettings.DefaultMediaReadahead;

    [ObservableProperty]
    private bool _gdbEnabled;

    [ObservableProperty]
    private int _gdbPort = DeveloperSettings.DefaultGdbPort;

    [ObservableProperty]
    private bool _gdbStartPaused;

    [ObservableProperty]
    private bool _gdbAllowRemote;

    [ObservableProperty]
    private string _symbolXbePath = string.Empty;

    [ObservableProperty]
    private string _symbolFilePath = string.Empty;

    [ObservableProperty]
    private string _symbolStatusText = "Choose an XBE and a symbol file.";

    [ObservableProperty]
    private string _symbolScript = string.Empty;

    [ObservableProperty]
    private string _gdbConnectionState = "Core is not running.";

    private readonly DispatcherTimer _gdbStatusTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private readonly DispatcherTimer _inputTestTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    /// <summary>Gets the bind address shown in the Developer settings.</summary>
    public string GdbBindAddress => GdbAllowRemote ? "0.0.0.0" : "127.0.0.1";

    /// <summary>Gets the stub endpoint shown in the Developer settings.</summary>
    public string GdbEndpoint => GdbBindAddress + ":" + GdbPort.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets the configured stub status.</summary>
    public string GdbStatusText => !GdbEnabled
        ? "Disabled. The core does not open a debugger port."
        : $"Configured for {GdbEndpoint}. {GdbConnectionState}";

    /// <summary>Gets the gdb command that connects to the configured stub.</summary>
    public string GdbCommand => "gdb -ex \"target remote "
        + (GdbAllowRemote ? "<this-host>" : "127.0.0.1")
        + ":" + GdbPort.ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary>Gets the loopback or remote-access warning.</summary>
    public string GdbRemoteNote => GdbAllowRemote
        ? "Remote access is enabled. The stub is reachable from the local network; use it only on a trusted network."
        : "Loopback only. Enable remote access only when a debugger on another machine needs it.";

    partial void OnGdbEnabledChanged(bool value)
    {
        _ = value;
        NotifyGdbTextChanged();
    }

    partial void OnGdbPortChanged(int value)
    {
        _ = value;
        NotifyGdbTextChanged();
        if (SymbolXbePath.Length > 0 && SymbolFilePath.Length > 0)
        {
            BuildSymbolScript();
        }
    }

    partial void OnGdbStartPausedChanged(bool value)
    {
        _ = value;
        NotifyGdbTextChanged();
    }

    partial void OnGdbAllowRemoteChanged(bool value)
    {
        _ = value;
        NotifyGdbTextChanged();
    }

    partial void OnGdbConnectionStateChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(GdbStatusText));
    }

    private void NotifyGdbTextChanged()
    {
        OnPropertyChanged(nameof(GdbBindAddress));
        OnPropertyChanged(nameof(GdbEndpoint));
        OnPropertyChanged(nameof(GdbStatusText));
        OnPropertyChanged(nameof(GdbCommand));
        OnPropertyChanged(nameof(GdbRemoteNote));
        RefreshGdbConnectionState();
    }

    private void RefreshGdbConnectionState()
    {
        if (!GdbEnabled)
        {
            GdbConnectionState = "Core is not running.";
            return;
        }

        if (!Shell.IsRunning)
        {
            GdbConnectionState = "Core is not running.";
            return;
        }

        GdbConnectionState = GdbStubProbe.Probe(GdbPort) switch
        {
            GdbStubState.Attached => "Debugger attached.",
            GdbStubState.Listening => "Listening; no debugger attached.",
            _ => "Core is starting or the port is closed.",
        };
    }

    /// <summary>Reads the selected XBE and builds the symbol-loading script.</summary>
    [RelayCommand]
    private void BuildSymbolScript()
    {
        SymbolScript = string.Empty;
        if (string.IsNullOrWhiteSpace(SymbolXbePath))
        {
            SymbolStatusText = "Choose an XBE file.";
            return;
        }

        XbeSymbolLayout layout;
        try
        {
            layout = XbeSymbolLayout.Load(SymbolXbePath);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            SymbolStatusText = "The XBE could not be read: " + exception.Message;
            return;
        }

        if (string.IsNullOrWhiteSpace(SymbolFilePath))
        {
            SymbolStatusText = layout.Describe() + " Choose the symbol file.";
            return;
        }

        if (!File.Exists(SymbolFilePath))
        {
            SymbolStatusText = layout.Describe() + " The symbol file does not exist.";
            return;
        }

        SymbolScript = layout.CreateGdbScript(SymbolFilePath, "127.0.0.1", GdbPort);
        SymbolStatusText = layout.Describe() + " The script targets 127.0.0.1:"
            + GdbPort.ToString(CultureInfo.InvariantCulture) + ".";
    }

    /// <summary>Picks the XBE whose section addresses feed the gdb script.</summary>
    [RelayCommand]
    private async Task BrowseSymbolXbeAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose the XBE to map",
            FileDialogService.XbeTypes);
        if (path is null)
        {
            return;
        }

        SymbolXbePath = path;
        BuildSymbolScript();
    }

    /// <summary>Picks the symbol file from the same build as the XBE.</summary>
    [RelayCommand]
    private async Task BrowseSymbolFileAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose the homebrew build's symbol file",
            FileDialogService.SymbolTypes);
        if (path is null)
        {
            return;
        }

        SymbolFilePath = path;
        BuildSymbolScript();
    }

    /// <summary>Copies the generated gdb script to the clipboard.</summary>
    [RelayCommand]
    private async Task CopySymbolScriptAsync()
    {
        if (SymbolScript.Length == 0)
        {
            return;
        }

        await Shell.Dialogs.CopyTextAsync(SymbolScript);
        SymbolStatusText = "Symbol script copied to the clipboard.";
    }

    [ObservableProperty]
    private bool _powerOnAtStartup;

    [ObservableProperty]
    private bool _stayOpenAfterPowerOff = true;

    [ObservableProperty]
    private bool _saveStateOnExit;

    [ObservableProperty]
    private bool _resumeStateOnStart;

    [ObservableProperty]
    private bool _autoSaveStateOnPause;

    [ObservableProperty]
    private int _autoSaveStateIntervalMinutes;

    [ObservableProperty]
    private bool _applyPatches = true;

    [ObservableProperty]
    private KeyedOption? _selectedFilter;

    [ObservableProperty]
    private string _xemuCorePath = string.Empty;

    [ObservableProperty]
    private KeyedOption? _selectedCoreSelection;

    [ObservableProperty]
    private string _coreAvailabilityText = string.Empty;

    /// <summary>Gets the global core choices offered by Settings.</summary>
    public IReadOnlyList<KeyedOption> CoreSelectionOptions { get; } =
    [
        new(EmulatorSettings.CoreSelectionPrimary, EmulatorSettings.LleCoreLabel),
        new(EmulatorSettings.CoreSelectionSecondary, EmulatorSettings.HleCoreLabel),
        new(EmulatorSettings.CoreSelectionExplicit, "Explicit core binary"),
    ];

    /// <summary>Gets a value indicating whether the explicit path field is active.</summary>
    public bool IsExplicitCoreSelection => string.Equals(
        SelectedCoreSelection?.Key,
        EmulatorSettings.CoreSelectionExplicit,
        StringComparison.Ordinal);

    [ObservableProperty]
    private AccentOption? _selectedAccent;

    [ObservableProperty]
    private KeyedOption? _selectedLanguage;

    [ObservableProperty]
    private KeyedOption? _selectedTheme;

    [ObservableProperty]
    private KeyedOption? _selectedUiScale;

    [ObservableProperty]
    private int _selectedSectionIndex;

    [ObservableProperty]
    private bool _couchLayout;

    [ObservableProperty]
    private bool _pauseWhenMinimized;

    [ObservableProperty]
    private bool _pauseWhenUnfocused;

    [ObservableProperty]
    private bool _preventDisplaySleep;

    [ObservableProperty]
    private bool _enableTrayIcon;

    [ObservableProperty]
    private bool _minimizeToTray;

    [ObservableProperty]
    private bool _closeToTray;

    [ObservableProperty]
    private bool _discordRichPresence;

    [ObservableProperty]
    private bool _enableGameMode;

    private readonly bool _linuxHost = OperatingSystem.IsLinux();

    /// <summary>Gets a value indicating whether the host is Linux (GameMode rows are shown there).</summary>
    public bool IsLinuxHost => _linuxHost;

    [ObservableProperty]
    private KeyedOption? _selectedNetworkProfile;

    [ObservableProperty]
    private string _insigniaPrimaryDns = NetworkSettings.DefaultInsigniaPrimaryDns;

    [ObservableProperty]
    private string _insigniaSecondaryDns = NetworkSettings.DefaultInsigniaSecondaryDns;

    [ObservableProperty]
    private string _pcapInterface = string.Empty;

    [ObservableProperty]
    private string _natForwardPorts = string.Empty;

    [ObservableProperty]
    private string _insigniaStatusText = string.Empty;

    [ObservableProperty]
    private string _insigniaDnsValidationText = string.Empty;

    [ObservableProperty]
    private string _insigniaDhcpStatus = "Guest DHCP: run the test to check the profile.";

    [ObservableProperty]
    private string _insigniaDnsStatus = "DNS: run the test to query the resolver.";

    [ObservableProperty]
    private string _insigniaTcpStatus = "TCP: run the test to check reachability.";

    [ObservableProperty]
    private bool _isTestingInsignia;

    [ObservableProperty]
    private string _shortcutStatusText = "Click a shortcut, then press the new key. Esc cancels.";

    private ShortcutSettings _shortcutDraft = new();

    [ObservableProperty]
    private double _leftDeadZone = GamepadMappingOptions.DefaultLeftDeadZonePercent;

    [ObservableProperty]
    private double _rightDeadZone = GamepadMappingOptions.DefaultRightDeadZonePercent;

    [ObservableProperty]
    private double _triggerThreshold = GamepadMappingOptions.DefaultTriggerThresholdPercent;

    [ObservableProperty]
    private bool _invertLeftY;

    [ObservableProperty]
    private bool _invertRightY;

    [ObservableProperty]
    private bool _swapSticks;

    [ObservableProperty]
    private bool _swapFaceButtons;

    [ObservableProperty]
    private bool _leftStickSquare;

    [ObservableProperty]
    private bool _rightStickSquare;

    [ObservableProperty]
    private KeyedOption? _selectedMouseStick;

    [ObservableProperty]
    private double _mouseSensitivity = GamepadMappingOptions.DefaultMouseSensitivityPercent;

    [ObservableProperty]
    private KeyedOption? _selectedRenderer;

    private static readonly KeyedOption[] AllPresentModeOptions =
    [
        new(GraphicsSettings.PresentModeAuto, "Auto (follow Vertical sync)"),
        new(GraphicsSettings.PresentModeVsync, "VSync (FIFO)"),
        new(GraphicsSettings.PresentModeMailbox, "Mailbox"),
        new(GraphicsSettings.PresentModeImmediate, "Immediate"),
        new(GraphicsSettings.PresentModeVrr, "VRR (driver-paced)"),
    ];

    private static readonly KeyedOption[] Core2PresentModeOptions =
    [
        new(GraphicsSettings.PresentModeAuto, "Auto (follow Vertical sync)"),
        new(GraphicsSettings.PresentModeVsync, "VSync (FIFO)"),
    ];

    private static readonly KeyedOption[] AllNetworkProfileOptions =
    [
        new(NetworkSettings.ProfileDefault, "Default (core NAT, no DNS override)"),
        new(NetworkSettings.ProfileInsignia, "Xbox Live (Insignia)"),
        new(NetworkSettings.ProfileLan, "LAN adapter (pcap)"),
    ];

    private static readonly KeyedOption[] Core2NetworkProfileOptions =
    [
        new(NetworkSettings.ProfileDefault, "Default (core NAT, no DNS override)"),
        new(NetworkSettings.ProfileInsignia, "Xbox Live (Insignia)"),
    ];

    private static readonly KeyedOption[] Core2LanNetworkProfileOptions =
    [
        new(NetworkSettings.ProfileDefault, "Default (core NAT, no DNS override)"),
        new(NetworkSettings.ProfileInsignia, "Xbox Live (Insignia)"),
        new(NetworkSettings.ProfileLan, "LAN (UDP broadcast)"),
    ];

    private IReadOnlyList<KeyedOption> _rendererOptions = [];
    private IReadOnlyList<KeyedOption> _audioBackendOptions = [];
    private IReadOnlyList<int> _ramOptions = [64, 128, 256];
    private IReadOnlyList<KeyedOption> _filterOptions = [];
    private IReadOnlyList<KeyedOption> _presentModeOptions = AllPresentModeOptions;
    private IReadOnlyList<KeyedOption> _networkProfileOptions = AllNetworkProfileOptions;
    private IReadOnlyList<KeyedOption> _communicatorSlotOptions = AllCommunicatorSlotOptions;
    private CoreCapabilities? _coreCapabilities;
    private CoreFeatureSet _coreFeatures = CoreFeatureSet.Unknown;
    private RendererState _rendererState = RendererState.Unknown;
    private bool _loadingAudioSettings;
    private string? _lastAudioBackend;

    [ObservableProperty]
    private int _surfaceScale = 1;

    [ObservableProperty]
    private int _brightness;

    [ObservableProperty]
    private int _contrast;

    [ObservableProperty]
    private int _saturation;

    [ObservableProperty]
    private int _gamma = 100;

    [ObservableProperty]
    private bool _integerScale;

    [ObservableProperty]
    private int _overscan;

    [ObservableProperty]
    private int _cropLeft;

    [ObservableProperty]
    private int _cropRight;

    [ObservableProperty]
    private int _cropTop;

    [ObservableProperty]
    private int _cropBottom;

    [ObservableProperty]
    private bool _graphicsFxaa;

    [ObservableProperty]
    private string _shaderPreset = string.Empty;

    [ObservableProperty]
    private string _shaderPresetParams = string.Empty;

    [ObservableProperty]
    private string _shaderRuntimePath = string.Empty;

    [ObservableProperty]
    private string _preferredVulkanDevice = string.Empty;

    [ObservableProperty]
    private KeyedOption? _selectedAnisotropy;

    [ObservableProperty]
    private KeyedOption? _selectedDownsample;

    [ObservableProperty]
    private KeyedOption? _selectedFiltering;

    [ObservableProperty]
    private KeyedOption? _selectedStartupSize;

    [ObservableProperty]
    private bool _graphicsVSync;

    /// <summary>Gets the Vulkan presentation mode choices for the selected core.</summary>
    public IReadOnlyList<KeyedOption> PresentModeOptions
    {
        get => _presentModeOptions;
        private set => SetProperty(ref _presentModeOptions, value);
    }

    [ObservableProperty]
    private KeyedOption? _selectedPresentMode;

    /// <summary>Gets the HDR output formats.</summary>
    public IReadOnlyList<KeyedOption> HdrFormatOptions { get; } =
    [
        new KeyedOption(GraphicsSettings.HdrFormatHdr10, "HDR10 (10-bit PQ)"),
        new KeyedOption(GraphicsSettings.HdrFormatScRgb, "scRGB (16-bit linear)"),
    ];

    /// <summary>Gets the HDR paper-white choices in nits.</summary>
    public IReadOnlyList<KeyedOption> HdrPaperWhiteOptions { get; } =
    [
        new KeyedOption("0", "Auto (match display)"),
        new KeyedOption("100", "100 nits"),
        new KeyedOption("200", "200 nits"),
        new KeyedOption("300", "300 nits"),
        new KeyedOption("500", "500 nits"),
        new KeyedOption("1000", "1000 nits"),
    ];

    /// <summary>Gets the HDR peak-white choices in nits.</summary>
    public IReadOnlyList<KeyedOption> HdrPeakOptions { get; } =
    [
        new KeyedOption("600", "600 nits"),
        new KeyedOption("1000", "1000 nits"),
        new KeyedOption("1500", "1500 nits"),
        new KeyedOption("2000", "2000 nits"),
    ];

    /// <summary>Gets the HDR highlight tone-map choices.</summary>
    public IReadOnlyList<KeyedOption> HdrToneMapOptions { get; } =
    [
        new KeyedOption(GraphicsSettings.ToneMapClip, "Clip at peak"),
        new KeyedOption(GraphicsSettings.ToneMapSoft, "Soft roll-off"),
    ];

    [ObservableProperty]
    private bool _graphicsHdr;

    [ObservableProperty]
    private string _hdrStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasHdrStatus;

    [ObservableProperty]
    private KeyedOption? _selectedHdrFormat;

    [ObservableProperty]
    private KeyedOption? _selectedHdrPaperWhite;

    [ObservableProperty]
    private KeyedOption? _selectedHdrPeak;

    [ObservableProperty]
    private KeyedOption? _selectedHdrToneMap;

    [ObservableProperty]
    private KeyedOption? _selectedFrameRateLimit;

    [ObservableProperty]
    private bool _frameSkip = true;

    [ObservableProperty]
    private bool _fullscreenOnStartup;

    [ObservableProperty]
    private bool _fullscreenExclusive;

    [ObservableProperty]
    private KeyedOption? _selectedAspectRatio;

    [ObservableProperty]
    private KeyedOption? _selectedFit;

    [ObservableProperty]
    private KeyedOption? _selectedAvPack;

    [ObservableProperty]
    private bool _highPriorityCore;

    [ObservableProperty]
    private int _recordingFps = RecordingSettings.DefaultFps;

    [ObservableProperty]
    private int _recordingQuality = RecordingSettings.DefaultQuality;

    [ObservableProperty]
    private KeyedOption? _selectedRecordingEncoder;

    private static readonly KeyedOption[] AllRecordingEncoderOptions =
    [
        new KeyedOption(RecordingEncoders.Auto, "Automatic (hardware first)"),
        new KeyedOption(RecordingEncoders.Hardware, "Hardware (auto-detect)"),
        new KeyedOption(RecordingEncoders.Software, "Software (x264)"),
        new KeyedOption(RecordingEncoders.Nvenc, "NVENC"),
        new KeyedOption(RecordingEncoders.Amf, "AMF"),
        new KeyedOption(RecordingEncoders.Qsv, "Quick Sync (QSV)"),
        new KeyedOption(RecordingEncoders.VideoToolbox, "VideoToolbox"),
        new KeyedOption(RecordingEncoders.Av1, "AV1 (hardware)"),
    ];

    private static readonly KeyedOption[] Core2RecordingEncoderOptions =
    [
        new KeyedOption(RecordingEncoders.Auto, "MJPEG AVI (HLE)"),
    ];

    private IReadOnlyList<KeyedOption> _recordingEncoderOptions = AllRecordingEncoderOptions;

    /// <summary>Gets the selectable core recording encoders.</summary>
    public IReadOnlyList<KeyedOption> RecordingEncoderOptions => _recordingEncoderOptions;

    /// <summary>Gets the heading of the recording encoder row.</summary>
    public string RecordingEncoderHeading =>
        _coreFeatures.IsSecondaryCore && _coreFeatures.SupportsRecording
            ? "Video encoder"
            : "Hardware encoder";

    /// <summary>Gets the hint under the recording encoder row.</summary>
    public string RecordingEncoderHint =>
        _coreFeatures.IsSecondaryCore && _coreFeatures.SupportsRecording
            ? "HLE (High Level Emulation Core) records MJPEG AVI with 48 kHz stereo PCM audio. Frame rate and quality still apply."
            : "Encoder preference for new recordings. Hardware falls back to software when unavailable.";

    /// <summary>Gets the description shown at the top of the recording card.</summary>
    public string RecordingFormatHint =>
        _coreFeatures.IsSecondaryCore && _coreFeatures.SupportsRecording
            ? "The core captures its game picture as MJPEG AVI with 48 kHz stereo PCM audio. The shell never receives or processes the frames."
            : "The core captures its final composed picture and writes an MP4 video. The shell never receives or processes the frames.";

    [ObservableProperty]
    private KeyedOption? _selectedEepromRegion;

    [ObservableProperty]
    private KeyedOption? _selectedEepromLanguage;

    [ObservableProperty]
    private KeyedOption? _selectedEepromVideoStandard;

    [ObservableProperty]
    private KeyedOption? _selectedEepromVideoAspect;

    [ObservableProperty]
    private KeyedOption? _selectedEepromVideo480p;

    [ObservableProperty]
    private KeyedOption? _selectedEepromVideo720p;

    [ObservableProperty]
    private KeyedOption? _selectedEepromVideo1080i;

    [ObservableProperty]
    private KeyedOption? _selectedEepromVideoPal60;

    [ObservableProperty]
    private KeyedOption? _selectedEepromAudioMode;

    [ObservableProperty]
    private KeyedOption? _selectedEepromAudioAc3;

    [ObservableProperty]
    private KeyedOption? _selectedEepromAudioDts;

    [ObservableProperty]
    private KeyedOption? _selectedEepromDvdRegion;

    /// <summary>
    /// Gets a value indicating whether the selected AV pack is VGA, which can
    /// leave some titles with no picture.
    /// </summary>
    public bool IsAvPackVga =>
        string.Equals(SelectedAvPack?.Key, "vga", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _useDsp = true;

    [ObservableProperty]
    private bool _useDspJit;

    [ObservableProperty]
    private bool _hrtf = true;

    [ObservableProperty]
    private bool _audioSurround;

    [ObservableProperty]
    private double _volumeLimit = 1.0;

    [ObservableProperty]
    private int _voiceWorkers;

    [ObservableProperty]
    private KeyedOption? _selectedAudioBackend;

    /// <summary>Creates the settings page with a draft loaded from the shell configuration.</summary>
    public SettingsViewModel(MainWindowViewModel shell)
        : base(shell)
    {
        FilterOptions = [.. XemuPresentationFilter.All.Select(item => new KeyedOption(item.Key, item.Label))];
        GamepadSourceOptions =
        [
            .. GamepadSources.All.Select(source => new KeyedOption(source.ToString(), GamepadSources.DisplayName(source))),
        ];
        RendererOptions = [.. RendererChoices.Keys(null).Select(key => new KeyedOption(key, RendererChoices.Label(key)))];
        FilteringOptions =
        [
            new KeyedOption(GraphicsSettings.FilterLinear, "Linear"),
            new KeyedOption(GraphicsSettings.FilterNearest, "Nearest"),
        ];
        AnisotropyOptions =
        [
            .. GraphicsSettings.AnisotropyOptions.Select(value => new KeyedOption(
                value.ToString(CultureInfo.InvariantCulture),
                value == 0
                    ? "Off (guest request)"
                    : value.ToString(CultureInfo.InvariantCulture) + "x")),
        ];
        DownsampleOptions =
        [
            .. GraphicsSettings.DownsampleOptions.Select(value => new KeyedOption(
                value.ToString(CultureInfo.InvariantCulture),
                value == 0
                    ? "Off"
                    : value.ToString(CultureInfo.InvariantCulture) + "x")),
        ];
        StartupSizeOptions =
        [
            .. GraphicsSettings.StartupSizes.Select(size => new KeyedOption(size, size)),
        ];
        FrameRateLimitOptions =
        [
            .. GraphicsSettings.FrameRateLimits.Select(limit => new KeyedOption(
                limit.ToString(CultureInfo.InvariantCulture),
                limit == GraphicsSettings.FrameRateLimitAuto
                    ? "Auto (display refresh)"
                    : limit == 0
                        ? "Unlimited"
                        : limit.ToString(CultureInfo.InvariantCulture) + " fps")),
        ];
        AspectRatioOptions =
        [
            new KeyedOption("auto", "Auto"),
            new KeyedOption("native", "Native"),
            new KeyedOption("4x3", "4:3"),
            new KeyedOption("16x9", "16:9"),
        ];
        FitOptions =
        [
            new KeyedOption("scale", "Scale"),
            new KeyedOption("center", "Center"),
            new KeyedOption("stretch", "Stretch"),
        ];
        AvPackOptions =
        [
            .. GraphicsSettings.AvPacks.Select(pack => new KeyedOption(pack, pack)),
        ];
        foreach (AccentPalette palette in AccentPalette.All)
        {
            AccentOptions.Add(new AccentOption(palette));
        }

        InputTest = new InputTestViewModel(shell.ReadInputPreview, shell.TryPulseRumble);
        SelectedMouseStick = InputChoices.MouseStickOptions[0];
        LoadFrom(shell.Config);
        TitleOverrides.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTitleOverrides));
        _gdbStatusTimer.Tick += (_, _) =>
        {
            if (IsActive)
            {
                RefreshGdbConnectionState();
            }
        };
        _gdbStatusTimer.Start();
        _inputTestTimer.Tick += (_, _) =>
        {
            if (IsActive)
            {
                InputTest.Refresh(TriggerThreshold);
            }
        };
        _inputTestTimer.Start();
        BuildSymbolScript();
    }

    /// <summary>Gets the guest RAM choices for the selected core.</summary>
    public IReadOnlyList<int> RamOptions
    {
        get => _ramOptions;
        private set => SetProperty(ref _ramOptions, value);
    }

    /// <summary>Gets the selectable presentation filters for the selected core.</summary>
    public IReadOnlyList<KeyedOption> FilterOptions
    {
        get => _filterOptions;
        private set => SetProperty(ref _filterOptions, value);
    }

    /// <summary>Gets the selectable gamepad sources.</summary>
    public IReadOnlyList<KeyedOption> GamepadSourceOptions { get; }

    /// <summary>Gets the selectable mouse stick targets.</summary>
    public IReadOnlyList<KeyedOption> MouseStickOptions { get; } = InputChoices.MouseStickOptions;

    /// <summary>Gets the selectable mouse button bindings for one action.</summary>
    public IReadOnlyList<KeyedOption> MouseButtonOptions { get; } = InputChoices.MouseButtonOptions;

    /// <summary>Gets the selectable core renderers.</summary>
    public IReadOnlyList<KeyedOption> RendererOptions
    {
        get => _rendererOptions;
        private set => SetProperty(ref _rendererOptions, value);
    }

    /// <summary>Gets the hint under the renderer row, describing the core's build.</summary>
    public string RendererHint => RendererChoices.Hint(_coreCapabilities, _rendererState);

    /// <summary>Gets the selectable internal surface scales.</summary>
    public IReadOnlyList<int> SurfaceScaleOptions { get; } = [1, 2, 3, 4, 5, 6, 8];

    /// <summary>Gets the selectable core texture filters.</summary>
    public IReadOnlyList<KeyedOption> FilteringOptions { get; }

    /// <summary>Gets the selectable host anisotropic filtering multipliers.</summary>
    public IReadOnlyList<KeyedOption> AnisotropyOptions { get; }

    /// <summary>Gets the selectable downsampling targets.</summary>
    public IReadOnlyList<KeyedOption> DownsampleOptions { get; }

    /// <summary>Gets the selectable presentation frame-rate limits.</summary>
    public IReadOnlyList<KeyedOption> FrameRateLimitOptions { get; }

    /// <summary>Gets the selectable core window sizes.</summary>
    public IReadOnlyList<KeyedOption> StartupSizeOptions { get; }

    /// <summary>Gets the selectable aspect-ratio modes.</summary>
    public IReadOnlyList<KeyedOption> AspectRatioOptions { get; }

    /// <summary>Gets the selectable fit modes.</summary>
    public IReadOnlyList<KeyedOption> FitOptions { get; }

    /// <summary>Gets the selectable AV packs.</summary>
    public IReadOnlyList<KeyedOption> AvPackOptions { get; }

    /// <summary>Gets the selectable EEPROM regions.</summary>
    public IReadOnlyList<KeyedOption> EepromRegionOptions { get; } =
    [
        new KeyedOption(EepromSettings.RegionAuto, "Auto (disc)"),
        new KeyedOption(EepromSettings.RegionNorthAmerica, "North America"),
        new KeyedOption(EepromSettings.RegionJapan, "Japan"),
        new KeyedOption(EepromSettings.RegionEurope, "Europe / Australia"),
    ];

    /// <summary>Gets the selectable EEPROM languages.</summary>
    public IReadOnlyList<KeyedOption> EepromLanguageOptions { get; } =
    [
        new KeyedOption(EepromSettings.LanguageAuto, "Auto (UI language)"),
        new KeyedOption(EepromSettings.LanguageEnglish, "English"),
        new KeyedOption(EepromSettings.LanguageJapanese, "Japanese"),
        new KeyedOption(EepromSettings.LanguageGerman, "German"),
        new KeyedOption(EepromSettings.LanguageFrench, "French"),
        new KeyedOption(EepromSettings.LanguageSpanish, "Spanish"),
        new KeyedOption(EepromSettings.LanguageItalian, "Italian"),
        new KeyedOption(EepromSettings.LanguageKorean, "Korean"),
        new KeyedOption(EepromSettings.LanguageChinese, "Chinese"),
        new KeyedOption(EepromSettings.LanguagePortuguese, "Portuguese"),
    ];

    /// <summary>Gets the selectable EEPROM video standards.</summary>
    public IReadOnlyList<KeyedOption> EepromVideoStandardOptions { get; } =
    [
        new KeyedOption(EepromSettings.VideoAuto, "Auto (region)"),
        new KeyedOption(EepromSettings.VideoNtscM, "NTSC-M"),
        new KeyedOption(EepromSettings.VideoNtscJ, "NTSC-J"),
        new KeyedOption(EepromSettings.VideoPalI, "PAL-I"),
        new KeyedOption(EepromSettings.VideoPalM, "PAL-M"),
    ];

    /// <summary>Gets the selectable EEPROM video-aspect options.</summary>
    public IReadOnlyList<KeyedOption> EepromVideoAspectOptions { get; } =
    [
        new KeyedOption(EepromSettings.VideoAspectAuto, "Auto (keep EEPROM)"),
        new KeyedOption(EepromSettings.VideoAspectNormal, "Normal (4:3)"),
        new KeyedOption(EepromSettings.VideoAspectWidescreen, "Widescreen (16:9)"),
        new KeyedOption(EepromSettings.VideoAspectLetterbox, "Letterbox"),
    ];

    /// <summary>Gets the selectable tri-state EEPROM flag options.</summary>
    public IReadOnlyList<KeyedOption> EepromFlagOptions { get; } =
    [
        new KeyedOption(EepromSettings.FlagAuto, "Auto (keep EEPROM)"),
        new KeyedOption(EepromSettings.FlagOn, "On"),
        new KeyedOption(EepromSettings.FlagOff, "Off"),
    ];

    /// <summary>Gets the selectable EEPROM audio-output options.</summary>
    public IReadOnlyList<KeyedOption> EepromAudioModeOptions { get; } =
    [
        new KeyedOption(EepromSettings.AudioModeAuto, "Auto (keep EEPROM)"),
        new KeyedOption(EepromSettings.AudioModeStereo, "Stereo"),
        new KeyedOption(EepromSettings.AudioModeMono, "Mono"),
        new KeyedOption(EepromSettings.AudioModeSurround, "Dolby Surround"),
    ];

    /// <summary>Gets the selectable DVD playback region options.</summary>
    public IReadOnlyList<KeyedOption> EepromDvdRegionOptions { get; } =
    [
        new KeyedOption(EepromSettings.DvdRegionAuto, "Auto (keep EEPROM)"),
        new KeyedOption(EepromSettings.DvdRegionFree, "Free"),
        new KeyedOption(EepromSettings.DvdRegion1, "1 - USA / Canada"),
        new KeyedOption(EepromSettings.DvdRegion2, "2 - Europe / Japan / Middle East"),
        new KeyedOption(EepromSettings.DvdRegion3, "3 - Southeast Asia / South Korea"),
        new KeyedOption(EepromSettings.DvdRegion4, "4 - Latin America / Oceania"),
        new KeyedOption(EepromSettings.DvdRegion5, "5 - Africa / Russia / North Korea"),
        new KeyedOption(EepromSettings.DvdRegion6, "6 - China"),
        new KeyedOption(EepromSettings.DvdRegion7, "7 - Reserved"),
        new KeyedOption(EepromSettings.DvdRegion8, "8 - International venues"),
    ];

    /// <summary>Gets the selectable Chihiro regions.</summary>
    public IReadOnlyList<KeyedOption> ChihiroRegionOptions { get; } =
    [
        new KeyedOption("auto", "Auto"),
        new KeyedOption("jp", "Japan"),
        new KeyedOption("us", "USA"),
        new KeyedOption("ex", "Export"),
    ];

    /// <summary>Gets the selectable Chihiro DIMM sizes.</summary>
    public IReadOnlyList<KeyedOption> ChihiroDimmOptions { get; } =
    [
        new KeyedOption("auto", "Auto"),
        new KeyedOption("128", "128 MB"),
        new KeyedOption("256", "256 MB"),
        new KeyedOption("512", "512 MB"),
        new KeyedOption("1024", "1024 MB"),
    ];

    /// <summary>Gets the selectable Chihiro media-board types.</summary>
    public IReadOnlyList<KeyedOption> ChihiroBoardTypeOptions { get; } =
    [
        new KeyedOption("auto", "Auto"),
        new KeyedOption("type1", "Type 1"),
        new KeyedOption("type3", "Type 3"),
    ];

    /// <summary>Gets the pointer devices reported by the core, plus automatic.</summary>
    public ObservableCollection<KeyedOption> ChihiroPointerOptions { get; } = [];

    /// <summary>Gets the fallback cabinet profiles for unrecognized games.</summary>
    public IReadOnlyList<KeyedOption> ChihiroProfileOptions { get; } =
    [
        new KeyedOption("hotd3", "The House of the Dead III"),
        new KeyedOption("vc3", "Virtua Cop 3"),
        new KeyedOption("gs", "Ghost Squad"),
        new KeyedOption("ctx", "Crazy Taxi High Roller"),
        new KeyedOption("or2", "OutRun 2"),
        new KeyedOption("ok", "Ollie King"),
        new KeyedOption("wmmt2", "Maximum Tune"),
        new KeyedOption("gundam", "Gundam B.O.S."),
    ];

    [ObservableProperty]
    private bool _chihiroFreePlay;

    [ObservableProperty]
    private bool _chihiroForceFeedback;

    [ObservableProperty]
    private int _chihiroFfbStrength = 100;

    [ObservableProperty]
    private bool _chihiroFfbInvert;

    [ObservableProperty]
    private int _chihiroWheelWeight = 40;

    [ObservableProperty]
    private bool _chihiroWheelAutocenter = true;

    [ObservableProperty]
    private int _chihiroWheelAutocenterStrength = 50;

    [ObservableProperty]
    private bool _chihiroPointerDevices;

    [ObservableProperty]
    private KeyedOption? _selectedChihiroPointerP1;

    [ObservableProperty]
    private KeyedOption? _selectedChihiroPointerP2;

    [ObservableProperty]
    private int _chihiroP2AimSpeed = 100;

    /// <summary>Gets the selectable Chihiro gamepad slots.</summary>
    public IReadOnlyList<KeyedOption> ChihiroGamepadPadOptions { get; } =
    [
        new KeyedOption("0", "Automatic"),
        new KeyedOption("1", "First pad"),
        new KeyedOption("2", "Second pad"),
        new KeyedOption("3", "Third pad"),
        new KeyedOption("4", "Fourth pad"),
    ];

    [ObservableProperty]
    private KeyedOption _selectedChihiroGamepadP1 = new("0", "Automatic");

    [ObservableProperty]
    private KeyedOption _selectedChihiroGamepadP2 = new("0", "Automatic");

    [ObservableProperty]
    private int _chihiroGamepadDeadZone;

    [ObservableProperty]
    private int _chihiroGamepadAimDeadZone = 12;

    [ObservableProperty]
    private int _chihiroGamepadTriggerThreshold = 25;

    [ObservableProperty]
    private bool _chihiroCardsEnabled = true;

    [ObservableProperty]
    private string _chihiroCardSlot1 = string.Empty;

    [ObservableProperty]
    private string _chihiroCardSlot2 = string.Empty;

    [ObservableProperty]
    private string _chihiroCardGundam = string.Empty;

    [ObservableProperty]
    private string _chihiroCardMt1 = string.Empty;

    [ObservableProperty]
    private string _chihiroCardMt2 = string.Empty;

    private readonly string _chihiroCardsFolder = ChihiroCardPaths.ResolveCardsDirectory();

    /// <summary>Gets the xemu folder where blank cards are created.</summary>
    public string ChihiroCardsFolder => _chihiroCardsFolder;

    [ObservableProperty]
    private KeyedOption? _selectedChihiroRegion;

    /// <summary>Gets the selectable Chihiro gamepad button sources.</summary>
    public IReadOnlyList<KeyedOption> ChihiroGamepadSourceOptions { get; } =
    [
        new KeyedOption("0", "Unbound"),
        new KeyedOption("1", "A"),
        new KeyedOption("2", "B"),
        new KeyedOption("3", "X"),
        new KeyedOption("4", "Y"),
        new KeyedOption("5", "Back"),
        new KeyedOption("6", "Guide"),
        new KeyedOption("7", "Start"),
        new KeyedOption("8", "L3"),
        new KeyedOption("9", "R3"),
        new KeyedOption("10", "LB"),
        new KeyedOption("11", "RB"),
        new KeyedOption("12", "D-pad up"),
        new KeyedOption("13", "D-pad down"),
        new KeyedOption("14", "D-pad left"),
        new KeyedOption("15", "D-pad right"),
        new KeyedOption("100", "RT"),
        new KeyedOption("101", "LT"),
    ];

    [ObservableProperty]
    private KeyedOption? _selectedChihiroProfile;

    [ObservableProperty]
    private KeyedOption? _selectedChihiroDimm;

    [ObservableProperty]
    private KeyedOption? _selectedChihiroBoardType;

    /// <summary>Gets the selectable audio backends reported by the core.</summary>
    public IReadOnlyList<KeyedOption> AudioBackendOptions
    {
        get => _audioBackendOptions;
        private set => SetProperty(ref _audioBackendOptions, value);
    }

    /// <summary>Gets the detected DirectSound devices plus the system default.</summary>
    public ObservableCollection<KeyedOption> AudioDeviceOptions { get; } = [];

    [ObservableProperty]
    private KeyedOption? _selectedAudioDevice;

    [ObservableProperty]
    private string _audioDevice = string.Empty;

    /// <summary>Gets the WASAPI shared-mode latency choices in milliseconds.</summary>
    public IReadOnlyList<KeyedOption> AudioLatencyOptions { get; } =
    [
        new KeyedOption("10", "10 ms (low latency)"),
        new KeyedOption("20", "20 ms"),
        new KeyedOption("50", "50 ms (default)"),
    ];

    [ObservableProperty]
    private KeyedOption? _selectedAudioLatency;

    /// <summary>Gets a value indicating whether the latency row applies.</summary>
    public bool ShowAudioLatency =>
        string.Equals(SelectedAudioBackend?.Key, AudioBackends.Wasapi, StringComparison.Ordinal);

    /// <summary>Gets a value indicating whether the device is a DirectSound selector.</summary>
    public bool ShowAudioDeviceList =>
        OperatingSystem.IsWindows()
        && IsDeviceListBackend(SelectedAudioBackend?.Key);

    /// <summary>Gets a value indicating whether the device is a free-form backend name.</summary>
    public bool ShowAudioDeviceText => SelectedAudioBackend?.Key is
        AudioBackends.PulseAudio or AudioBackends.Alsa or AudioBackends.Jack
        or AudioBackends.PipeWire or AudioBackends.Oss or AudioBackends.Sndio
        || UsesCore2SdlDevice(SelectedAudioBackend?.Key);

    private static bool IsDeviceListBackend(string? backend)
    {
        return string.Equals(backend, AudioBackends.DirectSound, StringComparison.Ordinal)
               || string.Equals(backend, AudioBackends.Wasapi, StringComparison.Ordinal);
    }

    private bool UsesCore2SdlDevice(string? backend)
    {
        return _coreFeatures.IsSecondaryCore
               && _coreFeatures.SupportsAudioDevice
               && (string.Equals(backend, AudioBackends.Auto, StringComparison.Ordinal)
                   || string.Equals(backend, AudioBackends.Sdl, StringComparison.Ordinal));
    }

    /// <summary>Gets a value indicating whether the device row is informational only.</summary>
    public bool ShowAudioDeviceHint => !ShowAudioDeviceList && !ShowAudioDeviceText;

    /// <summary>Gets the hint under the backend row.</summary>
    public string AudioBackendHint => AudioChoices.Hint(_coreCapabilities);

    /// <summary>Gets the hint under the device row.</summary>
    public string AudioDeviceHint => AudioChoices.DeviceHint(
        SelectedAudioBackend?.Key,
        _coreFeatures.IsSecondaryCore && _coreFeatures.SupportsAudioDevice);

    /// <summary>Gets the selectable voice-worker counts (0 = auto).</summary>
    public IReadOnlyList<int> VoiceWorkerOptions { get; } = [0, 1, 2, 4, 8];

    /// <summary>Gets the controller expansion slot choices for the headset.</summary>
    public IReadOnlyList<KeyedOption> CommunicatorSlotOptions
    {
        get => _communicatorSlotOptions;
        private set => SetProperty(ref _communicatorSlotOptions, value);
    }

    [ObservableProperty]
    private KeyedOption? _selectedCommunicatorSlot;

    [ObservableProperty]
    private bool _communicatorMicrophoneEnabled = true;

    [ObservableProperty]
    private int _communicatorMicrophoneGain = CommunicatorSettings.DefaultGainPercent;

    [ObservableProperty]
    private bool _communicatorEarpieceEnabled = true;

    [ObservableProperty]
    private int _communicatorEarpieceVolume = CommunicatorSettings.DefaultGainPercent;

    /// <summary>Gets the keyboard binding rows.</summary>
    public ObservableCollection<KeyboardBindingItem> KeyboardBindings { get; } = [];

    private ChihiroJvsSettings _chihiroJvs = new();

    private ChihiroJvsP2Settings _chihiroJvsP2 = new();

    private ChihiroGamepadSettings _chihiroGamepad = new();

    [ObservableProperty]
    private bool _hasDetectedPads;

    [ObservableProperty]
    private string _controllerDetectionStatus = string.Empty;

    /// <summary>Gets the Chihiro system-key rows.</summary>
    public ObservableCollection<ChihiroBindingItem> ChihiroSystemBindings { get; } = [];

    /// <summary>Gets the Chihiro driving-key rows.</summary>
    public ObservableCollection<ChihiroBindingItem> ChihiroDrivingBindings { get; } = [];

    /// <summary>Gets the Chihiro gun-key rows.</summary>
    public ObservableCollection<ChihiroBindingItem> ChihiroGunBindings { get; } = [];

    /// <summary>Gets player 2's gun and card binding rows.</summary>
    public ObservableCollection<ChihiroBindingItem> ChihiroPlayer2Bindings { get; } = [];

    /// <summary>Gets the Gundam cockpit binding rows.</summary>
    public ObservableCollection<ChihiroBindingItem> ChihiroGundamBindings { get; } = [];

    /// <summary>Gets the Chihiro gamepad button rows.</summary>
    public ObservableCollection<ChihiroGamepadBindingItem> ChihiroGamepadBindings { get; } = [];

    /// <summary>Gets the gamepad binding rows.</summary>
    public ObservableCollection<GamepadBindingItem> GamepadBindings { get; } = [];

    /// <summary>Gets the four player-to-controller-slot assignments.</summary>
    public ObservableCollection<PlayerPadItem> PlayerPads { get; } = [];

    /// <summary>Gets the controllers the active host backend can see.</summary>
    public ObservableCollection<DetectedPadItem> DetectedPads { get; } = [];

    /// <summary>Gets the row currently waiting for a key, or null.</summary>
    public KeyboardBindingItem? CapturingBinding => KeyboardBindings.FirstOrDefault(item => item.IsCapturing);

    /// <summary>Gets the Chihiro row currently waiting for a key, or null.</summary>
    public ChihiroBindingItem? CapturingChihiroBinding => ChihiroSystemBindings
        .Concat(ChihiroDrivingBindings)
        .Concat(ChihiroGunBindings)
        .Concat(ChihiroPlayer2Bindings)
        .Concat(ChihiroGundamBindings)
        .FirstOrDefault(item => item.IsCapturing);

    /// <summary>Gets a value indicating whether a key capture is in progress.</summary>
    public bool IsCapturingKey => CapturingBinding is not null
                                  || CapturingChihiroBinding is not null
                                  || CapturingShortcut is not null;

    /// <summary>Gets the per-title overrides being edited.</summary>
    public ObservableCollection<TitleOverrideItem> TitleOverrides { get; } = [];

    /// <summary>Gets a value indicating whether any per-title override exists.</summary>
    public bool HasTitleOverrides => TitleOverrides.Count > 0;

    /// <summary>Gets the live input test panel used by Settings → Input.</summary>
    public InputTestViewModel InputTest { get; }

    /// <summary>Gets the accent swatches.</summary>
    public ObservableCollection<AccentOption> AccentOptions { get; } = [];

    /// <summary>Gets the interface-language choices, including the system locale.</summary>
    public IReadOnlyList<KeyedOption> LanguageOptions { get; } = CreateLanguageOptions();

    /// <summary>Gets the shell theme choices.</summary>
    public IReadOnlyList<KeyedOption> ThemeOptions { get; } =
    [
        new KeyedOption(EmulatorSettings.ThemeDark, "Dark"),
        new KeyedOption(EmulatorSettings.ThemeLight, "Light"),
        new KeyedOption(EmulatorSettings.ThemeSystem, "System"),
    ];

    /// <summary>Gets the shell UI scale choices in percent.</summary>
    public IReadOnlyList<KeyedOption> UiScaleOptions { get; } =
    [
        new KeyedOption("75", "75%"),
        new KeyedOption("90", "90%"),
        new KeyedOption("100", "100% (default)"),
        new KeyedOption("110", "110%"),
        new KeyedOption("125", "125%"),
        new KeyedOption("150", "150%"),
    ];

    /// <summary>Gets the per-launch network profile choices for the selected core.</summary>
    public IReadOnlyList<KeyedOption> NetworkProfileOptions
    {
        get => _networkProfileOptions;
        private set => SetProperty(ref _networkProfileOptions, value);
    }

    /// <summary>Gets a value indicating whether Core2 limits the available settings.</summary>
    public bool HasCoreRestrictions => _coreFeatures.IsSecondaryCore;

    /// <summary>Gets the explanation shown when the selected core hides LLE-only settings.</summary>
    public string CoreSupportNoticeText => _coreFeatures.IsSecondaryCore
        ? EmulatorSettings.HleCoreLabel
          + " selected. Controls for features HLE does not provide are hidden; the core manifest decides what is offered."
        : string.Empty;

    /// <summary>Gets a value indicating whether xemu firmware images apply.</summary>
    public bool ShowXemuFirmware => _coreFeatures.SupportsXemuFirmware;

    /// <summary>Gets a value indicating whether the xemu HDD image applies.</summary>
    public bool ShowXemuHdd => _coreFeatures.SupportsXemuHdd;

    /// <summary>Gets a value indicating whether console profile fields apply.</summary>
    public bool ShowConsoleProfile => _coreFeatures.SupportsConsoleProfile;

    /// <summary>Gets the console profile explanation for the selected core.</summary>
    public string ConsoleProfileHint => _coreFeatures.IsSecondaryCore && _coreFeatures.SupportsConsoleProfile
        ? EmulatorSettings.HleCoreLabel
          + " applies this profile to each launch and creates its own eeprom.bin in its data folder when none exists; the serial, MAC, HDD key and online key stay in that file."
        : "Region, language, video, audio and DVD profile written into the configured eeprom.bin. XGrid updates the profile in place and keeps the serial, MAC, HDD key and online key.";

    /// <summary>Gets a value indicating whether Sega Chihiro settings apply.</summary>
    public bool ShowChihiroSettings => _coreFeatures.SupportsChihiro;

    /// <summary>Gets a value indicating whether save-state session settings apply.</summary>
    public bool ShowSaveStateSettings => _coreFeatures.SupportsSaveStates;

    /// <summary>Gets a value indicating whether video recording settings apply.</summary>
    public bool ShowRecordingSettings => _coreFeatures.SupportsRecording;

    /// <summary>Gets a value indicating whether guest-memory patch settings apply.</summary>
    public bool ShowGuestMemorySettings => _coreFeatures.SupportsGuestMemory;

    /// <summary>Gets a value indicating whether mod settings apply.</summary>
    public bool ShowModSettings => _coreFeatures.SupportsMods;

    /// <summary>Gets a value indicating whether the audio DSP switches apply.</summary>
    public bool ShowAudioDspSettings => _coreFeatures.SupportsAudioDspOptions;

    /// <summary>Gets a value indicating whether voice-worker settings apply.</summary>
    public bool ShowVoiceWorkerSettings => _coreFeatures.SupportsAudioVoiceWorkers;

    /// <summary>Gets a value indicating whether HDR settings apply.</summary>
    public bool ShowHdrSettings => _coreFeatures.SupportsHdr;

    /// <summary>Gets a value indicating whether frame-rate limit settings apply.</summary>
    public bool ShowFrameRateLimitSettings => _coreFeatures.SupportsFrameRateLimit;

    /// <summary>Gets a value indicating whether frame-skip settings apply.</summary>
    public bool ShowFrameSkipSettings => _coreFeatures.SupportsFrameSkip;

    /// <summary>Gets a value indicating whether exclusive fullscreen applies.</summary>
    public bool ShowExclusiveFullscreenSettings => _coreFeatures.SupportsExclusiveFullscreen;

    /// <summary>Gets a value indicating whether the diagnostics overlay toggle applies.</summary>
    public bool ShowDiagnosticsOverlaySettings => _coreFeatures.SupportsOverlayDiagnostics;

    /// <summary>Gets a value indicating whether the stats overlay toggle applies.</summary>
    public bool ShowStatsOverlaySettings => _coreFeatures.SupportsOverlayStats;

    /// <summary>Gets a value indicating whether overlay style controls apply.</summary>
    public bool ShowOverlayStyleSettings => _coreFeatures.SupportsOverlayStyle;

    /// <summary>Gets a value indicating whether explicit Vulkan device selection applies.</summary>
    public bool ShowVulkanDeviceSettings => _coreFeatures.SupportsVulkanDevice;

    /// <summary>Gets a value indicating whether a custom shader runtime path applies.</summary>
    public bool ShowShaderRuntimeSettings => _coreFeatures.SupportsShaderRuntime;

    /// <summary>Gets a value indicating whether software FPU selection applies.</summary>
    public bool ShowSoftFpuSettings => _coreFeatures.SupportsSoftFpu;

    /// <summary>Gets a value indicating whether the CPU clock cap applies.</summary>
    public bool ShowCpuClockSettings => _coreFeatures.SupportsCpuClock;

    /// <summary>Gets a value indicating whether LAN adapter settings apply.</summary>
    public bool ShowNetworkLanSettings => _coreFeatures.SupportsNetworkLan;

    /// <summary>Gets a value indicating whether NAT port-forward controls apply.</summary>
    public bool ShowNatForwardSettings => _coreFeatures.SupportsNetworkPortForward;

    /// <summary>Gets a value indicating whether the gdbstub and symbols tab applies.</summary>
    public bool ShowDeveloperSettings => _coreFeatures.SupportsGdbstub;

    /// <summary>Gets a value indicating whether disc read-ahead applies.</summary>
    public bool ShowMediaReadaheadSettings => _coreFeatures.SupportsMediaReadahead;

    /// <summary>Gets a value indicating whether the Insignia profile is selected in the draft.</summary>
    public bool IsInsigniaSelected => string.Equals(
        SelectedNetworkProfile?.Key,
        NetworkSettings.ProfileInsignia,
        StringComparison.Ordinal);

    /// <summary>Gets a value indicating whether the LAN adapter profile needs an adapter name.</summary>
    public bool IsLanProfileSelected => string.Equals(
        SelectedNetworkProfile?.Key,
        NetworkSettings.ProfileLan,
        StringComparison.Ordinal);

    /// <summary>Gets a technical example for the pcap adapter name box.</summary>
    public static string PcapInterfacePlaceholder => @"\Device\NPF_{...}";

    /// <summary>Gets a technical example for the NAT port-forward rules box.</summary>
    public static string NatForwardPortsPlaceholder => "3074:3074:udp; 80:80:tcp";

    /// <summary>Gets a value indicating whether the Insignia test button is enabled.</summary>
    public bool IsNotTestingInsignia => !IsTestingInsignia;

    /// <summary>Gets the configurable shell shortcut rows.</summary>
    public ObservableCollection<ShortcutBindingItem> ShortcutBindings { get; } = [];

    /// <summary>Gets the shortcut row waiting for a key, or null.</summary>
    public ShortcutBindingItem? CapturingShortcut =>
        ShortcutBindings.FirstOrDefault(item => item.IsCapturing);

    /// <summary>Gets the library folders being edited.</summary>
    public ObservableCollection<LibraryFolderItem> LibraryFolders { get; } = [];

    [ObservableProperty]
    private string _coverDirectory = string.Empty;

    [ObservableProperty]
    private string _chihiroCoverDirectory = string.Empty;

    [ObservableProperty]
    private bool _useOnlineCovers = true;

    [ObservableProperty]
    private bool _autoDownloadCovers = true;

    [ObservableProperty]
    private bool _libraryHoverPreviews = true;

    partial void OnLibraryHoverPreviewsChanged(bool value)
    {
        if (Shell.Library is { } library && library.HoverPreviews != value)
        {
            library.HoverPreviews = value;
        }
    }

    [ObservableProperty]
    private string _coverCatalogUrl = CoverDefaults.CatalogUrl;

    [ObservableProperty]
    private bool _coverFuzzyMatching = true;

    [ObservableProperty]
    private bool _coverStripAnnotations = true;

    [ObservableProperty]
    private double _coverFuzzyThreshold = CoverDefaults.DefaultFuzzyThreshold;

    [ObservableProperty]
    private string _coverCacheText = string.Empty;

    [ObservableProperty]
    private string _shaderCacheText = string.Empty;

    /// <summary>Gets the BIOS status label.</summary>
    public string BiosStatusText =>
        string.IsNullOrWhiteSpace(BiosPath)
            ? "No BIOS image selected - power-on is disabled."
            : File.Exists(BiosPath) ? "BIOS image found." : "BIOS file not found at this path.";

    /// <summary>Gets a value indicating whether the BIOS path is usable.</summary>
    public bool BiosPathValid => !string.IsNullOrWhiteSpace(BiosPath) && File.Exists(BiosPath);

    /// <summary>Gets a value indicating whether the BIOS warning should be shown.</summary>
    public bool ShowBiosWarning => !BiosPathValid;

    /// <summary>Gets the automatic session autosave interval label.</summary>
    public string AutoSaveIntervalText => AutoSaveStateIntervalMinutes == 0
        ? "Off"
        : AutoSaveStateIntervalMinutes.ToString(CultureInfo.InvariantCulture) + " min";

    /// <summary>Gets a value indicating whether the Chihiro firmware set is complete.</summary>
    public bool ChihiroReady
    {
        get
        {
            string directory = ChihiroFirmwareFolder;
            return directory.Length > 0
                   && File.Exists(Path.Combine(directory, ChihiroSettings.BiosFileName))
                   && File.Exists(Path.Combine(directory, ChihiroSettings.MediaboardFileName))
                   && File.Exists(Path.Combine(directory, ChihiroSettings.Ic10FileName))
                   && File.Exists(Path.Combine(directory, ChihiroSettings.Ic11FileName))
                   && File.Exists(Path.Combine(directory, ChihiroSettings.Pc20FileName));
        }
    }

    private string ChihiroFirmwareFolder
    {
        get
        {
            string directory = ChihiroFirmwareDirectory.Trim();
            if (directory.Length == 0 && BiosPath.Length > 0)
            {
                directory = Path.GetDirectoryName(BiosPath) ?? string.Empty;
            }

            return directory;
        }
    }

    private bool ChihiroNetworkFirmwarePresent
    {
        get
        {
            string directory = ChihiroFirmwareFolder;
            return directory.Length > 0
                   && File.Exists(Path.Combine(directory, ChihiroSettings.NetFirmwareFileName));
        }
    }

    private string? ChihiroNetworkFirmwareVersion =>
        ChihiroNetworkFirmwarePresent
            ? ChihiroNetworkFirmware.ReadVersion(
                Path.Combine(ChihiroFirmwareFolder, ChihiroSettings.NetFirmwareFileName))
            : null;

    /// <summary>Gets the Chihiro firmware status label.</summary>
    public string ChihiroStatusText =>
        !ChihiroEnabled
            ? "Off. A .bin netboot image enables the Chihiro for that launch."
            : !ChihiroReady
                ? "Chihiro firmware is incomplete; choose the folder with chihiro_xbox_bios.bin and the media-board files."
                : ChihiroNetworkFirmwarePresent
                    ? ChihiroNetworkFirmwareVersion is { } version
                        ? $"Chihiro firmware and network firmware {version} found."
                        : "Chihiro firmware and an unversioned network firmware found."
                    : "Chihiro firmware found. Add ver1305.bin for MJ2, MJ3 and other network titles.";

    /// <summary>Gets the settings storage folder.</summary>
    public string SettingsFolder => Path.GetDirectoryName(Shell.SettingsPath) ?? string.Empty;

    /// <summary>Gets the shared signed-update surface shown in the Updates tab.</summary>
    public UpdatesViewModel Updates => Shell.Updates;

    /// <summary>Gets a value indicating whether any library folders are configured.</summary>
    public bool HasLibraryFolders => LibraryFolders.Count > 0;

    /// <summary>Refreshes host controller detection when the settings page opens.</summary>
    public void OnNavigatedTo()
    {
        RefreshControllers();
        UpdateShaderCacheText();
        RefreshGdbConnectionState();
        BuildSymbolScript();
        RefreshInsigniaStatus();
        InputTest.Refresh(TriggerThreshold);
        Updates.Refresh();
    }

    /// <summary>Re-enumerates the controllers the active host backend can see.</summary>
    [RelayCommand]
    private void RefreshControllers()
    {
        DetectedPads.Clear();
        if (!XemuInputSink.IsSupported)
        {
            HasDetectedPads = false;
            ControllerDetectionStatus = Localizer.Translate(
                "ui.controllers_are_read_by_the_core_window_on_this_host");
            return;
        }

        foreach (HostPadDevice device in HostPadReaders.Enumerate())
        {
            DetectedPads.Add(new DetectedPadItem(device));
        }

        HasDetectedPads = DetectedPads.Count > 0;
        ControllerDetectionStatus = HasDetectedPads
            ? string.Empty
            : Localizer.Translate("ui.no_controllers_detected");
    }

    private void UpdateHdrStatus()
    {
        DisplayHdrInfo hdr = DisplayHdrProbe.ProbeInfo();
        HdrStatusText = hdr.State switch
        {
            DisplayHdrState.Enabled when hdr.SdrWhiteLevelNits is { } nits =>
                Localizer.Format(
                    "ui.windows_hdr_is_enabled_sdr_white_0_nits",
                    nits),
            DisplayHdrState.Enabled => Localizer.Translate(
                "ui.windows_hdr_is_enabled_for_the_current_display"),
            DisplayHdrState.Disabled => Localizer.Translate(
                "ui.this_display_supports_hdr_but_windows_hdr_is_off_enable_it_in_windows_settings"),
            DisplayHdrState.Unsupported => Localizer.Translate(
                "ui.this_display_does_not_report_hdr_support_hdr_output_will_stay_sdr"),
            _ => string.Empty,
        };
        HasHdrStatus = HdrStatusText.Length != 0;
    }

    /// <summary>Loads a settings snapshot into the edit surface.</summary>
    public void LoadFrom(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BiosPath = settings.BiosPath;
        McpxRomPath = settings.McpxRomPath;
        EepromPath = settings.EepromPath;
        HddPath = settings.HddPath;
        DvdPath = settings.DvdPath;
        ChihiroEnabled = settings.Chihiro.Enabled;
        ChihiroFirmwareDirectory = settings.Chihiro.FirmwareDirectory;
        ChihiroLinkSettings link = NullSafe.Value(settings.Chihiro.Link, new ChihiroLinkSettings());
        ChihiroLinkEnabled = link.Enabled;
        ChihiroLinkCabinets = link.Cabinets;
        ChihiroLinkCabinet = link.Cabinet;
        ChihiroLinkHost = link.Host;
        ChihiroLinkPort = link.Port;
        _chihiroJvs = NullSafe.Value(settings.Chihiro.Jvs, new ChihiroJvsSettings()).Clone();
        SelectedChihiroProfile = ChihiroProfileOptions.FirstOrDefault(
            option => string.Equals(option.Key, _chihiroJvs.Profile, StringComparison.Ordinal))
            ?? ChihiroProfileOptions[0];
        _chihiroJvsP2 = NullSafe.Value(settings.Chihiro.JvsP2, new ChihiroJvsP2Settings()).Clone();
        ChihiroP2AimSpeed = _chihiroJvsP2.AimSpeed;
        _chihiroGamepad = NullSafe.Value(settings.Chihiro.Gamepad, new ChihiroGamepadSettings()).Clone();
        SelectedChihiroGamepadP1 = ChihiroGamepadPadOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                _chihiroGamepad.Player1.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? ChihiroGamepadPadOptions[0];
        SelectedChihiroGamepadP2 = ChihiroGamepadPadOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                _chihiroGamepad.Player2.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? ChihiroGamepadPadOptions[0];
        ChihiroGamepadDeadZone = _chihiroGamepad.DeadZonePercent;
        ChihiroGamepadAimDeadZone = _chihiroGamepad.AimDeadZonePercent;
        ChihiroGamepadTriggerThreshold = _chihiroGamepad.TriggerThresholdPercent;
        RebuildChihiroGamepadBindings();
        ChihiroCardReaderSettings cards = NullSafe.Value(settings.Chihiro.CardReader, new ChihiroCardReaderSettings());
        ChihiroCardsEnabled = cards.Enabled;
        ChihiroCardSlot1 = cards.Hw210Slot1;
        ChihiroCardSlot2 = cards.Hw210Slot2;
        ChihiroCardGundam = cards.Hw210Gundam;
        ChihiroCardMt1 = cards.Crp1231Mt1;
        ChihiroCardMt2 = cards.Crp1231Mt2;
        RebuildChihiroBindings();
        ChihiroFreePlay = settings.Chihiro.FreePlay;
        ChihiroForceFeedback = settings.Chihiro.ForceFeedback;
        ChihiroFfbStrength = settings.Chihiro.FfbStrength;
        ChihiroFfbInvert = settings.Chihiro.FfbInvert;
        ChihiroWheelWeight = settings.Chihiro.WheelWeight;
        ChihiroWheelAutocenter = settings.Chihiro.WheelAutocenter;
        ChihiroWheelAutocenterStrength = settings.Chihiro.WheelAutocenterStrength;
        ChihiroPointerDevices = settings.Chihiro.PointerDevices;
        LoadChihiroPointers(settings.Chihiro.PointerP1, settings.Chihiro.PointerP2);
        SelectedChihiroRegion = ChihiroRegionOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Chihiro.Region, StringComparison.Ordinal))
            ?? ChihiroRegionOptions.First(option => string.Equals(option.Key, "ex", StringComparison.Ordinal));
        SelectedChihiroDimm = ChihiroDimmOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Chihiro.DimmSize, StringComparison.Ordinal))
            ?? ChihiroDimmOptions[0];
        SelectedChihiroBoardType = ChihiroBoardTypeOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Chihiro.BoardType, StringComparison.Ordinal))
            ?? ChihiroBoardTypeOptions[0];
        RamMb = settings.RamMb;
        SkipBootAnimation = settings.SkipBootAnimation;
        HardFpu = settings.HardFpu;
        CacheShaders = settings.CacheShaders;
        SelectedCpuClock = CpuClockOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.CpuClock, StringComparison.Ordinal))
            ?? CpuClockOptions[0];
        MediaReadahead = settings.MediaReadahead;
        GdbEnabled = settings.Developer.GdbEnabled;
        GdbPort = settings.Developer.GdbPort;
        GdbStartPaused = settings.Developer.GdbStartPaused;
        GdbAllowRemote = settings.Developer.GdbAllowRemote;
        SymbolXbePath = settings.Developer.SymbolXbePath;
        SymbolFilePath = settings.Developer.SymbolFilePath;
        LoadInput(settings.Input);

        // The core binary decides which renderers can be offered, so capabilities
        // are read before the saved renderer is matched against the list.
        XemuCorePath = settings.XemuCorePath;
        string coreSelection = settings.CoreSelection;
        if (string.Equals(coreSelection, EmulatorSettings.CoreSelectionAuto, StringComparison.Ordinal))
        {
            coreSelection = string.IsNullOrWhiteSpace(settings.XemuCorePath)
                ? EmulatorSettings.CoreSelectionPrimary
                : EmulatorSettings.CoreSelectionExplicit;
        }

        SelectedCoreSelection = CoreSelectionOptions.FirstOrDefault(
            option => string.Equals(option.Key, coreSelection, StringComparison.Ordinal))
            ?? CoreSelectionOptions[0];
        RefreshCoreAvailability();
        RefreshRenderers(settings.Graphics.Renderer);
        SelectedRenderer = RendererOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Graphics.Renderer, StringComparison.Ordinal))
            ?? RendererOptions[0];
        SurfaceScale = settings.Graphics.SurfaceScale;
        Brightness = settings.Graphics.Brightness;
        Contrast = settings.Graphics.Contrast;
        Saturation = settings.Graphics.Saturation;
        Gamma = settings.Graphics.Gamma;
        IntegerScale = settings.Graphics.IntegerScale;
        Overscan = settings.Graphics.Overscan;
        CropLeft = settings.Graphics.CropLeft;
        CropRight = settings.Graphics.CropRight;
        CropTop = settings.Graphics.CropTop;
        CropBottom = settings.Graphics.CropBottom;
        GraphicsFxaa = settings.Graphics.Fxaa;
        ShaderPreset = settings.Graphics.ShaderPreset;
        ShaderPresetParams = settings.Graphics.ShaderPresetParams;
        ShaderRuntimePath = settings.Graphics.ShaderRuntimePath;
        PreferredVulkanDevice = settings.Graphics.PreferredVulkanDevice;
        SelectedAnisotropy = AnisotropyOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.Anisotropy.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? AnisotropyOptions[0];
        SelectedDownsample = DownsampleOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.Downsample.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? DownsampleOptions[0];
        SelectedFiltering = FilteringOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Graphics.Filtering, StringComparison.Ordinal))
            ?? FilteringOptions[0];
        SelectedStartupSize = StartupSizeOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Graphics.StartupSize, StringComparison.Ordinal))
            ?? StartupSizeOptions.FirstOrDefault(option => string.Equals(option.Key, "640x480", StringComparison.Ordinal))
            ?? StartupSizeOptions[0];
        GraphicsVSync = settings.Graphics.VSync;
        SelectedPresentMode = PresentModeOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.PresentMode,
                StringComparison.OrdinalIgnoreCase))
            ?? PresentModeOptions[0];
        GraphicsHdr = settings.Graphics.Hdr;
        HighPriorityCore = settings.HighPriorityCore;
        UpdateHdrStatus();
        SelectedHdrFormat = HdrFormatOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.HdrFormat,
                StringComparison.OrdinalIgnoreCase))
            ?? HdrFormatOptions[0];
        SelectedHdrPaperWhite = HdrPaperWhiteOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.HdrPaperWhiteNits.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? HdrPaperWhiteOptions[0];
        SelectedHdrPeak = HdrPeakOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.HdrPeakNits.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? HdrPeakOptions[1];
        SelectedHdrToneMap = HdrToneMapOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.HdrToneMap,
                StringComparison.OrdinalIgnoreCase))
            ?? HdrToneMapOptions[0];
        SelectedFrameRateLimit = FrameRateLimitOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Graphics.FrameRateLimit.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? FrameRateLimitOptions[0];
        FrameSkip = settings.Graphics.FrameSkip;
        FullscreenOnStartup = settings.Graphics.FullscreenOnStartup;
        FullscreenExclusive = settings.Graphics.FullscreenExclusive;
        CouchLayout = settings.CouchLayout;
        SelectedAspectRatio = AspectRatioOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Graphics.AspectRatio, StringComparison.Ordinal))
            ?? AspectRatioOptions[0];
        SelectedFit = FitOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Graphics.Fit, StringComparison.Ordinal))
            ?? FitOptions[0];
        SelectedAvPack = AvPackOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Graphics.AvPack, StringComparison.Ordinal))
            ?? AvPackOptions[0];
        RecordingFps = settings.Recording.Fps;
        RecordingQuality = settings.Recording.Quality;
        SelectedRecordingEncoder = RecordingEncoderOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                RecordingEncoders.Normalize(settings.Recording.Encoder),
                StringComparison.Ordinal))
            ?? RecordingEncoderOptions[0];
        SelectedEepromRegion = EepromRegionOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Eeprom.Region, StringComparison.Ordinal))
            ?? EepromRegionOptions[0];
        SelectedEepromLanguage = EepromLanguageOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Eeprom.Language, StringComparison.Ordinal))
            ?? EepromLanguageOptions[0];
        SelectedEepromVideoStandard = EepromVideoStandardOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Eeprom.VideoStandard, StringComparison.Ordinal))
            ?? EepromVideoStandardOptions[0];
        SelectedEepromVideoAspect = PickEepromOption(
            EepromVideoAspectOptions,
            settings.Eeprom.VideoAspect);
        SelectedEepromVideo480p = PickEepromOption(EepromFlagOptions, settings.Eeprom.Video480p);
        SelectedEepromVideo720p = PickEepromOption(EepromFlagOptions, settings.Eeprom.Video720p);
        SelectedEepromVideo1080i = PickEepromOption(EepromFlagOptions, settings.Eeprom.Video1080i);
        SelectedEepromVideoPal60 = PickEepromOption(EepromFlagOptions, settings.Eeprom.VideoPal60);
        SelectedEepromAudioMode = PickEepromOption(
            EepromAudioModeOptions,
            settings.Eeprom.AudioMode);
        SelectedEepromAudioAc3 = PickEepromOption(EepromFlagOptions, settings.Eeprom.AudioAc3);
        SelectedEepromAudioDts = PickEepromOption(EepromFlagOptions, settings.Eeprom.AudioDts);
        SelectedEepromDvdRegion = PickEepromOption(
            EepromDvdRegionOptions,
            settings.Eeprom.DvdRegion);
        UseDsp = settings.Audio.UseDsp;
        UseDspJit = settings.Audio.UseDspJit;
        Hrtf = settings.Audio.Hrtf;
        AudioSurround = settings.Audio.Surround;
        VolumeLimit = settings.Audio.VolumeLimit;
        VoiceWorkers = settings.Audio.VoiceWorkers;
        RefreshAudioBackends(settings.Audio.Backend);
        _loadingAudioSettings = true;
        SelectedAudioBackend = AudioBackendOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Audio.Backend, StringComparison.Ordinal))
            ?? AudioBackendOptions[0];
        SelectedAudioLatency = AudioLatencyOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.Audio.LatencyMs.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? AudioLatencyOptions[2];
        AudioDevice = settings.Audio.Device;
        RefreshAudioDevices();
        _loadingAudioSettings = false;
        CommunicatorSettings communicator =
            NullSafe.Value(settings.Communicator, new CommunicatorSettings()).Clone();
        communicator.Normalize();
        string communicatorSlot = communicator.Slot.ToString(CultureInfo.InvariantCulture);
        SelectedCommunicatorSlot = CommunicatorSlotOptions.FirstOrDefault(
            option => string.Equals(option.Key, communicatorSlot, StringComparison.Ordinal))
            ?? CommunicatorSlotOptions[0];
        CommunicatorMicrophoneEnabled = communicator.MicrophoneEnabled;
        CommunicatorMicrophoneGain = communicator.MicrophoneGainPercent;
        CommunicatorEarpieceEnabled = communicator.EarpieceEnabled;
        CommunicatorEarpieceVolume = communicator.EarpieceVolumePercent;
        PowerOnAtStartup = settings.PowerOnAtStartup;
        StayOpenAfterPowerOff = settings.StayOpenAfterPowerOff;
        SaveStateOnExit = settings.SaveStateOnExit;
        ResumeStateOnStart = settings.ResumeStateOnStart;
        AutoSaveStateOnPause = settings.AutoSaveStateOnPause;
        AutoSaveStateIntervalMinutes = settings.AutoSaveStateIntervalMinutes;
        PauseWhenMinimized = settings.PauseWhenMinimized;
        PauseWhenUnfocused = settings.PauseWhenUnfocused;
        PreventDisplaySleep = settings.PreventDisplaySleep;
        EnableTrayIcon = settings.EnableTrayIcon;
        MinimizeToTray = settings.MinimizeToTray;
        CloseToTray = settings.CloseToTray;
        DiscordRichPresence = settings.DiscordRichPresence;
        EnableGameMode = settings.EnableGameMode;
        SelectedNetworkProfile = NetworkProfileOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Network.Profile, StringComparison.OrdinalIgnoreCase))
            ?? NetworkProfileOptions[0];
        InsigniaPrimaryDns = settings.Network.InsigniaPrimaryDns;
        InsigniaSecondaryDns = settings.Network.InsigniaSecondaryDns;
        PcapInterface = settings.Network.PcapInterface;
        NatForwardPorts = settings.Network.NatForwardPorts;
        RefreshInsigniaStatus();
        SelectedTheme = ThemeOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Theme, StringComparison.OrdinalIgnoreCase))
            ?? ThemeOptions[0];
        SelectedUiScale = UiScaleOptions.FirstOrDefault(
            option => string.Equals(
                option.Key,
                settings.UiScalePercent.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            ?? UiScaleOptions[2];
        InitializeShortcutRows(settings.Shortcuts);
        ApplyPatches = settings.ApplyPatches;
        SelectedFilter = FilterOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Filter, StringComparison.Ordinal))
            ?? FilterOptions[0];
        TitleOverrides.Clear();
        foreach (KeyValuePair<string, TitleOverride> pair in settings.TitleOverrides)
        {
            TitleOverrides.Add(new TitleOverrideItem(
                pair.Key,
                pair.Value,
                RemoveTitleOverride,
                OfferableRenderers(),
                tune: item => TuneTitleOverrideAsync(item)));
        }

        string accentKey = settings.Accent;
        foreach (AccentOption option in AccentOptions)
        {
            option.IsSelected = string.Equals(option.Key, accentKey, StringComparison.OrdinalIgnoreCase);
            if (option.IsSelected)
            {
                SelectedAccent = option;
            }
        }

        SelectedLanguage = LanguageOptions.FirstOrDefault(
            option => string.Equals(option.Key, settings.Language, StringComparison.OrdinalIgnoreCase))
            ?? LanguageOptions[0];

        LibraryFolders.Clear();
        foreach (string folder in settings.LibraryFolders)
        {
            LibraryFolders.Add(new LibraryFolderItem(folder, RemoveFolder));
        }

        CoverDirectory = settings.Covers.Directory;
        ChihiroCoverDirectory = settings.Covers.ChihiroDirectory;
        UseOnlineCovers = settings.Covers.UseOnline;
        AutoDownloadCovers = settings.Covers.AutoDownload;
        LibraryHoverPreviews = settings.LibraryHoverPreviews;
        CoverCatalogUrl = settings.Covers.CatalogUrl;
        CoverFuzzyMatching = settings.Covers.FuzzyMatching;
        CoverStripAnnotations = settings.Covers.StripAnnotations;
        CoverFuzzyThreshold = settings.Covers.FuzzyThreshold;
        ApplyCoreFeatures();
        UpdateCoverCacheText();
        UpdateShaderCacheText();

        OnPropertyChanged(nameof(HasLibraryFolders));
        OnPropertyChanged(nameof(BiosStatusText));
        OnPropertyChanged(nameof(BiosPathValid));
        OnPropertyChanged(nameof(ShowBiosWarning));
        OnPropertyChanged(nameof(ChihiroReady));
        OnPropertyChanged(nameof(ChihiroStatusText));
    }

    private static KeyedOption PickEepromOption(IReadOnlyList<KeyedOption> options, string? key)
    {
        return options.FirstOrDefault(
                   option => option.Key.Length > 0
                       && string.Equals(option.Key, key, StringComparison.OrdinalIgnoreCase))
               ?? options[0];
    }

    /// <summary>Public command: saves the draft to disk and applies it.</summary>
    [RelayCommand]
    private void Save()
    {
        GdbPort = Math.Clamp(GdbPort, DeveloperSettings.MinGdbPort, DeveloperSettings.MaxGdbPort);
        ChihiroP2AimSpeed = Math.Clamp(ChihiroP2AimSpeed, 0, 400);
        ChihiroWheelWeight = Math.Clamp(ChihiroWheelWeight, 0, 100);
        ChihiroWheelAutocenterStrength = Math.Clamp(ChihiroWheelAutocenterStrength, 0, 100);
        _chihiroJvs.Profile = SelectedChihiroProfile?.Key ?? "hotd3";
        _chihiroJvsP2.AimSpeed = ChihiroP2AimSpeed;
        _chihiroGamepad.Player1 = KeyedInt(SelectedChihiroGamepadP1);
        _chihiroGamepad.Player2 = KeyedInt(SelectedChihiroGamepadP2);
        _chihiroGamepad.DeadZonePercent = Math.Clamp(ChihiroGamepadDeadZone, 0, 50);
        _chihiroGamepad.AimDeadZonePercent = Math.Clamp(ChihiroGamepadAimDeadZone, 0, 50);
        _chihiroGamepad.TriggerThresholdPercent = Math.Clamp(ChihiroGamepadTriggerThreshold, 0, 100);
        var next = new EmulatorSettings
        {
            BiosPath = BiosPath.Trim(),
            McpxRomPath = McpxRomPath.Trim(),
            EepromPath = EepromPath.Trim(),
            HddPath = HddPath.Trim(),
            DvdPath = DvdPath.Trim(),
            Chihiro = new ChihiroSettings
            {
                Enabled = ChihiroEnabled,
                FirmwareDirectory = ChihiroFirmwareDirectory.Trim(),
                DiscKeys = new Dictionary<string, string>(
                    Shell.Config.Chihiro.DiscKeys,
                    StringComparer.OrdinalIgnoreCase),
                Link = new ChihiroLinkSettings
                {
                    Enabled = ChihiroLinkEnabled,
                    Cabinets = ChihiroLinkCabinets,
                    Cabinet = ChihiroLinkCabinet,
                    Host = ChihiroLinkHost.Trim(),
                    Port = ChihiroLinkPort,
                },
                Jvs = _chihiroJvs.Clone(),
                JvsP2 = _chihiroJvsP2.Clone(),
                Gamepad = _chihiroGamepad.Clone(),
                CardReader = new ChihiroCardReaderSettings
                {
                    Enabled = ChihiroCardsEnabled,
                    Hw210Slot1 = ChihiroCardSlot1.Trim(),
                    Hw210Slot2 = ChihiroCardSlot2.Trim(),
                    Hw210Gundam = ChihiroCardGundam.Trim(),
                    Crp1231Mt1 = ChihiroCardMt1.Trim(),
                    Crp1231Mt2 = ChihiroCardMt2.Trim(),
                },
                FreePlay = ChihiroFreePlay,
                Region = SelectedChihiroRegion?.Key ?? "ex",
                DimmSize = SelectedChihiroDimm?.Key ?? "auto",
                BoardType = SelectedChihiroBoardType?.Key ?? "auto",
                ForceFeedback = ChihiroForceFeedback,
                FfbStrength = ChihiroFfbStrength,
                FfbInvert = ChihiroFfbInvert,
                WheelWeight = ChihiroWheelWeight,
                WheelAutocenter = ChihiroWheelAutocenter,
                WheelAutocenterStrength = ChihiroWheelAutocenterStrength,
                PointerDevices = ChihiroPointerDevices,
                PointerP1 = SelectedChihiroPointerP1?.Key ?? string.Empty,
                PointerP2 = SelectedChihiroPointerP2?.Key ?? string.Empty,
            },
            RamMb = RamMb,
            SkipBootAnimation = SkipBootAnimation,
            HardFpu = HardFpu,
            CacheShaders = CacheShaders,
            CpuClock = SelectedCpuClock?.Key ?? XemuCpuClock.Off,
            MediaReadahead = MediaReadahead,
            Developer = new DeveloperSettings
            {
                GdbEnabled = GdbEnabled,
                GdbPort = GdbPort,
                GdbStartPaused = GdbStartPaused,
                GdbAllowRemote = GdbAllowRemote,
                SymbolXbePath = SymbolXbePath,
                SymbolFilePath = SymbolFilePath,
            },
            Input = BuildInputSettings(),
            Graphics = BuildGraphicsSettings(),
            Recording = new RecordingSettings
            {
                Fps = RecordingFps,
                Quality = RecordingQuality,
                Encoder = SelectedRecordingEncoder?.Key ?? RecordingSettings.DefaultEncoder,
            },
            Eeprom = new EepromSettings
            {
                Region = SelectedEepromRegion?.Key ?? EepromSettings.RegionAuto,
                Language = SelectedEepromLanguage?.Key ?? EepromSettings.LanguageAuto,
                VideoStandard = SelectedEepromVideoStandard?.Key ?? EepromSettings.VideoAuto,
                VideoAspect = SelectedEepromVideoAspect?.Key ?? EepromSettings.VideoAspectAuto,
                Video480p = SelectedEepromVideo480p?.Key ?? EepromSettings.FlagAuto,
                Video720p = SelectedEepromVideo720p?.Key ?? EepromSettings.FlagAuto,
                Video1080i = SelectedEepromVideo1080i?.Key ?? EepromSettings.FlagAuto,
                VideoPal60 = SelectedEepromVideoPal60?.Key ?? EepromSettings.FlagAuto,
                AudioMode = SelectedEepromAudioMode?.Key ?? EepromSettings.AudioModeAuto,
                AudioAc3 = SelectedEepromAudioAc3?.Key ?? EepromSettings.FlagAuto,
                AudioDts = SelectedEepromAudioDts?.Key ?? EepromSettings.FlagAuto,
                DvdRegion = SelectedEepromDvdRegion?.Key ?? EepromSettings.DvdRegionAuto,
            },
            Audio = BuildAudioSettings(),
            Communicator = BuildCommunicatorSettings(),
            CoreSelection = SelectedCoreSelection?.Key ?? EmulatorSettings.CoreSelectionAuto,
            XemuCorePath = XemuCorePath.Trim(),
            HighPriorityCore = HighPriorityCore,
            PowerOnAtStartup = PowerOnAtStartup,
            StayOpenAfterPowerOff = StayOpenAfterPowerOff,
            SaveStateOnExit = SaveStateOnExit,
            ResumeStateOnStart = ResumeStateOnStart,
            AutoSaveStateOnPause = AutoSaveStateOnPause,
            AutoSaveStateIntervalMinutes = AutoSaveStateIntervalMinutes,
            PauseWhenMinimized = PauseWhenMinimized,
            PauseWhenUnfocused = PauseWhenUnfocused,
            PreventDisplaySleep = PreventDisplaySleep,
            EnableTrayIcon = EnableTrayIcon,
            MinimizeToTray = MinimizeToTray,
            CloseToTray = CloseToTray,
            DiscordRichPresence = DiscordRichPresence,
            EnableGameMode = EnableGameMode,
            Network = new NetworkSettings
            {
                Profile = SelectedNetworkProfile?.Key ?? NetworkSettings.ProfileDefault,
                InsigniaPrimaryDns = InsigniaPrimaryDns.Trim(),
                InsigniaSecondaryDns = InsigniaSecondaryDns.Trim(),
                PcapInterface = PcapInterface.Trim(),
                NatForwardPorts = NatForwardPorts.Trim(),
            },
            Theme = SelectedTheme?.Key ?? EmulatorSettings.ThemeDark,
            UiScalePercent = ParseUiScale(SelectedUiScale),
            Shortcuts = _shortcutDraft.Clone(),
            ApplyPatches = ApplyPatches,
            Filter = SelectedFilter?.Key ?? XemuPresentationFilter.Nearest,
            Accent = SelectedAccent?.Key ?? "Emerald",
            Language = SelectedLanguage?.Key ?? Localizer.SystemLocale,
            MemoryCards = [.. Shell.Config.MemoryCards],
            LibraryFolders = [.. LibraryFolders.Select(item => item.Path)],
            LibraryHoverPreviews = LibraryHoverPreviews,
            CouchLayout = CouchLayout,
            Covers = BuildCoverSettings(),
        };
        CopyDonationState(next, Shell.Config);
        CopyRecentGames(next, Shell.Config);
        next.Netplay = Shell.Config.Netplay.Clone();
        // The overlay toggles edit the live shell property directly so they can
        // apply while the settings page is open; preserve those values here.
        next.ShowFpsOverlay = Shell.Config.ShowFpsOverlay;
        next.ShowDiagnosticOverlay = Shell.Config.ShowDiagnosticOverlay;
        next.ShowStatsOverlay = Shell.Config.ShowStatsOverlay;
        next.ShowInputOverlay = Shell.Config.ShowInputOverlay;
        next.OverlayPosition = Shell.Config.OverlayPosition;
        next.OverlayScale = Shell.Config.OverlayScale;
        next.OverlayOpacity = Shell.Config.OverlayOpacity;
        next.OverlayDetail = Shell.Config.OverlayDetail;
        next.OverlayUpdateMilliseconds = Shell.Config.OverlayUpdateMilliseconds;
        next.OverlayMargin = Shell.Config.OverlayMargin;
        next.LibraryGridView = Shell.Config.LibraryGridView;
        next.LibraryIconSize = Shell.Config.LibraryIconSize;
        next.LibraryPlatformFilter = Shell.Config.LibraryPlatformFilter;
        next.LibraryFavorites = [.. Shell.Config.LibraryFavorites];
        foreach (KeyValuePair<string, LibraryPlayRecord> pair in Shell.Config.LibraryPlayState)
        {
            if (pair.Value is not null)
            {
                next.LibraryPlayState[pair.Key] = pair.Value.Clone();
            }
        }

        foreach (KeyValuePair<string, uint> pair in Shell.Config.LibraryTitleIds)
        {
            next.LibraryTitleIds[pair.Key] = pair.Value;
        }
        foreach (TitleOverrideItem item in TitleOverrides)
        {
            next.TitleOverrides[EmulatorSettings.CanonicalTitleKey(item.Path)] = item.ToOverride();
        }

        if (Shell.SaveSettings(next))
        {
            // Saving is the end of the configuration pass. Go back to the
            // running picture, or to the library when no console is active,
            // instead of leaving the user stranded on the settings page.
            Shell.ReturnToGameOrLibraryCommand.Execute(null);
        }
    }

    /// <summary>Builds cover settings from the current controls.</summary>
    /// <returns>The normalized cover settings.</returns>
    private CoverSettings BuildCoverSettings()
    {
        return new CoverSettings
        {
            Directory = CoverDirectory.Trim(),
            ChihiroDirectory = ChihiroCoverDirectory.Trim(),
            UseOnline = UseOnlineCovers,
            AutoDownload = AutoDownloadCovers,
            CatalogUrl = CoverDefaults.NormalizeCatalogUrl(CoverCatalogUrl),
            FuzzyMatching = CoverFuzzyMatching,
            StripAnnotations = CoverStripAnnotations,
            FuzzyThreshold = CoverDefaults.ClampThreshold(CoverFuzzyThreshold),
        };
    }

    /// <summary>Public command: chooses the local cover folder.</summary>
    [RelayCommand]
    private async Task BrowseCoverDirectoryAsync()
    {
        string? folder = await Shell.Dialogs.PickFolderAsync("Choose the folder containing cover images");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            CoverDirectory = folder;
        }
    }

    /// <summary>Public command: chooses the Chihiro local cover folder.</summary>
    [RelayCommand]
    private async Task BrowseChihiroCoverDirectoryAsync()
    {
        string? folder = await Shell.Dialogs.PickFolderAsync("Choose the folder containing Chihiro cover images");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            ChihiroCoverDirectory = folder;
        }
    }

    /// <summary>Public command: restores automatic Chihiro cover-folder detection.</summary>
    [RelayCommand]
    private void ResetChihiroCoverDirectory()
    {
        ChihiroCoverDirectory = string.Empty;
    }

    /// <summary>Public command: restores the default local cover folder.</summary>
    [RelayCommand]
    private void ResetCoverDirectory()
    {
        CoverDirectory = string.Empty;
    }

    /// <summary>Public command: restores the default catalog URL.</summary>
    [RelayCommand]
    private void ResetCoverCatalogUrl()
    {
        CoverCatalogUrl = CoverDefaults.CatalogUrl;
    }

    /// <summary>Public command: refreshes the online cover catalog now.</summary>
    [RelayCommand]
    private async Task RefreshCoverCatalogAsync()
    {
        string directory = string.IsNullOrWhiteSpace(CoverDirectory)
            ? CoverDefaults.LocalDirectory
            : CoverDirectory.Trim();
        using var service = new CoverService(new CoverServiceOptions
        {
            CatalogUri = new Uri(CoverDefaults.NormalizeCatalogUrl(CoverCatalogUrl)),
            UseOnlineCovers = true,
            CoverDirectory = directory,
            CacheDirectory = CoverDefaults.CacheDirectory,
            FuzzyThreshold = CoverDefaults.ClampThreshold(CoverFuzzyThreshold),
            AnnotationStripping = CoverStripAnnotations,
            FuzzyMatching = CoverFuzzyMatching,
        });
        CoverCacheText = "Refreshing cover catalog…";
        CoverCatalogRefreshResult result = await service.RefreshCatalogAsync(force: true);
        if (result.Success)
        {
            CoverCacheText = "Catalog " + result.PackVersion + " · " + result.CoverCount + " covers";
            Shell.ShowToast("Cover catalog refreshed; save settings to apply changes.");
        }
        else
        {
            CoverCacheText = "Catalog refresh failed: " + (result.Error ?? "unknown error");
            Shell.ShowToast("Cover catalog refresh failed.");
        }
    }

    /// <summary>Public command: clears the online cover cache.</summary>
    [RelayCommand]
    private void ClearCoverCache()
    {
        new CoverStore(CoverDefaults.CacheDirectory).Clear();
        UpdateCoverCacheText();
        Shell.ShowToast("Cover cache cleared; rescan the library to download covers again.");
    }

    private void UpdateCoverCacheText()
    {
        CoverCacheStats stats = new CoverStore(CoverDefaults.CacheDirectory).GetStats();
        CoverCacheText = stats.ImageCount == 0
            ? "No online covers cached."
            : stats.ImageCount + " covers · " + FormatBytes(stats.Bytes) + " cached";
    }

    /// <summary>Public command: clears the per-title shader and pipeline caches.</summary>
    [RelayCommand]
    private void ClearShaderCache()
    {
        if (Shell.IsRunning)
        {
            Shell.ShowToast("Power off the console before clearing the shader cache.");
            return;
        }

        long freed = ShaderCache.Clear();
        UpdateShaderCacheText();
        Shell.ShowToast(freed > 0
            ? "Shader cache cleared (" + FormatBytes(freed) + ")."
            : "The shader cache is already empty.");
    }

    private void UpdateShaderCacheText()
    {
        ShaderCacheStats stats = ShaderCache.GetStats();
        ShaderCacheText = stats.FileCount == 0
            ? "No shader cache."
            : stats.FileCount.ToString(CultureInfo.InvariantCulture)
              + " files · " + FormatBytes(stats.Bytes) + " cached";
    }

    private ShaderCacheMaintenance ShaderCache =>
        new(Path.Combine(SettingsFolder, "xemu"));

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        return bytes >= 1024L * 1024
            ? (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
            : (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
    }

    /// <summary>
    /// Copies the recently played list so saving the Settings page does not
    /// erase the Library page's recent entries.
    /// </summary>
    /// <param name="target">The settings being saved.</param>
    /// <param name="source">The live settings.</param>
    internal static void CopyRecentGames(EmulatorSettings target, EmulatorSettings source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);

        target.RecentGames = [.. source.RecentGames.Select(static entry => entry.Clone())];
    }

    /// <summary>
    /// Copies the fields the Settings page does not edit so saving the page
    /// cannot hide the donation banner or forget a confirmed donation.
    /// </summary>
    /// <param name="target">The settings being saved.</param>
    /// <param name="source">The live settings.</param>
    internal static void CopyDonationState(EmulatorSettings target, EmulatorSettings source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        target.DonationEmail = source.DonationEmail;
        target.HasDonated = source.HasDonated;
        target.DonationLastCheckedUtc = source.DonationLastCheckedUtc;
    }

    private GraphicsSettings BuildGraphicsSettings()
    {
        var graphics = new GraphicsSettings
        {
            Renderer = SelectedRenderer?.Key ?? GraphicsSettings.RendererOpenGl,
            SurfaceScale = SurfaceScale,
            Brightness = Brightness,
            Contrast = Contrast,
            Saturation = Saturation,
            Gamma = Gamma,
            IntegerScale = IntegerScale,
            Overscan = Overscan,
            CropLeft = CropLeft,
            CropRight = CropRight,
            CropTop = CropTop,
            CropBottom = CropBottom,
            Fxaa = GraphicsFxaa,
            ShaderPreset = ShaderPreset,
            ShaderPresetParams = ShaderPresetParams,
            ShaderRuntimePath = ShaderRuntimePath,
            PreferredVulkanDevice = PreferredVulkanDevice,
            Anisotropy = int.TryParse(
                SelectedAnisotropy?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int anisotropy)
                ? anisotropy
                : 0,
            Downsample = int.TryParse(
                SelectedDownsample?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int downsample)
                ? downsample
                : 0,
            Filtering = SelectedFiltering?.Key ?? GraphicsSettings.FilterLinear,
            StartupSize = SelectedStartupSize?.Key ?? "640x480",
            VSync = GraphicsVSync,
            PresentMode = SelectedPresentMode?.Key ?? GraphicsSettings.PresentModeAuto,
            Hdr = GraphicsHdr,
            HdrFormat = SelectedHdrFormat?.Key ?? GraphicsSettings.HdrFormatHdr10,
            HdrPaperWhiteNits = int.TryParse(
                SelectedHdrPaperWhite?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int paperWhite)
                ? paperWhite
                : 200,
            HdrPeakNits = int.TryParse(
                SelectedHdrPeak?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int peakWhite)
                ? peakWhite
                : 1000,
            HdrToneMap = SelectedHdrToneMap?.Key ?? GraphicsSettings.ToneMapClip,
            FrameRateLimit = int.TryParse(
                SelectedFrameRateLimit?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int frameRateLimit)
                ? frameRateLimit
                : GraphicsSettings.FrameRateLimitAuto,
            FrameSkip = FrameSkip,
            FullscreenOnStartup = FullscreenOnStartup,
            FullscreenExclusive = FullscreenExclusive,
            AspectRatio = SelectedAspectRatio?.Key ?? "auto",
            Fit = SelectedFit?.Key ?? "scale",
            AvPack = SelectedAvPack?.Key ?? "hdtv",
        };
        graphics.Normalize();
        return graphics;
    }

    private AudioSettings BuildAudioSettings()
    {
        string backend = SelectedAudioBackend?.Key ?? AudioBackends.Auto;
        string device = IsDeviceListBackend(backend)
            ? SelectedAudioDevice?.Key ?? string.Empty
            : AudioBackends.SupportsDevice(backend) || UsesCore2SdlDevice(backend)
                ? AudioDevice.Trim()
                : string.Empty;
        var audio = new AudioSettings
        {
            UseDsp = UseDsp,
            UseDspJit = UseDspJit,
            Hrtf = Hrtf,
            Surround = AudioSurround,
            VolumeLimit = VolumeLimit,
            VoiceWorkers = VoiceWorkers,
            Backend = backend,
            Device = device,
            LatencyMs = int.TryParse(
                SelectedAudioLatency?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int latency)
                ? latency
                : 50,
        };
        audio.Normalize();
        return audio;
    }

    private CommunicatorSettings BuildCommunicatorSettings()
    {
        var communicator = new CommunicatorSettings
        {
            Slot = int.TryParse(
                SelectedCommunicatorSlot?.Key,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int slot)
                ? slot
                : CommunicatorSettings.DetachedSlot,
            MicrophoneEnabled = CommunicatorMicrophoneEnabled,
            MicrophoneGainPercent = CommunicatorMicrophoneGain,
            EarpieceEnabled = CommunicatorEarpieceEnabled,
            EarpieceVolumePercent = CommunicatorEarpieceVolume,
        };
        communicator.Normalize();
        return communicator;
    }

    /// <summary>
    /// Public command: applies the settings that give the core the most host
    /// resources for gameplay. The user still saves the page to persist them.
    /// </summary>
    [RelayCommand]
    private void ApplyMaximumPerformance()
    {
        SelectedRenderer = RendererOptions.FirstOrDefault(option =>
            string.Equals(option.Key, GraphicsSettings.RendererVulkan, StringComparison.OrdinalIgnoreCase))
            ?? SelectedRenderer;
        SurfaceScale = 1;
        SelectedFiltering = FilteringOptions.FirstOrDefault(option =>
            string.Equals(option.Key, GraphicsSettings.FilterNearest, StringComparison.OrdinalIgnoreCase))
            ?? SelectedFiltering;
        SelectedAnisotropy = AnisotropyOptions.FirstOrDefault(option =>
            string.Equals(option.Key, "0", StringComparison.Ordinal))
            ?? SelectedAnisotropy;
        GraphicsFxaa = false;
        ShaderPreset = string.Empty;
        ShaderPresetParams = string.Empty;
        SelectedDownsample = DownsampleOptions.FirstOrDefault(option =>
            string.Equals(option.Key, "0", StringComparison.Ordinal))
            ?? SelectedDownsample;
        GraphicsVSync = false;
        SelectedPresentMode = PresentModeOptions.FirstOrDefault(option =>
            string.Equals(option.Key, GraphicsSettings.PresentModeImmediate, StringComparison.OrdinalIgnoreCase))
            ?? SelectedPresentMode;
        GraphicsHdr = false;
        SelectedFrameRateLimit = FrameRateLimitOptions.FirstOrDefault(option =>
            string.Equals(option.Key, "0", StringComparison.Ordinal))
            ?? SelectedFrameRateLimit;
        FrameSkip = true;
        HighPriorityCore = true;
        HardFpu = true;
        CacheShaders = true;
        SelectedCpuClock = CpuClockOptions[0];
        Shell.ShowFpsOverlay = false;
        Shell.ShowDiagnosticOverlay = false;
        Shell.ShowStatsOverlay = false;
        Shell.ShowToast("Maximum performance settings applied - save to keep them.");
    }

    /// <summary>Public command: restores the shipped keyboard and gamepad defaults.</summary>
    [RelayCommand]
    private void ResetInputDefaults()
    {
        LoadInput(new InputSettings());
        Shell.ShowToast("Input defaults restored - save to apply.");
    }

    /// <summary>
    /// Public command: applies the handheld preset to the draft. The user still
    /// saves the page to persist fullscreen, resolution scale, controller map
    /// and couch layout.
    /// </summary>
    [RelayCommand]
    private void ApplyHandheldPreset()
    {
        FullscreenOnStartup = true;
        FullscreenExclusive = false;
        SurfaceScale = HandheldPreset.SurfaceScale;
        SelectedStartupSize = StartupSizeOptions.FirstOrDefault(option =>
            string.Equals(option.Key, HandheldPreset.StartupSize, StringComparison.Ordinal))
            ?? SelectedStartupSize;
        CouchLayout = true;
        var defaults = new InputSettings();
        HandheldPreset.ApplyInput(defaults);
        foreach (GamepadBindingItem item in GamepadBindings)
        {
            string source = defaults.Gamepad.TryGetValue(item.Action.ToString(), out string? stored)
                ? stored
                : InputDefaults.DefaultGamepad(item.Action);
            item.SelectedSource = GamepadSourceOptions.FirstOrDefault(option =>
                string.Equals(option.Key, source, StringComparison.OrdinalIgnoreCase))
                ?? item.SelectedSource;
        }

        foreach (GamepadBindingItem item in GamepadBindings)
        {
            item.SelectedMouseSource = MouseButtonOptions[0];
        }

        ResetPlayerPadRows(defaults.PlayerGamepads, defaults.ControllerKinds);
        LeftDeadZone = defaults.LeftDeadZonePercent;
        RightDeadZone = defaults.RightDeadZonePercent;
        TriggerThreshold = defaults.TriggerThresholdPercent;
        InvertLeftY = defaults.InvertLeftY;
        InvertRightY = defaults.InvertRightY;
        SwapSticks = defaults.SwapSticks;
        SwapFaceButtons = defaults.SwapFaceButtons;
        LeftStickSquare = defaults.LeftStickSquare;
        RightStickSquare = defaults.RightStickSquare;
        SelectedMouseStick = InputChoices.SelectMouseStick(defaults.MouseStick);
        MouseSensitivity = defaults.MouseSensitivityPercent;
        Shell.ShowToast("Handheld preset applied - save to keep it.");
    }

    /// <summary>Loads one input configuration into the edit surface.</summary>
    /// <param name="input">Input settings.</param>
    private void LoadInput(InputSettings input)
    {
        ArgumentNullException.ThrowIfNull(input);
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

        ResetPlayerPadRows(input.PlayerGamepads, input.ControllerKinds);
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

    private void ResetPlayerPadRows(int[]? slots, string[]? controllerKinds = null)
    {
        PlayerPads.Clear();
        string[] kinds = XemuControllerKinds.NormalizePorts(controllerKinds);
        for (int port = 0; port < 4; port++)
        {
            int slot = slots is not null && port < slots.Length ? slots[port] : port;
            PlayerPads.Add(new PlayerPadItem(port + 1, slot, kinds[port]));
        }
    }

    /// <summary>Projects the edit surface back into persisted input settings.</summary>
    private InputSettings BuildInputSettings()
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
            MouseStick = SelectedMouseStick?.Key ?? MouseStickTargets.Key(MouseStickTarget.Off),
            MouseSensitivityPercent = (int)Math.Round(MouseSensitivity),
        };
        input.Normalize();
        return input;
    }

    private void RebuildChihiroBindings()
    {
        ChihiroSystemBindings.Clear();
        ChihiroDrivingBindings.Clear();
        ChihiroGunBindings.Clear();
        ChihiroPlayer2Bindings.Clear();
        ChihiroGundamBindings.Clear();

        AddChihiroBinding(ChihiroSystemBindings, "Start",
            () => _chihiroJvs.Start, value => _chihiroJvs.Start = value);
        AddChihiroBinding(ChihiroSystemBindings, "Service",
            () => _chihiroJvs.Service, value => _chihiroJvs.Service = value);
        AddChihiroBinding(ChihiroSystemBindings, "Coin",
            () => _chihiroJvs.Coin, value => _chihiroJvs.Coin = value);
        AddChihiroBinding(ChihiroSystemBindings, "Test",
            () => _chihiroJvs.Test, value => _chihiroJvs.Test = value);
        AddChihiroBinding(ChihiroSystemBindings, "Card in",
            () => _chihiroJvs.CardIn, value => _chihiroJvs.CardIn = value);

        AddChihiroBinding(ChihiroDrivingBindings, "Steer left",
            () => _chihiroJvs.SteerLeft, value => _chihiroJvs.SteerLeft = value);
        AddChihiroBinding(ChihiroDrivingBindings, "Steer right",
            () => _chihiroJvs.SteerRight, value => _chihiroJvs.SteerRight = value);
        AddChihiroBinding(ChihiroDrivingBindings, "Gas",
            () => _chihiroJvs.Gas, value => _chihiroJvs.Gas = value);
        AddChihiroBinding(ChihiroDrivingBindings, "Brake",
            () => _chihiroJvs.Brake, value => _chihiroJvs.Brake = value);
        AddChihiroBinding(ChihiroDrivingBindings, "Gear up",
            () => _chihiroJvs.GearUp, value => _chihiroJvs.GearUp = value);
        AddChihiroBinding(ChihiroDrivingBindings, "Gear down",
            () => _chihiroJvs.GearDown, value => _chihiroJvs.GearDown = value);

        AddChihiroBinding(ChihiroGunBindings, "HotD3 trigger",
            () => _chihiroJvs.Hotd3Trigger, value => _chihiroJvs.Hotd3Trigger = value);
        AddChihiroBinding(ChihiroGunBindings, "HotD3 body",
            () => _chihiroJvs.Hotd3Body, value => _chihiroJvs.Hotd3Body = value);
        AddChihiroBinding(ChihiroGunBindings, "Virtua Cop 3 trigger",
            () => _chihiroJvs.Vc3Trigger, value => _chihiroJvs.Vc3Trigger = value);
        AddChihiroBinding(ChihiroGunBindings, "Virtua Cop 3 body",
            () => _chihiroJvs.Vc3Body, value => _chihiroJvs.Vc3Body = value);
        AddChihiroBinding(ChihiroGunBindings, "Virtua Cop 3 pedal",
            () => _chihiroJvs.Vc3Pedal, value => _chihiroJvs.Vc3Pedal = value);
        AddChihiroBinding(ChihiroGunBindings, "Ghost Squad trigger",
            () => _chihiroJvs.GsTrigger, value => _chihiroJvs.GsTrigger = value);
        AddChihiroBinding(ChihiroGunBindings, "Ghost Squad body",
            () => _chihiroJvs.GsBody, value => _chihiroJvs.GsBody = value);
        AddChihiroBinding(ChihiroGunBindings, "Ghost Squad change",
            () => _chihiroJvs.GsChange, value => _chihiroJvs.GsChange = value);

        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Start",
            () => _chihiroJvsP2.Start, value => _chihiroJvsP2.Start = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Coin",
            () => _chihiroJvsP2.Coin, value => _chihiroJvsP2.Coin = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Card in",
            () => _chihiroJvsP2.CardIn, value => _chihiroJvsP2.CardIn = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 aim left",
            () => _chihiroJvsP2.AimLeft, value => _chihiroJvsP2.AimLeft = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 aim right",
            () => _chihiroJvsP2.AimRight, value => _chihiroJvsP2.AimRight = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 aim up",
            () => _chihiroJvsP2.AimUp, value => _chihiroJvsP2.AimUp = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 aim down",
            () => _chihiroJvsP2.AimDown, value => _chihiroJvsP2.AimDown = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 HotD3 trigger",
            () => _chihiroJvsP2.Hotd3Trigger, value => _chihiroJvsP2.Hotd3Trigger = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 HotD3 body",
            () => _chihiroJvsP2.Hotd3Body, value => _chihiroJvsP2.Hotd3Body = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Virtua Cop 3 trigger",
            () => _chihiroJvsP2.Vc3Trigger, value => _chihiroJvsP2.Vc3Trigger = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Virtua Cop 3 body",
            () => _chihiroJvsP2.Vc3Body, value => _chihiroJvsP2.Vc3Body = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Virtua Cop 3 pedal",
            () => _chihiroJvsP2.Vc3Pedal, value => _chihiroJvsP2.Vc3Pedal = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Virtua Cop 3 reload",
            () => _chihiroJvsP2.Vc3Reload, value => _chihiroJvsP2.Vc3Reload = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Ghost Squad trigger",
            () => _chihiroJvsP2.GsTrigger, value => _chihiroJvsP2.GsTrigger = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Ghost Squad body",
            () => _chihiroJvsP2.GsBody, value => _chihiroJvsP2.GsBody = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Ghost Squad change",
            () => _chihiroJvsP2.GsChange, value => _chihiroJvsP2.GsChange = value);
        AddChihiroBinding(ChihiroPlayer2Bindings, "P2 Ghost Squad reload",
            () => _chihiroJvsP2.GsReload, value => _chihiroJvsP2.GsReload = value);

        AddChihiroBinding(ChihiroGundamBindings, "Left stick up",
            () => _chihiroJvs.GundamLUp, value => _chihiroJvs.GundamLUp = value);
        AddChihiroBinding(ChihiroGundamBindings, "Left stick down",
            () => _chihiroJvs.GundamLDown, value => _chihiroJvs.GundamLDown = value);
        AddChihiroBinding(ChihiroGundamBindings, "Left stick left",
            () => _chihiroJvs.GundamLLeft, value => _chihiroJvs.GundamLLeft = value);
        AddChihiroBinding(ChihiroGundamBindings, "Left stick right",
            () => _chihiroJvs.GundamLRight, value => _chihiroJvs.GundamLRight = value);
        AddChihiroBinding(ChihiroGundamBindings, "Left trigger",
            () => _chihiroJvs.GundamLTrigger, value => _chihiroJvs.GundamLTrigger = value);
        AddChihiroBinding(ChihiroGundamBindings, "Left button",
            () => _chihiroJvs.GundamLButton, value => _chihiroJvs.GundamLButton = value);
        AddChihiroBinding(ChihiroGundamBindings, "Right stick up",
            () => _chihiroJvs.GundamRUp, value => _chihiroJvs.GundamRUp = value);
        AddChihiroBinding(ChihiroGundamBindings, "Right stick down",
            () => _chihiroJvs.GundamRDown, value => _chihiroJvs.GundamRDown = value);
        AddChihiroBinding(ChihiroGundamBindings, "Right stick left",
            () => _chihiroJvs.GundamRLeft, value => _chihiroJvs.GundamRLeft = value);
        AddChihiroBinding(ChihiroGundamBindings, "Right stick right",
            () => _chihiroJvs.GundamRRight, value => _chihiroJvs.GundamRRight = value);
        AddChihiroBinding(ChihiroGundamBindings, "Right trigger",
            () => _chihiroJvs.GundamRTrigger, value => _chihiroJvs.GundamRTrigger = value);
        AddChihiroBinding(ChihiroGundamBindings, "Right button",
            () => _chihiroJvs.GundamRButton, value => _chihiroJvs.GundamRButton = value);
        AddChihiroBinding(ChihiroGundamBindings, "Pedal",
            () => _chihiroJvs.GundamPedal, value => _chihiroJvs.GundamPedal = value);

        OnPropertyChanged(nameof(CapturingChihiroBinding));
        OnPropertyChanged(nameof(IsCapturingKey));
    }

    private void AddChihiroBinding(
        ObservableCollection<ChihiroBindingItem> rows,
        string name,
        Func<int> get,
        Action<int> set)
    {
        rows.Add(new ChihiroBindingItem(name, get, set, BeginChihiroCapture));
    }

    private void RebuildChihiroGamepadBindings()
    {
        ChihiroGamepadBindings.Clear();
        AddChihiroGamepadBinding("Start", () => _chihiroGamepad.Start, value => _chihiroGamepad.Start = value);
        AddChihiroGamepadBinding("Service", () => _chihiroGamepad.Service, value => _chihiroGamepad.Service = value);
        AddChihiroGamepadBinding("Coin", () => _chihiroGamepad.Coin, value => _chihiroGamepad.Coin = value);
        AddChihiroGamepadBinding("Test", () => _chihiroGamepad.Test, value => _chihiroGamepad.Test = value);
        AddChihiroGamepadBinding("Trigger / fire", () => _chihiroGamepad.Trigger, value => _chihiroGamepad.Trigger = value);
        AddChihiroGamepadBinding("Body / action", () => _chihiroGamepad.Body, value => _chihiroGamepad.Body = value);
        AddChihiroGamepadBinding("Change / pedal", () => _chihiroGamepad.Change, value => _chihiroGamepad.Change = value);
        AddChihiroGamepadBinding("Reload", () => _chihiroGamepad.Reload, value => _chihiroGamepad.Reload = value);
        AddChihiroGamepadBinding("Card in", () => _chihiroGamepad.Card, value => _chihiroGamepad.Card = value);
        AddChihiroGamepadBinding("View change", () => _chihiroGamepad.View, value => _chihiroGamepad.View = value);
        AddChihiroGamepadBinding("Gear up", () => _chihiroGamepad.GearUp, value => _chihiroGamepad.GearUp = value);
        AddChihiroGamepadBinding("Gear down", () => _chihiroGamepad.GearDown, value => _chihiroGamepad.GearDown = value);
        AddChihiroGamepadBinding("Grab left", () => _chihiroGamepad.GrabLeft, value => _chihiroGamepad.GrabLeft = value);
        AddChihiroGamepadBinding("Grab right", () => _chihiroGamepad.GrabRight, value => _chihiroGamepad.GrabRight = value);
        AddChihiroGamepadBinding("Board front", () => _chihiroGamepad.BoardFront, value => _chihiroGamepad.BoardFront = value);
        AddChihiroGamepadBinding("Board rear", () => _chihiroGamepad.BoardRear, value => _chihiroGamepad.BoardRear = value);
        AddChihiroGamepadBinding("Gundam left trigger", () => _chihiroGamepad.LeftTrigger, value => _chihiroGamepad.LeftTrigger = value);
        AddChihiroGamepadBinding("Gundam left button", () => _chihiroGamepad.LeftButton, value => _chihiroGamepad.LeftButton = value);
        AddChihiroGamepadBinding("Gundam right trigger", () => _chihiroGamepad.RightTrigger, value => _chihiroGamepad.RightTrigger = value);
        AddChihiroGamepadBinding("Gundam right button", () => _chihiroGamepad.RightButton, value => _chihiroGamepad.RightButton = value);
        AddChihiroGamepadBinding("Gundam pedal", () => _chihiroGamepad.Pedal, value => _chihiroGamepad.Pedal = value);
    }

    private void AddChihiroGamepadBinding(string name, Func<int> get, Action<int> set)
    {
        ChihiroGamepadBindings.Add(
            new ChihiroGamepadBindingItem(name, get, set, ChihiroGamepadSourceOptions));
    }

    private static readonly List<KeyedOption> AllCommunicatorSlotOptions =
        CreateCommunicatorSlotOptions();

    private static readonly List<KeyedOption> Core2CommunicatorSlotOptions =
    [
        AllCommunicatorSlotOptions[0],
        AllCommunicatorSlotOptions[1],
    ];

    private static List<KeyedOption> CreateCommunicatorSlotOptions()
    {
        var options = new List<KeyedOption>
        {
            new(
                CommunicatorSettings.DetachedSlot.ToString(CultureInfo.InvariantCulture),
                "Not attached"),
        };
        for (int player = 0; player < 4; player++)
        {
            for (int slot = 0; slot < 2; slot++)
            {
                int index = (player * 2) + slot;
                options.Add(new KeyedOption(
                    index.ToString(CultureInfo.InvariantCulture),
                    $"Player {player + 1} - Slot {(char)('A' + slot)}"));
            }
        }

        return options;
    }

    private static List<KeyedOption> CreateLanguageOptions()
    {
        var options = new List<KeyedOption>
        {
            new(
                Localizer.SystemLocale,
                "System default (" + Localizer.ResolveSystemLocale() + ")"),
        };
        foreach (LocalizationCatalog catalog in Localizer.Available)
        {
            options.Add(new KeyedOption(
                catalog.Locale,
                catalog.DisplayName + " (" + catalog.Locale + ")"));
        }

        return options;
    }

    private static int KeyedInt(KeyedOption? option)
    {
        return option is not null
               && int.TryParse(option.Key, NumberStyles.None,
                   CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;
    }

    private static string ShortcutDisplayName(ShortcutAction action)
    {
        return action switch
        {
            ShortcutAction.PowerToggle => "Power On / Off",
            ShortcutAction.PauseToggle => "Pause / Resume",
            ShortcutAction.StepFrame => "Step One Frame",
            ShortcutAction.QuickSave => "Quick Save",
            ShortcutAction.QuickLoad => "Quick Load",
            ShortcutAction.SaveScreenshot => "Save Screenshot",
            ShortcutAction.ToggleRecording => "Record Video",
            ShortcutAction.ToggleFullscreen => "Fullscreen",
            ShortcutAction.ToggleFastForward => "Fast Forward",
            _ => action.ToString(),
        };
    }

    private static int ParseUiScale(KeyedOption? option)
    {
        return option is not null
               && int.TryParse(option.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent)
            ? Math.Clamp(percent, EmulatorSettings.MinUiScalePercent, EmulatorSettings.MaxUiScalePercent)
            : 100;
    }

    private void InitializeShortcutRows(ShortcutSettings settings)
    {
        _shortcutDraft = NullSafe.Value(settings, new ShortcutSettings()).Clone();
        _shortcutDraft.Normalize();
        ShortcutBindings.Clear();
        foreach (ShortcutAction action in ShortcutSettings.Actions)
        {
            ShortcutBindings.Add(new ShortcutBindingItem(
                action,
                ShortcutDisplayName(action),
                _shortcutDraft.GetKeyName(action),
                BeginShortcutCapture,
                ResetShortcut));
        }

        ShortcutStatusText = "Click a shortcut, then press the new key. Esc cancels.";
    }

    private void RefreshShortcutKeys()
    {
        foreach (ShortcutBindingItem item in ShortcutBindings)
        {
            item.KeyName = _shortcutDraft.GetKeyName(item.Action);
        }
    }

    private void BeginShortcutCapture(ShortcutBindingItem item)
    {
        foreach (KeyboardBindingItem binding in KeyboardBindings)
        {
            binding.IsCapturing = false;
        }

        foreach (ChihiroBindingItem binding in ChihiroSystemBindings
                     .Concat(ChihiroDrivingBindings)
                     .Concat(ChihiroGunBindings)
                     .Concat(ChihiroPlayer2Bindings)
                     .Concat(ChihiroGundamBindings))
        {
            binding.IsCapturing = false;
        }

        foreach (ShortcutBindingItem binding in ShortcutBindings)
        {
            binding.IsCapturing = ReferenceEquals(binding, item);
        }

        ShortcutStatusText = "Press a key for " + item.ActionName + ". Esc cancels.";
        OnPropertyChanged(nameof(CapturingShortcut));
        OnPropertyChanged(nameof(IsCapturingKey));
    }

    private void ResetShortcut(ShortcutBindingItem item)
    {
        _shortcutDraft.Reset(item.Action);
        RefreshShortcutKeys();
        ShortcutStatusText = item.ActionName + " reset to " + item.KeysDisplay + ".";
    }

    /// <summary>Public command: restores every shell shortcut to its default.</summary>
    [RelayCommand]
    private void ResetAllShortcuts()
    {
        _shortcutDraft.ResetAll();
        foreach (ShortcutBindingItem item in ShortcutBindings)
        {
            item.IsCapturing = false;
        }

        RefreshShortcutKeys();
        ShortcutStatusText = "All shortcuts reset to defaults.";
    }

    private void ClearShortcutCapture()
    {
        foreach (ShortcutBindingItem binding in ShortcutBindings)
        {
            binding.IsCapturing = false;
        }
    }

    private void BeginChihiroCapture(ChihiroBindingItem item)
    {
        ClearShortcutCapture();
        foreach (KeyboardBindingItem binding in KeyboardBindings)
        {
            binding.IsCapturing = false;
        }

        foreach (ChihiroBindingItem binding in ChihiroSystemBindings
                     .Concat(ChihiroDrivingBindings)
                     .Concat(ChihiroGunBindings)
                     .Concat(ChihiroPlayer2Bindings)
                     .Concat(ChihiroGundamBindings))
        {
            binding.IsCapturing = false;
        }

        item.IsCapturing = true;
        OnPropertyChanged(nameof(CapturingBinding));
        OnPropertyChanged(nameof(CapturingChihiroBinding));
        OnPropertyChanged(nameof(IsCapturingKey));
        Shell.ShowToast("Press a key for " + item.ActionName + ". Esc cancels.");
    }

    /// <summary>Public command: restores the cabinet gamepad map to its defaults.</summary>
    [RelayCommand]
    private void ResetChihiroGamepad()
    {
        _chihiroGamepad = new ChihiroGamepadSettings();
        SelectedChihiroGamepadP1 = ChihiroGamepadPadOptions[0];
        SelectedChihiroGamepadP2 = ChihiroGamepadPadOptions[0];
        ChihiroGamepadDeadZone = 0;
        ChihiroGamepadAimDeadZone = 12;
        ChihiroGamepadTriggerThreshold = 25;
        RebuildChihiroGamepadBindings();
        Shell.ShowToast("Chihiro gamepad map reset.");
    }

    /// <summary>Public command: restores the cabinet keys to the core defaults.</summary>
    [RelayCommand]
    private void ResetChihiroKeys()
    {
        _chihiroJvs = new ChihiroJvsSettings();
        SelectedChihiroProfile = ChihiroProfileOptions[0];
        _chihiroJvsP2 = new ChihiroJvsP2Settings();
        ChihiroP2AimSpeed = 100;
        RebuildChihiroBindings();
        Shell.ShowToast("Chihiro cabinet keys reset.");
    }

    private void BeginCapture(KeyboardBindingItem item)
    {
        ClearShortcutCapture();
        foreach (KeyboardBindingItem binding in KeyboardBindings)
        {
            binding.IsCapturing = false;
        }

        foreach (ChihiroBindingItem binding in ChihiroSystemBindings
                     .Concat(ChihiroDrivingBindings)
                     .Concat(ChihiroGunBindings)
                     .Concat(ChihiroPlayer2Bindings)
                     .Concat(ChihiroGundamBindings))
        {
            binding.IsCapturing = false;
        }

        item.IsCapturing = true;
        OnPropertyChanged(nameof(CapturingBinding));
        OnPropertyChanged(nameof(CapturingChihiroBinding));
        OnPropertyChanged(nameof(IsCapturingKey));
        Shell.ShowToast("Press a key for " + item.ActionName + ". Esc cancels.");
    }

    /// <summary>Captures the next key while a binding row is armed.</summary>
    /// <param name="key">Pressed key.</param>
    /// <param name="physicalKey">Physical key, used for cabinet scancodes.</param>
    /// <returns>True when the key was consumed by the capture.</returns>
    public bool CaptureKey(Key key, PhysicalKey physicalKey)
    {
        ShortcutBindingItem? shortcut = CapturingShortcut;
        if (shortcut is not null)
        {
            if (key == Key.Escape)
            {
                shortcut.IsCapturing = false;
                ShortcutStatusText = "Shortcut unchanged.";
            }
            else
            {
                string captured = KeyboardKeys.Format(key);
                if (_shortcutDraft.TrySetKey(shortcut.Action, captured, out ShortcutAction? conflict))
                {
                    RefreshShortcutKeys();
                    shortcut.IsCapturing = false;
                    ShortcutStatusText = shortcut.ActionName + " set to " + captured + ".";
                }
                else if (conflict is { } other)
                {
                    ShortcutStatusText = captured + " is already used by "
                        + ShortcutDisplayName(other) + ". Choose another key or reset that row.";
                }
                else
                {
                    ShortcutStatusText = "That key cannot be used for a shortcut.";
                }
            }

            OnPropertyChanged(nameof(CapturingShortcut));
            OnPropertyChanged(nameof(IsCapturingKey));
            return true;
        }

        ChihiroBindingItem? cabinet = CapturingChihiroBinding;
        if (cabinet is not null)
        {
            if (key == Key.Escape)
            {
                cabinet.IsCapturing = false;
            }
            else
            {
                cabinet.Capture(physicalKey);
            }

            OnPropertyChanged(nameof(CapturingChihiroBinding));
            OnPropertyChanged(nameof(IsCapturingKey));
            return true;
        }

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

    /// <summary>Adds or selects the per-title override row for a library game.</summary>
    /// <param name="game">Library entry to configure.</param>
    public void OpenTitleSettings(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        Shell.Library.ResolveLibraryIdentity(game);
        game.ResolveTitleId(Shell.TryProbeGameIdentity);
        string key = game.HasDistinctTitleId
            ? EmulatorSettings.TitleIdKey(game.TitleId)
            : EmulatorSettings.NormalizeTitleKey(game.Path);
        key = EmulatorSettings.CanonicalTitleKey(key);
        bool exists = TitleOverrides.Any(item => string.Equals(
            EmulatorSettings.CanonicalTitleKey(item.Path),
            key,
            StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            TitleOverrides.Add(new TitleOverrideItem(
                key,
                new TitleOverride { RamMb = RamMb },
                RemoveTitleOverride,
                OfferableRenderers(),
                game.Title,
                item => TuneTitleOverrideAsync(item)));
            Shell.ShowToast("Per-title override row added.");
        }

        Shell.NavigateTo(PageKind.Settings);
    }

    /// <summary>Public command: adds a per-title override for a disc or XBE image.</summary>
    [RelayCommand]
    private async Task AddTitleOverrideAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose the disc or XBE this override applies to", FileDialogService.DiscTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string key = EmulatorSettings.NormalizeTitleKey(path);
        string? titleName = null;

        // Key the override by the XBE title id when it can be read, so it
        // follows the title across renamed, moved or re-wrapped images. An
        // unreadable image keeps the path key.
        CoreMediaInfo? probe = Shell.TryProbeMedia(path);
        if (probe is not null)
        {
            if (probe.TitleId != 0)
            {
                key = EmulatorSettings.TitleIdKey(probe.TitleId);
            }

            if (!string.IsNullOrWhiteSpace(probe.TitleName))
            {
                titleName = probe.TitleName;
            }
        }
        else if (DiscTitleId.TryRead(path, out uint titleId, out string resolvedName))
        {
            key = EmulatorSettings.TitleIdKey(titleId);
            titleName = resolvedName;
        }

        if (TitleOverrides.Any(item => string.Equals(
                EmulatorSettings.CanonicalTitleKey(item.Path), key, StringComparison.OrdinalIgnoreCase)))
        {
            Shell.ShowToast("That title already has an override.");
            return;
        }

        TitleOverrides.Add(new TitleOverrideItem(
            key,
            new TitleOverride { RamMb = RamMb },
            RemoveTitleOverride,
            OfferableRenderers(),
            titleName,
            item => TuneTitleOverrideAsync(item)));
        Shell.ShowToast(titleName is null
            ? "Override added for this image (no XBE title id could be read)."
            : "Override added for title " + key);
    }

    /// <summary>Opens the full per-title tuning surface for one row.</summary>
    private async Task TuneTitleOverrideAsync(TitleOverrideItem? item)
    {
        if (item is null)
        {
            return;
        }

        Window? owner = Shell.Dialogs.Window;
        if (owner is null)
        {
            return;
        }

        uint titleId = EmulatorSettings.TryParseTitleIdKey(item.Path, out uint parsedTitleId)
            ? parsedTitleId
            : 0;
        TitleOverride working = item.ToOverride();
        var tuning = new TitleTuningViewModel(
            item.DisplayName,
            item.PathText,
            working,
            Shell.Config,
            RendererChoices.KeysForSelection(Shell.Config, working.Core),
            Shell.ReadInputPreview,
            Shell.TryPulseRumble,
            CoreRecommendationCatalog.Find(titleId),
            core => RendererChoices.KeysForSelection(Shell.Config, core),
            core => CoreFeatureSet.Resolve(Shell.Config, core));
        bool saved = await TitleTuningWindow.ShowAsync(owner, tuning).ConfigureAwait(true);
        if (saved)
        {
            item.LoadFrom(tuning.Build());
            Shell.ShowToast("Per-title settings updated - save settings to apply.");
        }
    }

    /// <summary>Public command: removes a per-title override row.</summary>
    [RelayCommand]
    private void RemoveTitleOverride(TitleOverrideItem? item)
    {
        if (item is null)
        {
            return;
        }

        TitleOverrides.Remove(item);
    }

    /// <summary>Returns the renderer keys a new or loaded override row can offer.</summary>
    private IReadOnlyList<string> OfferableRenderers()
    {
        return [.. RendererOptions.Select(option => option.Key)];
    }

    /// <summary>Public command: browses for the BIOS image.</summary>
    [RelayCommand]
    private async Task BrowseBiosAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync("Choose the Xbox BIOS image", FileDialogService.FirmwareTypes);
        if (path is not null)
        {
            BiosPath = path;
        }
    }

    /// <summary>Public command: browses for the MCPX boot ROM.</summary>
    [RelayCommand]
    private async Task BrowseMcpxAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync("Choose the 512-byte MCPX ROM", FileDialogService.FirmwareTypes);
        if (path is not null)
        {
            McpxRomPath = path;
        }
    }

    /// <summary>Public command: browses for the EEPROM image.</summary>
    [RelayCommand]
    private async Task BrowseEepromAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync("Choose the 256-byte EEPROM image", FileDialogService.FirmwareTypes);
        if (path is not null)
        {
            EepromPath = path;
        }
    }

    /// <summary>Public command: browses for a hard-disk image.</summary>
    [RelayCommand]
    private async Task BrowseHddAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync("Choose a hard-disk image", FileDialogService.DiskTypes);
        if (path is not null)
        {
            HddPath = path;
        }
    }

    /// <summary>Public command: browses for an explicit librashader runtime library.</summary>
    [RelayCommand]
    private async Task BrowseShaderRuntimeAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose the librashader runtime",
            FileDialogService.RuntimeLibraryTypes);
        if (path is not null)
        {
            ShaderRuntimePath = path;
        }
    }

    /// <summary>
    /// Public command: converts an Xbox-format Chihiro ISO into the FATX
    /// netboot image the Chihiro machine boots. The game files in these
    /// homebrew conversions are already decrypted; a raw GD-ROM is not.
    /// </summary>
    [RelayCommand]
    private async Task ConvertChihiroIsoAsync()
    {
        string? iso = await Shell.Dialogs.PickFileAsync(
            "Choose a Chihiro Xbox-format ISO",
            FileDialogService.ChihiroIsoTypes);
        if (iso is null)
        {
            return;
        }

        string suggested = Path.GetFileNameWithoutExtension(iso) + ".bin";
        string? output = await Shell.Dialogs.PickSaveFileAsync(
            "Save the Chihiro netboot image",
            suggested,
            FileDialogService.NetbootTypes);
        if (output is null)
        {
            return;
        }

        ChihiroConverting = true;
        ChihiroConvertStatus = "Converting...";
        try
        {
            var progress = new Progress<double>(
                value => ChihiroConvertStatus = $"Converting... {value * 100:0}%");
            ChihiroNetbootBuilder.Result result = await Task.Run(
                () => ChihiroNetbootBuilder.Build(iso, output, progress));
            ChihiroConvertStatus =
                $"Wrote {Path.GetFileName(result.OutputPath)} " +
                $"({result.ImageBytes / (1024 * 1024)} MiB game area, {result.GameId}).";
            ChihiroEnabled = true;
            Shell.ShowToast("Chihiro netboot image created.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or InvalidDataException or FileNotFoundException
                                              or DirectoryNotFoundException)
        {
            Log.Error(exception, "The Chihiro ISO conversion failed");
            ChihiroConvertStatus = "Conversion failed: " + exception.Message;
            Shell.ShowToast("Chihiro conversion failed: " + exception.Message);
        }
        finally
        {
            ChihiroConverting = false;
        }
    }

    /// <summary>
    /// Public command: converts a raw Redump GD-ROM cue/bin set into a netboot
    /// image. The game's small MAME key ZIP supplies the DES key and the
    /// loader; the high-density track is decrypted directly.
    /// </summary>
    [RelayCommand]
    private async Task ConvertChihiroGdRomAsync()
    {
        string? disc = await Shell.Dialogs.PickFileAsync(
            "Choose the game's cue sheet or CHD",
            FileDialogService.ChihiroDiscTypes);
        if (disc is null)
        {
            return;
        }

        string? key = await Shell.Dialogs.PickFileAsync(
            "Choose the game's MAME key ZIP",
            FileDialogService.KeyArchiveTypes);
        if (key is null)
        {
            return;
        }

        string suggested = Path.GetFileNameWithoutExtension(disc) + ".bin";
        string? output = await Shell.Dialogs.PickSaveFileAsync(
            "Save the Chihiro netboot image",
            suggested,
            FileDialogService.NetbootTypes);
        if (output is null)
        {
            return;
        }

        ChihiroConverting = true;
        ChihiroConvertStatus = "Converting...";
        try
        {
            var progress = new Progress<double>(
                value => ChihiroConvertStatus = $"Converting... {value * 100:0}%");
            ChihiroRedumpConverter.Result result = await Task.Run(
                () => ChihiroRedumpConverter.Convert(disc, key, output, progress));
            ChihiroConvertStatus =
                $"Wrote {Path.GetFileName(result.OutputPath)} " +
                $"({result.ImageBytes / (1024 * 1024)} MiB, {result.Loader} -> {result.FatxName}).";
            ChihiroEnabled = true;
            Shell.ShowToast("Chihiro netboot image created.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or InvalidDataException or FileNotFoundException
                                              or DirectoryNotFoundException
                                              or CryptographicException)
        {
            Log.Error(exception, "The Chihiro disc conversion failed");
            ChihiroConvertStatus = "Conversion failed: " + exception.Message;
            Shell.ShowToast("Chihiro conversion failed: " + exception.Message);
        }
        finally
        {
            ChihiroConverting = false;
        }
    }

    /// <summary>Public command: browses for the Chihiro firmware folder.</summary>
    [RelayCommand]
    private async Task BrowseChihiroFolderAsync()
    {
        string? folder = await Shell.Dialogs.PickFolderAsync("Choose the folder with the Chihiro firmware");
        if (folder is not null)
        {
            ChihiroFirmwareDirectory = folder;
        }
    }

    /// <summary>Public command: browses for one of the cabinet's card images.</summary>
    [RelayCommand]
    private async Task BrowseChihiroCardAsync(string? slot)
    {
        string? path = await Shell.Dialogs.PickFileAsync("Choose a Chihiro card image", FileDialogService.CardTypes);
        if (path is null)
        {
            return;
        }

        switch (slot)
        {
            case "hw210-slot1":
                ChihiroCardSlot1 = path;
                break;
            case "hw210-slot2":
                ChihiroCardSlot2 = path;
                break;
            case "hw210-gundam":
                ChihiroCardGundam = path;
                break;
            case "crp1231-mt1":
                ChihiroCardMt1 = path;
                break;
            case "crp1231-mt2":
                ChihiroCardMt2 = path;
                break;
        }
    }

    /// <summary>Public command: opens the folder where the core creates blank cards.</summary>
    [RelayCommand]
    private async Task OpenChihiroCardsFolderAsync()
    {
        string folder = ChihiroCardPaths.ResolveCardsDirectory();
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "The Chihiro cards folder could not be created: {Folder}", folder);
            Shell.ShowToast("Could not create the cards folder: " + exception.Message);
            return;
        }

        await Shell.Dialogs.OpenFolderAsync(folder);
    }

    /// <summary>Public command: browses for a disc image.</summary>
    [RelayCommand]
    private async Task BrowseDvdAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync("Choose a disc image", FileDialogService.DiscTypes);
        if (path is not null)
        {
            DvdPath = path;
        }
    }

    /// <summary>Public command: adds a library folder to the draft.</summary>
    [RelayCommand]
    private async Task AddLibraryFolderAsync()
    {
        string? folder = await Shell.Dialogs.PickFolderAsync("Choose a folder containing Xbox games");
        if (string.IsNullOrWhiteSpace(folder)
            || LibraryFolders.Any(item => string.Equals(item.Path, folder, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        LibraryFolders.Add(new LibraryFolderItem(folder, RemoveFolder));
        OnPropertyChanged(nameof(HasLibraryFolders));
    }

    /// <summary>Public command: removes a folder from the draft.</summary>
    [RelayCommand]
    private void RemoveLibraryFolder(LibraryFolderItem? folder)
    {
        if (folder is null)
        {
            return;
        }

        RemoveFolder(folder.Path);
    }

    private void RemoveFolder(string folder)
    {
        LibraryFolderItem? item = LibraryFolders.FirstOrDefault(
            candidate => string.Equals(candidate.Path, folder, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            LibraryFolders.Remove(item);
        }

        OnPropertyChanged(nameof(HasLibraryFolders));
    }

    /// <summary>Public command: opens the settings folder in the platform file manager.</summary>
    [RelayCommand]
    private Task OpenSettingsFolderAsync()
    {
        return Shell.Dialogs.OpenFolderAsync(SettingsFolder);
    }

    /// <summary>Public command: clears a configured path.</summary>
    [RelayCommand]
    private void ClearField(string? field)
    {
        switch (field)
        {
            case "bios":
                BiosPath = string.Empty;
                break;
            case "mcpx":
                McpxRomPath = string.Empty;
                break;
            case "eeprom":
                EepromPath = string.Empty;
                break;
            case "hdd":
                HddPath = string.Empty;
                break;
            case "dvd":
                DvdPath = string.Empty;
                break;
            case "chihiro-firmware":
                ChihiroFirmwareDirectory = string.Empty;
                break;
            case "chihiro-card-hw210-slot1":
                ChihiroCardSlot1 = string.Empty;
                break;
            case "chihiro-card-hw210-slot2":
                ChihiroCardSlot2 = string.Empty;
                break;
            case "chihiro-card-hw210-gundam":
                ChihiroCardGundam = string.Empty;
                break;
            case "chihiro-card-crp1231-mt1":
                ChihiroCardMt1 = string.Empty;
                break;
            case "chihiro-card-crp1231-mt2":
                ChihiroCardMt2 = string.Empty;
                break;
        }
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedAvPackChanged(KeyedOption? value)
    {
        OnPropertyChanged(nameof(IsAvPackVga));
    }

    partial void OnBiosPathChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(BiosStatusText));
        OnPropertyChanged(nameof(BiosPathValid));
        OnPropertyChanged(nameof(ShowBiosWarning));
        OnPropertyChanged(nameof(ChihiroReady));
        OnPropertyChanged(nameof(ChihiroStatusText));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnAutoSaveStateIntervalMinutesChanged(int value)
    {
        OnPropertyChanged(nameof(AutoSaveIntervalText));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnChihiroEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ChihiroReady));
        OnPropertyChanged(nameof(ChihiroStatusText));
    }

    partial void OnChihiroLinkCabinetsChanged(int value)
    {
        if (ChihiroLinkCabinet > value)
        {
            ChihiroLinkCabinet = value;
        }
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnChihiroFirmwareDirectoryChanged(string value)
    {
        OnPropertyChanged(nameof(ChihiroReady));
        OnPropertyChanged(nameof(ChihiroStatusText));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnXemuCorePathChanged(string value)
    {
        RefreshRenderers();
        RefreshAudioBackends();
        RefreshCoreAvailability();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedCoreSelectionChanged(KeyedOption? value)
    {
        OnPropertyChanged(nameof(IsExplicitCoreSelection));
        RefreshRenderers();
        RefreshAudioBackends();
        RefreshCoreAvailability();
    }

    /// <summary>
    /// Rebuilds the renderer list from what the selected core reports, keeping
    /// the current choice when it is still offered.
    /// </summary>
    /// <param name="preferredKey">Renderer key to select instead of the current choice.</param>
    private void RefreshRenderers(string? preferredKey = null)
    {
        _coreCapabilities = CoreCapabilities.Read(
            XemuPaths.ResolveCore(XemuCorePath, SelectedCoreSelection?.Key));
        ApplyCoreFeatures();
        RefreshCoreAvailability();
        _rendererState = RendererStateStore.Load();
        string selected = preferredKey ?? SelectedRenderer?.Key ?? CoreCapabilities.RendererOpenGl;
        RendererOptions = [.. RendererChoices.Keys(_coreCapabilities).Select(key => new KeyedOption(key, RendererChoices.Label(key)))];
        SelectedRenderer = RendererOptions.FirstOrDefault(
            option => string.Equals(option.Key, selected, StringComparison.Ordinal))
            ?? RendererOptions[0];
        OnPropertyChanged(nameof(RendererHint));
    }

    /// <summary>
    /// Rebuilds the capability-gated controls and option lists from the
    /// selected core's manifest.
    /// </summary>
    private void ApplyCoreFeatures()
    {
        _coreFeatures = CoreFeatureSet.For(_coreCapabilities);

        var filters = new List<KeyedOption>();
        IReadOnlyList<string> supportedFilters = _coreFeatures.SupportedPresentationFilters();
        foreach ((string key, string label) in XemuPresentationFilter.All)
        {
            if (supportedFilters.Contains(key, StringComparer.Ordinal))
            {
                filters.Add(new KeyedOption(key, label));
            }
        }

        FilterOptions = filters;
        if (SelectedFilter is null
            || !FilterOptions.Any(option => string.Equals(
                option.Key,
                SelectedFilter.Key,
                StringComparison.Ordinal)))
        {
            SelectedFilter = FilterOptions[0];
        }

        RamOptions = _coreFeatures.SupportsRam256 ? [64, 128, 256] : [64, 128];
        if (!RamOptions.Contains(RamMb))
        {
            RamMb = 128;
        }

        PresentModeOptions = _coreFeatures.SupportsAdvancedPresentModes
            ? AllPresentModeOptions
            : Core2PresentModeOptions;
        if (SelectedPresentMode is null
            || !PresentModeOptions.Any(option => string.Equals(
                option.Key,
                SelectedPresentMode.Key,
                StringComparison.Ordinal)))
        {
            SelectedPresentMode = PresentModeOptions[0];
        }

        NetworkProfileOptions = _coreFeatures.SupportsNetworkLan
            ? AllNetworkProfileOptions
            : _coreFeatures.SupportsNetworkLanUdp
                ? Core2LanNetworkProfileOptions
                : _coreFeatures.SupportsNetworkInsignia
                    ? Core2NetworkProfileOptions
                    : [AllNetworkProfileOptions[0]];
        if (SelectedNetworkProfile is null
            || !NetworkProfileOptions.Any(option => string.Equals(
                option.Key,
                SelectedNetworkProfile.Key,
                StringComparison.Ordinal)))
        {
            SelectedNetworkProfile = NetworkProfileOptions[0];
        }

        List<KeyedOption> communicatorOptions = _coreFeatures.IsSecondaryCore
            ? Core2CommunicatorSlotOptions
            : AllCommunicatorSlotOptions;
        if (!ReferenceEquals(_communicatorSlotOptions, communicatorOptions))
        {
            _communicatorSlotOptions = communicatorOptions;
            OnPropertyChanged(nameof(CommunicatorSlotOptions));
        }
        if (SelectedCommunicatorSlot is null
            || !communicatorOptions.Any(option => string.Equals(
                option.Key,
                SelectedCommunicatorSlot.Key,
                StringComparison.Ordinal)))
        {
            SelectedCommunicatorSlot = communicatorOptions[0];
        }

        if (!_coreFeatures.SupportsGdbstub)
        {
            GdbEnabled = false;
            GdbStartPaused = false;
            GdbAllowRemote = false;
        }

        if (!_coreFeatures.SupportsHdr)
        {
            GraphicsHdr = false;
        }

        if (!_coreFeatures.SupportsExclusiveFullscreen)
        {
            FullscreenExclusive = false;
        }

        if (!_coreFeatures.SupportsShaderRuntime)
        {
            ShaderRuntimePath = string.Empty;
        }

        if (!_coreFeatures.SupportsVulkanDevice)
        {
            PreferredVulkanDevice = string.Empty;
        }

        if (!_coreFeatures.SupportsSoftFpu)
        {
            HardFpu = true;
        }

        if (!_coreFeatures.SupportsCpuClock)
        {
            SelectedCpuClock = CpuClockOptions[0];
        }

        if (!_coreFeatures.SupportsMediaReadahead)
        {
            MediaReadahead = EmulatorSettings.DefaultMediaReadahead;
        }

        if (!_coreFeatures.SupportsAudioDspOptions)
        {
            UseDsp = true;
        }

        if (!_coreFeatures.SupportsAudioVoiceWorkers)
        {
            VoiceWorkers = 0;
        }

        IReadOnlyList<KeyedOption> encoderOptions =
            _coreFeatures.IsSecondaryCore && _coreFeatures.SupportsRecording
                ? Core2RecordingEncoderOptions
                : AllRecordingEncoderOptions;
        if (!ReferenceEquals(_recordingEncoderOptions, encoderOptions))
        {
            _recordingEncoderOptions = encoderOptions;
            OnPropertyChanged(nameof(RecordingEncoderOptions));
        }
        if (_coreFeatures.IsSecondaryCore && _coreFeatures.SupportsRecording)
        {
            SelectedRecordingEncoder = Core2RecordingEncoderOptions[0];
        }
        else if (SelectedRecordingEncoder is null
                 || !AllRecordingEncoderOptions.Any(option => string.Equals(
                     option.Key,
                     SelectedRecordingEncoder.Key,
                     StringComparison.Ordinal)))
        {
            SelectedRecordingEncoder = AllRecordingEncoderOptions[0];
        }

        if (_coreFeatures.IsSecondaryCore && !_coreFeatures.SupportsAudioDevice)
        {
            AudioDevice = string.Empty;
        }

        OnPropertyChanged(nameof(HasCoreRestrictions));
        OnPropertyChanged(nameof(CoreSupportNoticeText));
        OnPropertyChanged(nameof(ShowXemuFirmware));
        OnPropertyChanged(nameof(ShowXemuHdd));
        OnPropertyChanged(nameof(ShowConsoleProfile));
        OnPropertyChanged(nameof(ConsoleProfileHint));
        OnPropertyChanged(nameof(ShowChihiroSettings));
        OnPropertyChanged(nameof(ShowSaveStateSettings));
        OnPropertyChanged(nameof(ShowRecordingSettings));
        OnPropertyChanged(nameof(RecordingEncoderHeading));
        OnPropertyChanged(nameof(RecordingEncoderHint));
        OnPropertyChanged(nameof(RecordingFormatHint));
        OnPropertyChanged(nameof(ShowGuestMemorySettings));
        OnPropertyChanged(nameof(ShowModSettings));
        OnPropertyChanged(nameof(ShowAudioDspSettings));
        OnPropertyChanged(nameof(ShowVoiceWorkerSettings));
        OnPropertyChanged(nameof(ShowHdrSettings));
        OnPropertyChanged(nameof(ShowFrameRateLimitSettings));
        OnPropertyChanged(nameof(ShowFrameSkipSettings));
        OnPropertyChanged(nameof(ShowExclusiveFullscreenSettings));
        OnPropertyChanged(nameof(ShowDiagnosticsOverlaySettings));
        OnPropertyChanged(nameof(ShowStatsOverlaySettings));
        OnPropertyChanged(nameof(ShowOverlayStyleSettings));
        OnPropertyChanged(nameof(ShowVulkanDeviceSettings));
        OnPropertyChanged(nameof(ShowShaderRuntimeSettings));
        OnPropertyChanged(nameof(ShowSoftFpuSettings));
        OnPropertyChanged(nameof(ShowCpuClockSettings));
        OnPropertyChanged(nameof(ShowNetworkLanSettings));
        OnPropertyChanged(nameof(ShowNatForwardSettings));
        OnPropertyChanged(nameof(ShowDeveloperSettings));
        OnPropertyChanged(nameof(ShowMediaReadaheadSettings));
        OnPropertyChanged(nameof(IsInsigniaSelected));
        OnPropertyChanged(nameof(IsLanProfileSelected));
    }

    /// <summary>
    /// Updates the Settings core availability line from the selected core
    /// choice and manifest.
    /// </summary>
    private void RefreshCoreAvailability()
    {
        string selection = SelectedCoreSelection?.Key ?? EmulatorSettings.CoreSelectionAuto;
        string? corePath = XemuPaths.ResolveCore(XemuCorePath, selection);
        CoreCapabilities? capabilities = string.IsNullOrWhiteSpace(corePath)
            ? null
            : CoreCapabilities.Read(corePath);
        CoreAvailabilityText = CoreSelectionAvailability.Describe(
            capabilities,
            selection,
            corePath);
    }

    /// <summary>
    /// Rebuilds the audio backend list from what the selected core reports.
    /// </summary>
    /// <param name="preferredKey">Backend key to select instead of the current choice.</param>
    private void RefreshAudioBackends(string? preferredKey = null)
    {
        string selected = preferredKey ?? SelectedAudioBackend?.Key ?? AudioBackends.Auto;
        AudioBackendOptions = [.. AudioChoices.Keys(_coreCapabilities)
            .Select(key => new KeyedOption(key, AudioChoices.Label(key)))];
        _loadingAudioSettings = true;
        SelectedAudioBackend = AudioBackendOptions.FirstOrDefault(
            option => string.Equals(option.Key, selected, StringComparison.Ordinal))
            ?? AudioBackendOptions[0];
        _loadingAudioSettings = false;
        _lastAudioBackend = SelectedAudioBackend?.Key;
        OnPropertyChanged(nameof(AudioBackendHint));
        OnPropertyChanged(nameof(AudioDeviceHint));
        OnPropertyChanged(nameof(ShowAudioDeviceList));
        OnPropertyChanged(nameof(ShowAudioDeviceText));
        OnPropertyChanged(nameof(ShowAudioDeviceHint));
        OnPropertyChanged(nameof(ShowAudioLatency));
    }

    /// <summary>Public command: re-reads the output devices of the selected backend.</summary>
    [RelayCommand]
    private void RefreshAudioDevices()
    {
        string? backend = SelectedAudioBackend?.Key;
        string current = AudioDevice;
        AudioDeviceOptions.Clear();
        AudioDeviceOptions.Add(new KeyedOption(string.Empty, "System default"));
        IReadOnlyList<AudioDeviceInfo> devices = string.Equals(
                backend,
                AudioBackends.Wasapi,
                StringComparison.Ordinal)
            ? AudioDeviceService.EnumerateWasapi()
            : AudioDeviceService.Enumerate();
        foreach (AudioDeviceInfo device in devices)
        {
            AudioDeviceOptions.Add(new KeyedOption(device.Id, device.Name));
        }

        KeyedOption? match = AudioDeviceOptions.FirstOrDefault(
            option => string.Equals(option.Key, current, StringComparison.OrdinalIgnoreCase));
        if (match is null
            && !string.IsNullOrWhiteSpace(current)
            && IsDeviceListBackend(backend))
        {
            // Keep a saved device visible when it was unplugged, so the user
            // can see why the launch will fall back to the system default.
            match = new KeyedOption(current, "Missing device (" + current + ")");
            AudioDeviceOptions.Add(match);
        }

        SelectedAudioDevice = match ?? AudioDeviceOptions[0];
    }

    /// <summary>Public command: re-reads the pointer names from the last core log.</summary>
    [RelayCommand]
    private void RefreshChihiroPointers()
    {
        LoadChihiroPointers();
    }

    /// <summary>Rebuilds the P1/P2 pointer choices from the core's pointer log.</summary>
    /// <param name="preferredP1">Saved player-1 name, or null to keep the current choice.</param>
    /// <param name="preferredP2">Saved player-2 name, or null to keep the current choice.</param>
    private void LoadChihiroPointers(string? preferredP1 = null, string? preferredP2 = null)
    {
        string keyP1 = preferredP1 ?? SelectedChihiroPointerP1?.Key ?? string.Empty;
        string keyP2 = preferredP2 ?? SelectedChihiroPointerP2?.Key ?? string.Empty;

        ChihiroPointerOptions.Clear();
        ChihiroPointerOptions.Add(new KeyedOption(
            string.Empty, "Automatic (absolute first, then mice)"));

        string logPath = Path.Combine(SettingsFolder, "xemu", "xemu.log");
        foreach (ChihiroPointerDevice device in ChihiroPointerLog.Read(logPath))
        {
            ChihiroPointerOptions.Add(new KeyedOption(device.Name, device.Label));
        }

        SelectedChihiroPointerP1 = FindChihiroPointer(keyP1);
        SelectedChihiroPointerP2 = FindChihiroPointer(keyP2);
    }

    private KeyedOption FindChihiroPointer(string key)
    {
        KeyedOption? match = ChihiroPointerOptions.FirstOrDefault(
            option => string.Equals(option.Key, key, StringComparison.Ordinal));
        if (match is not null)
        {
            return match;
        }

        if (string.IsNullOrEmpty(key))
        {
            return ChihiroPointerOptions[0];
        }

        // Keep a pinned device visible after it is unplugged, so the user can
        // see why the launch falls back to automatic.
        match = new KeyedOption(key, key + " (not detected)");
        ChihiroPointerOptions.Add(match);
        return match;
    }

    partial void OnSelectedAudioBackendChanged(KeyedOption? value)
    {
        if (_loadingAudioSettings)
        {
            return;
        }

        string? backend = value?.Key;
        if (!string.Equals(_lastAudioBackend, backend, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(_lastAudioBackend)
            && !string.IsNullOrEmpty(backend))
        {
            // Device names and identifiers belong to one backend; do not pass
            // a PulseAudio/ALSA name to the other, or a DirectSound GUID to
            // WASAPI. Start the new backend on its own default.
            AudioDevice = string.Empty;
        }

        _lastAudioBackend = backend;
        if (IsDeviceListBackend(backend))
        {
            RefreshAudioDevices();
        }

        OnPropertyChanged(nameof(AudioDeviceHint));
        OnPropertyChanged(nameof(ShowAudioDeviceList));
        OnPropertyChanged(nameof(ShowAudioDeviceText));
        OnPropertyChanged(nameof(ShowAudioDeviceHint));
        OnPropertyChanged(nameof(ShowAudioLatency));
    }

    partial void OnSelectedAudioDeviceChanged(KeyedOption? value)
    {
        if (!_loadingAudioSettings && value is not null)
        {
            AudioDevice = value.Key;
        }
    }

    partial void OnSelectedAccentChanged(AccentOption? value)
    {
        if (value is null)
        {
            return;
        }

        foreach (AccentOption option in AccentOptions)
        {
            option.IsSelected = ReferenceEquals(option, value);
        }

        MainWindowViewModel.PreviewAccent(value.Key);
    }

    partial void OnSelectedThemeChanged(KeyedOption? value)
    {
        if (value is null)
        {
            return;
        }

        ThemeService.Apply(value.Key, SelectedAccent?.Key ?? Shell.Config.Accent);
    }

    partial void OnSelectedNetworkProfileChanged(KeyedOption? value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsInsigniaSelected));
        OnPropertyChanged(nameof(IsLanProfileSelected));
        RefreshInsigniaStatus();
    }

    partial void OnInsigniaPrimaryDnsChanged(string value)
    {
        _ = value;
        RefreshInsigniaStatus();
    }

    partial void OnInsigniaSecondaryDnsChanged(string value)
    {
        _ = value;
        RefreshInsigniaStatus();
    }

    partial void OnIsTestingInsigniaChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsNotTestingInsignia));
    }

    /// <summary>Public command: opens the Insignia setup and account page.</summary>
    [RelayCommand]
    private async Task OpenInsigniaAccountAsync()
    {
        try
        {
            await Shell.Dialogs.OpenUriAsync(new Uri(InsigniaCatalog.AccountUrl)).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Shell.AddLog(
                LogLevel.Warning,
                "Could not open the Insignia account page: " + exception.Message,
                reportBug: false,
                category: LogCategory.Network);
            Shell.ShowToast("Could not open the Insignia account page.");
        }
    }

    /// <summary>Public command: probes DHCP, DNS and TCP reachability for Insignia.</summary>
    [RelayCommand]
    private async Task TestInsigniaAsync()
    {
        if (IsTestingInsignia)
        {
            return;
        }

        IsTestingInsignia = true;
        InsigniaDhcpStatus = "Guest DHCP: checking...";
        InsigniaDnsStatus = "DNS: querying " + InsigniaPrimaryDns.Trim() + " for " + InsigniaDiagnostics.ProbeHost + "...";
        InsigniaTcpStatus = "TCP: waiting for DNS...";
        try
        {
            var request = new InsigniaProbeRequest(
                IsInsigniaSelected,
                Shell.IsNetplayActive,
                Shell.IsRunning,
                InsigniaPrimaryDns,
                InsigniaSecondaryDns,
                IsLanProfileSelected);
            InsigniaProbeResult result = await InsigniaDiagnostics
                .ProbeAsync(request)
                .ConfigureAwait(true);
            InsigniaDhcpStatus = result.DhcpStatus;
            InsigniaDnsStatus = result.DnsStatus;
            InsigniaTcpStatus = result.TcpStatus;
            Shell.AddLog(
                result.DnsReachable && result.TcpReachable ? LogLevel.Info : LogLevel.Warning,
                "Insignia test - " + result.DhcpStatus + " " + result.DnsStatus + " " + result.TcpStatus,
                reportBug: false,
                category: LogCategory.Network);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            InsigniaDhcpStatus = "Guest DHCP: test interrupted.";
            InsigniaDnsStatus = "DNS: " + exception.Message;
            InsigniaTcpStatus = "TCP: not tested.";
            Shell.AddLog(
                LogLevel.Warning,
                "Insignia test failed: " + exception.Message,
                reportBug: false,
                category: LogCategory.Network);
        }
        finally
        {
            IsTestingInsignia = false;
        }
    }

    private void RefreshInsigniaStatus()
    {
        bool primaryValid = NetworkSettings.IsValidIpv4(InsigniaPrimaryDns);
        bool secondaryValid = NetworkSettings.IsValidIpv4(InsigniaSecondaryDns);
        InsigniaDnsValidationText = primaryValid && secondaryValid
            ? "Both resolver addresses are valid IPv4."
            : "Enter valid IPv4 addresses for both resolvers (for example 46.101.64.175 and 8.8.8.8).";
        if (!IsInsigniaSelected)
        {
            InsigniaStatusText = IsLanProfileSelected
                ? "Insignia profile is off. The LAN adapter profile bridges the console through the selected host adapter; System Link rooms use the shell LAN bridge."
                : "Insignia profile is off. Ordinary launches use the core NAT default DNS; System Link rooms use the LAN bridge.";
            return;
        }

        if (Shell.IsNetplayActive)
        {
            InsigniaStatusText =
                "System Link is active. System Link and Insignia are mutually exclusive per launch; the Insignia DNS profile is not applied to this session.";
            return;
        }

        if (Shell.IsRunning)
        {
            InsigniaStatusText =
                "Insignia is selected. The running session keeps the network profile it launched with; restart the game to apply changes.";
            return;
        }

        if (!primaryValid)
        {
            InsigniaStatusText = "Insignia is selected but the primary resolver is not a valid IPv4 address.";
            return;
        }

        InsigniaStatusText =
            "Insignia is selected. The next launch uses the core NAT DHCP with guest DNS "
            + InsigniaPrimaryDns.Trim() + ". Secondary " + InsigniaSecondaryDns.Trim()
            + " is the public fallback for manual dashboard setup. XGrid never stores Xbox Live account credentials.";
    }
}
