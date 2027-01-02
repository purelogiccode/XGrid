using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// One editable per-title setting. A choice row shows the inherited option plus
/// the supported values; a numeric row is a text box where empty means inherit.
/// </summary>
public sealed class TitleFieldRow : ObservableObject
{
    private readonly Func<string?> _get;
    private readonly Action<string?> _set;
    private KeyedOption _selectedOption;
    private string _text;
    private bool _isVisible = true;

    /// <summary>Creates a row.</summary>
    /// <param name="key">Stable field key used by tests and summaries.</param>
    /// <param name="label">Field label.</param>
    /// <param name="hint">Optional supporting text.</param>
    /// <param name="options">Choice list; empty makes this a numeric text row.</param>
    /// <param name="inheritLabel">Text for empty/inherit in a numeric row.</param>
    /// <param name="get">Reads the current value, or null when inherited.</param>
    /// <param name="set">Writes a value, or null to inherit.</param>
    /// <param name="offLabel">
    /// Optional label for an explicit empty-string override (for example Off
    /// or Defaults). Null leaves the row as a plain text field.
    /// </param>
    public TitleFieldRow(
        string key,
        string label,
        string hint,
        IReadOnlyList<KeyedOption> options,
        string inheritLabel,
        Func<string?> get,
        Action<string?> set,
        string? offLabel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(inheritLabel);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        Key = key;
        Label = label;
        Hint = hint;
        Options = options;
        InheritLabel = inheritLabel;
        SupportsExplicitOff = offLabel is not null;
        OffLabel = offLabel ?? string.Empty;
        _get = get;
        _set = set;
        string? current = get();
        _selectedOption = options.Count == 0
            ? new KeyedOption(string.Empty, inheritLabel)
            : options.FirstOrDefault(option => string.Equals(option.Key, current, StringComparison.Ordinal))
              ?? options[0];
        _text = current ?? string.Empty;
        ResetCommand = new RelayCommand(Reset);
    }

    /// <summary>Gets the stable field key.</summary>
    public string Key { get; }

    /// <summary>Gets the display label.</summary>
    public string Label { get; }

    /// <summary>Gets the optional supporting text.</summary>
    public string Hint { get; }

    /// <summary>Gets a value indicating whether this row has supporting text.</summary>
    public bool HasHint => Hint.Length > 0;

    /// <summary>Gets a value indicating whether the selected core offers this field.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set => SetProperty(ref _isVisible, value);
    }

    /// <summary>Gets the choice list; it is empty for a numeric row.</summary>
    public IReadOnlyList<KeyedOption> Options { get; private set; }

    /// <summary>Gets a value indicating whether this row is a choice list.</summary>
    public bool HasOptions => Options.Count > 0;

    /// <summary>Gets the inherit watermark for a numeric row.</summary>
    public string InheritLabel { get; }

    /// <summary>Gets a value indicating whether a text row can explicitly override to an empty string.</summary>
    public bool SupportsExplicitOff { get; }

    /// <summary>Gets the checkbox label for the explicit empty-string override.</summary>
    public string OffLabel { get; }

    /// <summary>Gets the watermark for the text box.</summary>
    public string TextPlaceholder => IsOff ? OffLabel : InheritLabel;

    /// <summary>Gets a value indicating whether the title overrides this field.</summary>
    public bool IsOverridden => _get() is not null;

    /// <summary>
    /// Gets or sets a value indicating whether a text row holds the explicit
    /// empty-string override rather than inheriting. Setting it false restores
    /// inheritance; editing the text leaves the explicit-off state.
    /// </summary>
    public bool IsOff
    {
        get => SupportsExplicitOff
            && string.Equals(_get(), string.Empty, StringComparison.Ordinal);
        set
        {
            if (!SupportsExplicitOff || value == IsOff)
            {
                return;
            }

            if (value)
            {
                if (_text.Length != 0)
                {
                    _text = string.Empty;
                    OnPropertyChanged(nameof(Text));
                }

                _set(string.Empty);
            }
            else
            {
                _set(string.IsNullOrWhiteSpace(_text) ? null : _text.Trim());
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(TextPlaceholder));
        }
    }

    /// <summary>Gets or sets the selected choice.</summary>
    public KeyedOption SelectedOption
    {
        get => _selectedOption;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (SetProperty(ref _selectedOption, value))
            {
                _set(value.Key.Length == 0 ? null : value.Key);
                OnPropertyChanged(nameof(IsOverridden));
            }
        }
    }

    /// <summary>Gets or sets the row text; an empty value inherits.</summary>
    public string? Text
    {
        get => _text;
        set
        {
            string text = value ?? string.Empty;
            if (SetProperty(ref _text, text))
            {
                _set(string.IsNullOrWhiteSpace(text) ? null : text.Trim());
                OnPropertyChanged(nameof(IsOff));
                OnPropertyChanged(nameof(IsOverridden));
                OnPropertyChanged(nameof(TextPlaceholder));
            }
        }
    }

    /// <summary>Gets the command that clears this field back to inherit.</summary>
    public IRelayCommand ResetCommand { get; }

    /// <summary>Shows or hides this row when the selected core changes.</summary>
    /// <param name="visible">True to show the field.</param>
    public void SetVisible(bool visible)
    {
        IsVisible = visible;
    }

    /// <summary>
    /// Replaces the choice list when a dependency changes, such as the core
    /// used for this title. A selected value the new list no longer offers
    /// falls back to inherit rather than staying on an unsupported choice.
    /// </summary>
    /// <param name="options">New choice list.</param>
    public void ReplaceOptions(IReadOnlyList<KeyedOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0)
        {
            throw new ArgumentException("A choice row needs at least one option.", nameof(options));
        }

        Options = options;
        string? current = _get();
        KeyedOption match = options.FirstOrDefault(option =>
                               option.Key.Length == 0
                                   ? string.IsNullOrEmpty(current)
                                   : string.Equals(option.Key, current, StringComparison.Ordinal))
                           ?? options[0];
        if (!ReferenceEquals(match, _selectedOption))
        {
            _selectedOption = match;
        }

        if (match.Key.Length == 0 && !string.IsNullOrEmpty(current))
        {
            _set(null);
        }

        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(HasOptions));
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(IsOverridden));
    }

    /// <summary>Clears this field back to inherit.</summary>
    public void Reset()
    {
        if (HasOptions)
        {
            SelectedOption = Options[0];
        }
        else
        {
            if (_text.Length != 0)
            {
                _text = string.Empty;
                OnPropertyChanged(nameof(Text));
            }

            _set(null);
        }

        OnPropertyChanged(nameof(IsOverridden));
        OnPropertyChanged(nameof(IsOff));
        OnPropertyChanged(nameof(TextPlaceholder));
    }

    /// <summary>Re-reads the value after a bulk edit.</summary>
    public void Refresh()
    {
        string? current = _get();
        if (HasOptions)
        {
            KeyedOption match = Options.FirstOrDefault(
                option => string.Equals(option.Key, current, StringComparison.Ordinal)) ?? Options[0];
            if (!ReferenceEquals(match, _selectedOption))
            {
                _selectedOption = match;
                OnPropertyChanged(nameof(SelectedOption));
            }
        }
        else
        {
            string text = current ?? string.Empty;
            if (!string.Equals(text, _text, StringComparison.Ordinal))
            {
                _text = text;
                OnPropertyChanged(nameof(Text));
            }
        }

        OnPropertyChanged(nameof(IsOverridden));
        OnPropertyChanged(nameof(IsOff));
        OnPropertyChanged(nameof(TextPlaceholder));
    }
}

/// <summary>A labelled group of per-title setting rows.</summary>
public sealed class TitleFieldGroup : ObservableObject
{
    private bool _isVisible = true;

    /// <summary>Creates a group of rows.</summary>
    /// <param name="label">Group heading.</param>
    /// <param name="rows">Rows shown under the heading.</param>
    public TitleFieldGroup(string label, IReadOnlyList<TitleFieldRow> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(rows);
        Label = label;
        Rows = rows;
    }

    /// <summary>Gets the group heading.</summary>
    public string Label { get; }

    /// <summary>Gets the rows shown under the heading.</summary>
    public IReadOnlyList<TitleFieldRow> Rows { get; }

    /// <summary>Gets a value indicating whether the group has any visible row.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set => SetProperty(ref _isVisible, value);
    }

    /// <summary>Updates the group visibility after a core change.</summary>
    /// <param name="visible">True when at least one row is visible.</param>
    public void SetVisible(bool visible)
    {
        IsVisible = visible;
    }
}

/// <summary>
/// Builds and edits the nullable graphics delta for one title. Every row has an
/// inline inherit option, and resetting all rows returns the title to the
/// global configuration.
/// </summary>
public sealed class TitleGraphicsEditor
{
    private static readonly KeyedOption[] ToggleOptions =
    [
        new(string.Empty, "Inherit"),
        new("true", "On"),
        new("false", "Off"),
    ];

    private readonly TitleOverride _value;
    private readonly Dictionary<string, TitleFieldRow> _rows;
    private readonly KeyedOption[] _allRamOptions;
    private readonly KeyedOption[] _core2RamOptions;
    private readonly KeyedOption[] _allFilterOptions;
    private readonly KeyedOption[] _allPresentModeOptions;
    private readonly KeyedOption[] _basicPresentModeOptions;

    /// <summary>Creates the editor for a title and the saved global settings.</summary>
    /// <param name="value">Title override being edited.</param>
    /// <param name="global">Saved global configuration.</param>
    /// <param name="rendererKeys">Renderer keys the selected core reports.</param>
    /// <param name="rendererKeysForCore">
    /// Optional resolver for the renderer choices after the user changes the
    /// per-title Core row. Null keeps the supplied renderer keys.
    /// </param>
    /// <param name="featuresForCore">
    /// Optional resolver for the core capabilities after the user changes the
    /// per-title Core row. Null keeps every setting visible.
    /// </param>
    public TitleGraphicsEditor(
        TitleOverride value,
        EmulatorSettings global,
        IReadOnlyList<string> rendererKeys,
        Func<string?, IReadOnlyList<string>>? rendererKeysForCore = null,
        Func<string?, CoreFeatureSet>? featuresForCore = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(rendererKeys);
        _value = value;

        KeyedOption[] ramOptions =
        [
            new(string.Empty, "Inherit (" + global.RamMb.ToString(CultureInfo.InvariantCulture) + " MB)"),
            new("64", "64 MB"),
            new("128", "128 MB"),
            new("256", "256 MB (experimental)"),
        ];
        _allRamOptions = ramOptions;
        _core2RamOptions = [ramOptions[0], ramOptions[1], ramOptions[2]];
        KeyedOption[] filterOptions =
        [
            new(string.Empty, "Inherit (" + FilterLabel(global.Filter) + ")"),
            .. XemuPresentationFilter.All.Select(filter => new KeyedOption(filter.Key, filter.Label)),
        ];
        _allFilterOptions = filterOptions;
        KeyedOption[] cpuClockOptions =
        [
            new(string.Empty, "Inherit (" + XemuCpuClock.Label(global.CpuClock) + ")"),
            new(XemuCpuClock.Off, "Off (uncapped)"),
            new(XemuCpuClock.Stock, "Stock Xbox (733 MHz)"),
            new(XemuCpuClock.Boost, "1.4 GHz (modded)"),
        ];
        KeyedOption[] RendererOptionsFor(IReadOnlyList<string> keys) =>
        [
            new(string.Empty, "Inherit (" + RendererLabel(global.Graphics.Renderer) + ")"),
            .. RendererKeys(keys).Select(key => new KeyedOption(key, RendererLabel(key))),
        ];
        KeyedOption[] presentModeOptions =
        [
            new(string.Empty, "Inherit (" + PresentModeLabel(global.Graphics.PresentMode) + ")"),
            new(GraphicsSettings.PresentModeAuto, "Auto"),
            new(GraphicsSettings.PresentModeVsync, "VSync"),
            new(GraphicsSettings.PresentModeMailbox, "Mailbox"),
            new(GraphicsSettings.PresentModeImmediate, "Immediate"),
            new(GraphicsSettings.PresentModeVrr, "Variable refresh"),
        ];
        _allPresentModeOptions = presentModeOptions;
        _basicPresentModeOptions = [presentModeOptions[0], presentModeOptions[1], presentModeOptions[2]];
        KeyedOption[] hdrFormatOptions =
        [
            new(string.Empty, "Inherit (" + HdrFormatLabel(global.Graphics.HdrFormat) + ")"),
            new(GraphicsSettings.HdrFormatHdr10, "HDR10"),
            new(GraphicsSettings.HdrFormatScRgb, "scRGB"),
        ];
        KeyedOption[] toneMapOptions =
        [
            new(string.Empty, "Inherit (" + ToneMapLabel(global.Graphics.HdrToneMap) + ")"),
            new(GraphicsSettings.ToneMapClip, "Clip"),
            new(GraphicsSettings.ToneMapSoft, "Soft roll-off"),
        ];
        KeyedOption[] filteringOptions =
        [
            new(string.Empty, "Inherit (" + FilteringLabel(global.Graphics.Filtering) + ")"),
            new(GraphicsSettings.FilterLinear, "Linear"),
            new(GraphicsSettings.FilterNearest, "Nearest"),
        ];
        KeyedOption[] anisotropyOptions =
        [
            new(string.Empty, "Inherit (" + AnisotropyLabel(global.Graphics.Anisotropy) + ")"),
            .. GraphicsSettings.AnisotropyOptions.Select(level => new KeyedOption(
                level.ToString(CultureInfo.InvariantCulture),
                AnisotropyLabel(level))),
        ];
        KeyedOption[] downsampleOptions =
        [
            new(string.Empty, "Inherit (" + DownsampleLabel(global.Graphics.Downsample) + ")"),
            .. GraphicsSettings.DownsampleOptions.Select(factor => new KeyedOption(
                factor.ToString(CultureInfo.InvariantCulture),
                DownsampleLabel(factor))),
        ];
        KeyedOption[] startupSizeOptions =
        [
            new(string.Empty, "Inherit (" + global.Graphics.StartupSize + ")"),
            .. GraphicsSettings.StartupSizes.Select(size => new KeyedOption(size, size)),
        ];
        KeyedOption[] frameRateOptions =
        [
            new(string.Empty, "Inherit (" + FrameRateLabel(global.Graphics.FrameRateLimit) + ")"),
            .. GraphicsSettings.FrameRateLimits.Select(limit => new KeyedOption(
                limit.ToString(CultureInfo.InvariantCulture),
                limit == GraphicsSettings.FrameRateLimitAuto
                    ? "Auto (display refresh)"
                    : limit == 0
                        ? "Unlimited"
                        : limit.ToString(CultureInfo.InvariantCulture) + " fps")),
        ];
        KeyedOption[] aspectOptions =
        [
            new(string.Empty, "Inherit (" + AspectLabel(global.Graphics.AspectRatio) + ")"),
            new("auto", "Auto"),
            new("native", "Native"),
            new("4x3", "4:3"),
            new("16x9", "16:9"),
        ];
        KeyedOption[] fitOptions =
        [
            new(string.Empty, "Inherit (" + FitLabel(global.Graphics.Fit) + ")"),
            new("scale", "Scale"),
            new("center", "Center"),
            new("stretch", "Stretch"),
        ];
        KeyedOption[] avPackOptions =
        [
            new(string.Empty, "Inherit (" + global.Graphics.AvPack + ")"),
            .. GraphicsSettings.AvPacks.Select(pack => new KeyedOption(pack, pack)),
        ];
        KeyedOption[] videoAspectOptions =
        [
            new(
                string.Empty,
                "Inherit (" + EepromSettings.VideoAspectLabel(global.Eeprom.VideoAspect) + ")"),
            new(EepromSettings.VideoAspectNormal, "Normal"),
            new(EepromSettings.VideoAspectWidescreen, "Widescreen"),
            new(EepromSettings.VideoAspectLetterbox, "Letterbox"),
        ];
        KeyedOption[] coreOptions =
        [
            new(
                string.Empty,
                "Inherit (" + EmulatorSettings.CoreSelectionLabel(global.CoreSelection, global.XemuCorePath) + ")"),
            new(CoreCapabilities.CoreXGrid, EmulatorSettings.LleCoreLabel),
            new(CoreCapabilities.CoreXBased, EmulatorSettings.HleCoreLabel),
        ];

        TitleFieldRow rendererRow = ChoiceRow(
            "renderer",
            "Renderer",
            "The list follows the selected core's reported renderers.",
            RendererOptionsFor(rendererKeys),
            () => _value.Graphics?.Renderer,
            key => SetGraphics(graphics => graphics.Renderer = key));
        TitleFieldRow coreRow = ChoiceRow(
            "core",
            "Core",
            "Which emulation core launches this title; Inherit follows the global Settings selection.",
            coreOptions,
            () => _value.Core,
            key =>
            {
                _value.Core = key;
                rendererRow.ReplaceOptions(RendererOptionsFor(
                    rendererKeysForCore?.Invoke(_value.Core) ?? rendererKeys));
                ApplyCoreFeatures(featuresForCore?.Invoke(_value.Core) ?? CoreFeatureSet.Unknown);
            });

        var groups = new List<TitleFieldGroup>
        {
            new(
                "Core",
                [
                    coreRow,
                ]),
            new(
                "Memory and presentation",
                [
                    ChoiceRow(
                        "ram",
                        "Guest memory",
                        "64 MB is retail; 128 MB matches debug-kit hardware; 256 MB is experimental.",
                        ramOptions,
                        () => _value.RamMb?.ToString(CultureInfo.InvariantCulture),
                        key => _value.RamMb = ParseInt(key)),
                    ChoiceRow(
                        "filter",
                        "Presentation filter",
                        "The core applies this filter in its final blit.",
                        filterOptions,
                        () => _value.Filter,
                        key => _value.Filter = key),
                    ChoiceRow(
                        "cpu-clock",
                        "CPU clock",
                        "Caps guest instruction issue to the selected console clock; Off runs uncapped.",
                        cpuClockOptions,
                        () => _value.CpuClock,
                        key => _value.CpuClock = key),
                ]),
            new(
                "Renderer and frame pacing",
                [
                    rendererRow,
                    ChoiceRow(
                        "present-mode",
                        "Present mode",
                        "Vulkan only. Auto follows the VSync switch.",
                        presentModeOptions,
                        () => _value.Graphics?.PresentMode,
                        key => SetGraphics(graphics => graphics.PresentMode = key)),
                    ToggleRow(
                        "vsync",
                        "VSync",
                        "Wait for vertical sync when presenting.",
                        ToggleOptions,
                        () => _value.Graphics?.VSync,
                        enabled => SetGraphics(graphics => graphics.VSync = enabled)),
                    ChoiceRow(
                        "frame-rate-limit",
                        "Frame-rate limit",
                        "Limits presentation only; the guest clock is unaffected.",
                        frameRateOptions,
                        () => _value.Graphics?.FrameRateLimit?.ToString(CultureInfo.InvariantCulture),
                        key => SetGraphics(graphics => graphics.FrameRateLimit = ParseInt(key))),
                    ToggleRow(
                        "frame-skip",
                        "Frame skip",
                        "Drop missed presentation deadlines instead of bursting them.",
                        ToggleOptions,
                        () => _value.Graphics?.FrameSkip,
                        enabled => SetGraphics(graphics => graphics.FrameSkip = enabled)),
                    ToggleRow(
                        "fullscreen",
                        "Fullscreen on startup",
                        "The core window starts fullscreen.",
                        ToggleOptions,
                        () => _value.Graphics?.FullscreenOnStartup,
                        enabled => SetGraphics(graphics => graphics.FullscreenOnStartup = enabled)),
                    ToggleRow(
                        "exclusive-fullscreen",
                        "Exclusive fullscreen",
                        "Use exclusive presentation when fullscreen.",
                        ToggleOptions,
                        () => _value.Graphics?.FullscreenExclusive,
                        enabled => SetGraphics(graphics => graphics.FullscreenExclusive = enabled)),
                    ChoiceRow(
                        "startup-size",
                        "Startup size",
                        "The core window's initial size.",
                        startupSizeOptions,
                        () => _value.Graphics?.StartupSize,
                        key => SetGraphics(graphics => graphics.StartupSize = key)),
                    TextRow(
                        "surface-scale",
                        "Surface scale",
                        "1 to 8; higher values render more internal pixels.",
                        "Inherit (" + global.Graphics.SurfaceScale.ToString(CultureInfo.InvariantCulture) + "x)",
                        () => Value(_value.Graphics?.SurfaceScale?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.SurfaceScale = ParseInt(text))),
                ]),
            new(
                "Image",
                [
                    ChoiceRow(
                        "filtering",
                        "Texture filtering",
                        "Core texture sampling for this title.",
                        filteringOptions,
                        () => _value.Graphics?.Filtering,
                        key => SetGraphics(graphics => graphics.Filtering = key)),
                    ChoiceRow(
                        "aspect-ratio",
                        "Aspect ratio",
                        "How the console picture is fitted into the window.",
                        aspectOptions,
                        () => _value.Graphics?.AspectRatio,
                        key => SetGraphics(graphics => graphics.AspectRatio = key)),
                    ChoiceRow(
                        "fit",
                        "Fit",
                        "Scale, center or stretch the console picture.",
                        fitOptions,
                        () => _value.Graphics?.Fit,
                        key => SetGraphics(graphics => graphics.Fit = key)),
                    TextRow(
                        "overscan",
                        "Overscan",
                        "Percentage cropped from every edge; negative values add a border (-20 to 20).",
                        "Inherit (" + global.Graphics.Overscan.ToString(CultureInfo.InvariantCulture) + "%)",
                        () => Value(_value.Graphics?.Overscan?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.Overscan = ParseInt(text))),
                    TextRow(
                        "crop-left",
                        "Crop left",
                        "Console pixels cut off the left edge (0 to 96).",
                        "Inherit (" + global.Graphics.CropLeft.ToString(CultureInfo.InvariantCulture) + " px)",
                        () => Value(_value.Graphics?.CropLeft?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.CropLeft = ParseInt(text))),
                    TextRow(
                        "crop-right",
                        "Crop right",
                        "Console pixels cut off the right edge (0 to 96).",
                        "Inherit (" + global.Graphics.CropRight.ToString(CultureInfo.InvariantCulture) + " px)",
                        () => Value(_value.Graphics?.CropRight?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.CropRight = ParseInt(text))),
                    TextRow(
                        "crop-top",
                        "Crop top",
                        "Console pixels cut off the top edge (0 to 72).",
                        "Inherit (" + global.Graphics.CropTop.ToString(CultureInfo.InvariantCulture) + " px)",
                        () => Value(_value.Graphics?.CropTop?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.CropTop = ParseInt(text))),
                    TextRow(
                        "crop-bottom",
                        "Crop bottom",
                        "Console pixels cut off the bottom edge (0 to 72).",
                        "Inherit (" + global.Graphics.CropBottom.ToString(CultureInfo.InvariantCulture) + " px)",
                        () => Value(_value.Graphics?.CropBottom?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.CropBottom = ParseInt(text))),
                    ToggleRow(
                        "fxaa",
                        "FXAA",
                        "Smooth jagged source edges during presentation.",
                        ToggleOptions,
                        () => _value.Graphics?.Fxaa,
                        enabled => SetGraphics(graphics => graphics.Fxaa = enabled)),
                    ChoiceRow(
                        "anisotropy",
                        "Anisotropic filtering",
                        "0 keeps the guest request; higher values raise mipmapped linear textures.",
                        anisotropyOptions,
                        () => _value.Graphics?.Anisotropy?.ToString(CultureInfo.InvariantCulture),
                        key => SetGraphics(graphics => graphics.Anisotropy = ParseInt(key))),
                    ChoiceRow(
                        "downsample",
                        "Downsampling",
                        "Average the internal frame down to the console resolution times this factor before scaling.",
                        downsampleOptions,
                        () => _value.Graphics?.Downsample?.ToString(CultureInfo.InvariantCulture),
                        key => SetGraphics(graphics => graphics.Downsample = ParseInt(key))),
                    TextRow(
                        "shader-preset",
                        "Shader preset",
                        "Vulkan .slangp path; leave empty to inherit, or choose Off to disable the global preset.",
                        "Inherit (" + PresetLabel(global.Graphics.ShaderPreset) + ")",
                        () => Value(_value.Graphics?.ShaderPreset),
                        text => SetGraphics(graphics => graphics.ShaderPreset = text),
                        offLabel: "Off"),
                    TextRow(
                        "shader-preset-params",
                        "Shader preset parameters",
                        "Semicolon-separated name=value pairs for the preset; choose Defaults to clear global parameters.",
                        "Inherit (" + PresetParamsLabel(global.Graphics.ShaderPresetParams) + ")",
                        () => Value(_value.Graphics?.ShaderPresetParams),
                        text => SetGraphics(graphics => graphics.ShaderPresetParams = text),
                        offLabel: "Defaults"),
                    ToggleRow(
                        "integer-scale",
                        "Integer scale",
                        "Magnify by whole multiples of the aspect-corrected size.",
                        ToggleOptions,
                        () => _value.Graphics?.IntegerScale,
                        enabled => SetGraphics(graphics => graphics.IntegerScale = enabled)),
                    TextRow(
                        "brightness",
                        "Brightness",
                        "Final-blit brightness, -100 to 100%.",
                        "Inherit (" + Percent(global.Graphics.Brightness) + ")",
                        () => Value(_value.Graphics?.Brightness?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.Brightness = ParseInt(text))),
                    TextRow(
                        "contrast",
                        "Contrast",
                        "Final-blit contrast, -100 to 100%.",
                        "Inherit (" + Percent(global.Graphics.Contrast) + ")",
                        () => Value(_value.Graphics?.Contrast?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.Contrast = ParseInt(text))),
                    TextRow(
                        "saturation",
                        "Saturation",
                        "Final-blit saturation, -100 to 100%.",
                        "Inherit (" + Percent(global.Graphics.Saturation) + ")",
                        () => Value(_value.Graphics?.Saturation?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.Saturation = ParseInt(text))),
                    TextRow(
                        "gamma",
                        "Gamma",
                        "Display gamma, 50 to 300%; 100% is neutral.",
                        "Inherit (" + Percent(global.Graphics.Gamma) + ")",
                        () => Value(_value.Graphics?.Gamma?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.Gamma = ParseInt(text))),
                ]),
            new(
                "HDR",
                [
                    ToggleRow(
                        "hdr",
                        "HDR output",
                        "Vulkan only; the display must also have HDR enabled.",
                        ToggleOptions,
                        () => _value.Graphics?.Hdr,
                        enabled => SetGraphics(graphics => graphics.Hdr = enabled)),
                    ChoiceRow(
                        "hdr-format",
                        "HDR format",
                        "HDR10 or 16-bit float scRGB.",
                        hdrFormatOptions,
                        () => _value.Graphics?.HdrFormat,
                        key => SetGraphics(graphics => graphics.HdrFormat = key)),
                    TextRow(
                        "hdr-paper-white",
                        "Paper white",
                        "SDR white level in nits; 0 follows the desktop.",
                        "Inherit (" + global.Graphics.HdrPaperWhiteNits.ToString(CultureInfo.InvariantCulture) + " nits)",
                        () => Value(_value.Graphics?.HdrPaperWhiteNits?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.HdrPaperWhiteNits = ParseInt(text))),
                    TextRow(
                        "hdr-peak",
                        "Peak white",
                        "Highlight level in nits, 400 to 4000.",
                        "Inherit (" + global.Graphics.HdrPeakNits.ToString(CultureInfo.InvariantCulture) + " nits)",
                        () => Value(_value.Graphics?.HdrPeakNits?.ToString(CultureInfo.InvariantCulture)),
                        text => SetGraphics(graphics => graphics.HdrPeakNits = ParseInt(text))),
                    ChoiceRow(
                        "hdr-tone-map",
                        "Tone map",
                        "Clip at the peak level or roll highlights off below it.",
                        toneMapOptions,
                        () => _value.Graphics?.HdrToneMap,
                        key => SetGraphics(graphics => graphics.HdrToneMap = key)),
                ]),
            new(
                "Reported output",
                [
                    ChoiceRow(
                        "av-pack",
                        "AV pack",
                        "The cable the SMC reports to the game.",
                        avPackOptions,
                        () => _value.Graphics?.AvPack,
                        key => SetGraphics(graphics => graphics.AvPack = key)),
                ]),
            new(
                "Console video flags",
                [
                    ChoiceRow(
                        "video-aspect",
                        "Video aspect",
                        "Game-facing EEPROM video aspect: normal, widescreen or letterbox.",
                        videoAspectOptions,
                        () => _value.VideoFlags?.Aspect,
                        key => SetVideoFlags(flags => flags.Aspect = key)),
                    ToggleRow(
                        "video-480p",
                        "480p",
                        "Report the 480p HDTV mode to games.",
                        ToggleOptions,
                        () => _value.VideoFlags?.Hdtv480p,
                        enabled => SetVideoFlags(flags => flags.Hdtv480p = enabled)),
                    ToggleRow(
                        "video-720p",
                        "720p",
                        "Report the 720p HDTV mode to games.",
                        ToggleOptions,
                        () => _value.VideoFlags?.Hdtv720p,
                        enabled => SetVideoFlags(flags => flags.Hdtv720p = enabled)),
                    ToggleRow(
                        "video-1080i",
                        "1080i",
                        "Report the 1080i HDTV mode to games.",
                        ToggleOptions,
                        () => _value.VideoFlags?.Hdtv1080i,
                        enabled => SetVideoFlags(flags => flags.Hdtv1080i = enabled)),
                    ToggleRow(
                        "video-pal60",
                        "PAL-60",
                        "Report 60 Hz output on a PAL console.",
                        ToggleOptions,
                        () => _value.VideoFlags?.Pal60,
                        enabled => SetVideoFlags(flags => flags.Pal60 = enabled)),
                ]),
        };

        Groups = groups;
        _rows = groups
            .SelectMany(group => group.Rows)
            .ToDictionary(row => row.Key, StringComparer.Ordinal);
        ApplyCoreFeatures(featuresForCore?.Invoke(_value.Core) ?? CoreFeatureSet.Unknown);
    }

    /// <summary>Gets the grouped editor rows.</summary>
    public IReadOnlyList<TitleFieldGroup> Groups { get; }

    private void ApplyCoreFeatures(CoreFeatureSet features)
    {
        void Show(string key, bool visible)
        {
            if (_rows.TryGetValue(key, out TitleFieldRow? row))
            {
                if (!visible && row.IsOverridden)
                {
                    row.Reset();
                }

                row.SetVisible(visible);
            }
        }

        Show("frame-rate-limit", features.SupportsFrameRateLimit);
        Show("frame-skip", features.SupportsFrameSkip);
        Show("exclusive-fullscreen", features.SupportsExclusiveFullscreen);
        Show("hdr", features.SupportsHdr);
        Show("hdr-format", features.SupportsHdr);
        Show("hdr-paper-white", features.SupportsHdr);
        Show("hdr-peak", features.SupportsHdr);
        Show("hdr-tone-map", features.SupportsHdr);
        Show("cpu-clock", features.SupportsCpuClock);

        if (_rows.TryGetValue("ram", out TitleFieldRow? ramRow))
        {
            ramRow.ReplaceOptions(features.SupportsRam256 ? _allRamOptions : _core2RamOptions);
        }

        if (_rows.TryGetValue("filter", out TitleFieldRow? filterRow))
        {
            IReadOnlyList<string> supported = features.SupportedPresentationFilters();
            var filtered = new List<KeyedOption>();
            foreach (KeyedOption option in _allFilterOptions)
            {
                if (option.Key.Length == 0 || supported.Contains(option.Key, StringComparer.Ordinal))
                {
                    filtered.Add(option);
                }
            }

            filterRow.ReplaceOptions(filtered);
        }

        if (_rows.TryGetValue("present-mode", out TitleFieldRow? presentModeRow))
        {
            presentModeRow.ReplaceOptions(
                features.SupportsAdvancedPresentModes
                    ? _allPresentModeOptions
                    : _basicPresentModeOptions);
        }

        foreach (TitleFieldGroup group in Groups)
        {
            group.SetVisible(group.Rows.Any(row => row.IsVisible));
        }
    }

    /// <summary>Finds one row by its stable key.</summary>
    /// <param name="key">Field key.</param>
    public TitleFieldRow? Find(string key)
    {
        foreach (TitleFieldGroup group in Groups)
        {
            foreach (TitleFieldRow row in group.Rows)
            {
                if (string.Equals(row.Key, key, StringComparison.Ordinal))
                {
                    return row;
                }
            }
        }

        return null;
    }

    /// <summary>Resets every row to inherit and removes the empty delta.</summary>
    public void ResetAll()
    {
        foreach (TitleFieldGroup group in Groups)
        {
            foreach (TitleFieldRow row in group.Rows)
            {
                row.Reset();
            }
        }

        _value.Normalize();
        foreach (TitleFieldGroup group in Groups)
        {
            foreach (TitleFieldRow row in group.Rows)
            {
                row.Refresh();
            }
        }
    }

    private static TitleFieldRow ChoiceRow(
        string key,
        string label,
        string hint,
        KeyedOption[] options,
        Func<string?> get,
        Action<string?> set)
    {
        return new TitleFieldRow(key, label, hint, options, options[0].Label, get, set);
    }

    private static TitleFieldRow ToggleRow(
        string key,
        string label,
        string hint,
        KeyedOption[] options,
        Func<bool?> get,
        Action<bool?> set)
    {
        return new TitleFieldRow(
            key,
            label,
            hint,
            options,
            "Inherit",
            () => get() switch
            {
                true => "true",
                false => "false",
                null => null,
            },
            text => set(text switch
            {
                "true" => true,
                "false" => false,
                _ => null,
            }));
    }

    private static TitleFieldRow TextRow(
        string key,
        string label,
        string hint,
        string inheritLabel,
        Func<string?> get,
        Action<string?> set,
        string? offLabel = null)
    {
        return new TitleFieldRow(key, label, hint, [], inheritLabel, get, set, offLabel);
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

    private void SetVideoFlags(Action<TitleVideoFlagsOverride> set)
    {
        _value.VideoFlags ??= new TitleVideoFlagsOverride();
        set(_value.VideoFlags);
        if (_value.VideoFlags.IsEmpty)
        {
            _value.VideoFlags = null;
        }
    }

    private static string? Value(string? value)
    {
        return value;
    }

    private static int? ParseInt(string? text)
    {
        return text is not null
               && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;
    }

    private static IEnumerable<string> RendererKeys(IReadOnlyList<string> rendererKeys)
    {
        if (rendererKeys.Count == 0)
        {
            return ["OPENGL", "VULKAN", "NULL", "AUTO"];
        }

        return rendererKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal);
    }

    private static string FilterLabel(string key)
    {
        foreach ((string candidate, string label) in XemuPresentationFilter.All)
        {
            if (string.Equals(candidate, key, StringComparison.Ordinal))
            {
                return label;
            }
        }

        return key;
    }

    private static string RendererLabel(string key)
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

    private static string PresentModeLabel(string key)
    {
        return key switch
        {
            GraphicsSettings.PresentModeAuto => "Auto",
            GraphicsSettings.PresentModeVsync => "VSync",
            GraphicsSettings.PresentModeMailbox => "Mailbox",
            GraphicsSettings.PresentModeImmediate => "Immediate",
            GraphicsSettings.PresentModeVrr => "Variable refresh",
            _ => key,
        };
    }

    private static string HdrFormatLabel(string key)
    {
        return string.Equals(key, GraphicsSettings.HdrFormatScRgb, StringComparison.Ordinal)
            ? "scRGB"
            : "HDR10";
    }

    private static string ToneMapLabel(string key)
    {
        return string.Equals(key, GraphicsSettings.ToneMapSoft, StringComparison.Ordinal)
            ? "Soft roll-off"
            : "Clip";
    }

    private static string FilteringLabel(string key)
    {
        return string.Equals(key, GraphicsSettings.FilterNearest, StringComparison.Ordinal)
            ? "Nearest"
            : "Linear";
    }

    private static string AspectLabel(string key)
    {
        return key switch
        {
            "native" => "Native",
            "4x3" => "4:3",
            "16x9" => "16:9",
            _ => "Auto",
        };
    }

    private static string FitLabel(string key)
    {
        return key switch
        {
            "center" => "Center",
            "stretch" => "Stretch",
            _ => "Scale",
        };
    }

    private static string FrameRateLabel(int limit)
    {
        if (limit == GraphicsSettings.FrameRateLimitAuto)
        {
            return "Auto (display refresh)";
        }

        return limit == 0
            ? "Unlimited"
            : limit.ToString(CultureInfo.InvariantCulture) + " fps";
    }

    private static string Percent(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture) + "%";
    }

    private static string AnisotropyLabel(int value)
    {
        return value == 0
            ? "Off (guest)"
            : value.ToString(CultureInfo.InvariantCulture) + "x";
    }

    private static string DownsampleLabel(int value)
    {
        return value == 0
            ? "Off"
            : value.ToString(CultureInfo.InvariantCulture) + "x";
    }

    private static string PresetLabel(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "Off" : value;
    }

    private static string PresetParamsLabel(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "Preset defaults" : value;
    }
}
