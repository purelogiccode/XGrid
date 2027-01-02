using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Per-game overrides applied on top of the global configuration when a disc or
/// XBE image is launched. A null member inherits the global setting, so an
/// override only has to carry what the title needs.
/// </summary>
/// <remarks>
/// The key is the launched image path (ISO, CHD or XBE) or an XBE certificate
/// title id written as <c>title:XXXXXXXX</c>.
/// <para>
/// <see cref="Renderer"/> and <see cref="Filtering"/> are the original
/// four-field shape. They remain as source and JSON shortcuts: an older
/// <c>settings.json</c> still loads, and <see cref="Normalize"/> folds them into
/// <see cref="Graphics"/> before the row is used. New rows write only the
/// expanded delta.
/// </para>
/// </remarks>
public sealed class TitleOverride
{
    /// <summary>
    /// Gets or sets the per-title core: <c>xgrid</c> (primary) or
    /// <c>xbased</c> (secondary Core2). Null inherits the global core
    /// selection.
    /// </summary>
    public string? Core { get; set; }

    /// <summary>Gets or sets the per-title guest RAM size in megabytes.</summary>
    public int? RamMb { get; set; }

    /// <summary>
    /// Gets or sets the per-title CPU clock cap: <c>off</c>, <c>stock</c> or
    /// <c>boost</c>. Null inherits the global setting.
    /// </summary>
    public string? CpuClock { get; set; }

    /// <summary>Gets or sets the per-title presentation filter.</summary>
    public string? Filter { get; set; }

    /// <summary>
    /// Gets or sets the original per-title core renderer shortcut. New code uses
    /// <see cref="Graphics"/>; the member is read by <see cref="Normalize"/> so
    /// older settings files keep working.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Renderer { get; set; }

    /// <summary>
    /// Gets or sets the original per-title texture-filtering shortcut. New code
    /// uses <see cref="Graphics"/>; the member is read by <see cref="Normalize"/>
    /// so older settings files keep working.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Filtering { get; set; }

    /// <summary>Gets or sets the nullable graphics delta for this title.</summary>
    public TitleGraphicsOverride? Graphics { get; set; }

    /// <summary>
    /// Gets or sets the nullable game-facing EEPROM video flags for this title.
    /// Null inherits the global console profile.
    /// </summary>
    public TitleVideoFlagsOverride? VideoFlags { get; set; }

    /// <summary>
    /// Gets or sets a complete input profile for this title. Null inherits the
    /// global keyboard, gamepad, player assignment and stick options.
    /// </summary>
    public InputSettings? Input { get; set; }

    /// <summary>Creates an independent copy of this override.</summary>
    public TitleOverride Clone()
    {
        return new TitleOverride
        {
            Core = Core,
            RamMb = RamMb,
            CpuClock = CpuClock,
            Filter = Filter,
            Renderer = Renderer,
            Filtering = Filtering,
            Graphics = Graphics?.Clone(),
            VideoFlags = VideoFlags?.Clone(),
            Input = Input?.Clone(),
        };
    }

    /// <summary>Returns true when the override carries no value at all.</summary>
    public bool IsEmpty =>
        Core is null
        && RamMb is null
        && CpuClock is null
        && Filter is null
        && Renderer is null
        && Filtering is null
        && (Graphics is null || Graphics.IsEmpty)
        && (VideoFlags is null || VideoFlags.IsEmpty)
        && Input is null;

    /// <summary>Returns true when the title carries its own input profile.</summary>
    [JsonIgnore]
    public bool HasInput => Input is not null;

    /// <summary>
    /// Migrates the original renderer and filtering shortcuts into
    /// <see cref="Graphics"/> and drops values this build does not implement.
    /// </summary>
    public void Normalize()
    {
        Core = NullSafe.Text(Core).Trim().ToLowerInvariant() switch
        {
            CoreCapabilities.CoreXGrid => CoreCapabilities.CoreXGrid,
            CoreCapabilities.CoreXBased => CoreCapabilities.CoreXBased,
            _ => null,
        };
        RamMb = RamMb is 64 or 128 or 256 ? RamMb : null;
        CpuClock = XemuCpuClock.IsKnown(CpuClock) ? XemuCpuClock.Normalize(CpuClock) : null;

        string? filter = Filter?.Trim().ToLowerInvariant();
        Filter = null;
        foreach ((string key, _) in XemuPresentationFilter.All)
        {
            if (string.Equals(key, filter, StringComparison.Ordinal))
            {
                Filter = key;
            }
        }

        MigrateLegacyGraphics();
        Graphics?.Normalize();
        if (Graphics?.IsEmpty == true)
        {
            Graphics = null;
        }

        VideoFlags?.Normalize();
        if (VideoFlags?.IsEmpty == true)
        {
            VideoFlags = null;
        }

        Input?.Normalize();
    }

    /// <summary>Applies every set member to an effective settings copy.</summary>
    /// <param name="target">Destination settings; the caller owns the copy.</param>
    public void ApplyTo(EmulatorSettings target)
    {
        ArgumentNullException.ThrowIfNull(target);
        MigrateLegacyGraphics();
        if (Core is { } core)
        {
            target.CoreSelection = string.Equals(core, CoreCapabilities.CoreXBased, StringComparison.Ordinal)
                ? EmulatorSettings.CoreSelectionSecondary
                : EmulatorSettings.CoreSelectionPrimary;
        }

        if (RamMb is { } ram)
        {
            target.RamMb = ram;
        }

        if (CpuClock is { } cpuClock)
        {
            target.CpuClock = cpuClock;
        }

        if (Filter is { } filter)
        {
            target.Filter = filter;
        }

        Graphics?.ApplyTo(target.Graphics);
        VideoFlags?.ApplyTo(target.Eeprom);
        if (Input is not null)
        {
            target.Input = Input.Clone();
        }
    }

    /// <summary>Builds a one-line summary for the settings list.</summary>
    public string Describe()
    {
        var parts = new List<string>(5);
        if (Core is not null)
        {
            parts.Add(string.Equals(Core, CoreCapabilities.CoreXBased, StringComparison.Ordinal)
                ? EmulatorSettings.HleCoreLabel
                : EmulatorSettings.LleCoreLabel);
        }

        if (RamMb is not null)
        {
            parts.Add(RamMb.Value + " MB");
        }

        if (CpuClock is not null)
        {
            parts.Add("CPU clock " + XemuCpuClock.Label(CpuClock));
        }

        string? renderer = Graphics?.Renderer ?? Renderer;
        if (renderer is not null)
        {
            parts.Add(renderer switch
            {
                GraphicsSettings.RendererAuto => "Auto renderer",
                GraphicsSettings.RendererOpenGl => "OpenGL",
                GraphicsSettings.RendererVulkan => "Vulkan",
                _ => "Null renderer",
            });
        }

        string? filtering = Graphics?.Filtering ?? Filtering;
        if (filtering is not null)
        {
            parts.Add(filtering + " texture filtering");
        }

        if (Filter is not null)
        {
            parts.Add(FilterLabel(Filter));
        }

        if (Graphics is not null && HasOtherGraphics(Graphics))
        {
            parts.Add("custom graphics");
        }

        if (VideoFlags is not null)
        {
            parts.Add("console video flags");
        }

        if (Input is not null)
        {
            parts.Add("custom input");
        }

        return parts.Count == 0 ? "inherit everything" : string.Join(", ", parts);
    }

    private void MigrateLegacyGraphics()
    {
        if (Renderer is null && Filtering is null)
        {
            return;
        }

        Graphics ??= new TitleGraphicsOverride();
        Graphics.Renderer ??= Renderer;
        Graphics.Filtering ??= Filtering;
        Renderer = null;
        Filtering = null;
    }

    private static bool HasOtherGraphics(TitleGraphicsOverride graphics)
    {
        return graphics.PresentMode is not null
               || graphics.Hdr is not null
               || graphics.HdrFormat is not null
               || graphics.HdrPaperWhiteNits is not null
               || graphics.HdrPeakNits is not null
               || graphics.HdrToneMap is not null
               || graphics.SurfaceScale is not null
               || graphics.Brightness is not null
               || graphics.Contrast is not null
               || graphics.Saturation is not null
               || graphics.Gamma is not null
               || graphics.IntegerScale is not null
               || graphics.Overscan is not null
               || graphics.CropLeft is not null
               || graphics.CropRight is not null
               || graphics.CropTop is not null
               || graphics.CropBottom is not null
               || graphics.Anisotropy is not null
               || graphics.Fxaa is not null
               || graphics.Downsample is not null
               || graphics.ShaderPreset is not null
               || graphics.ShaderPresetParams is not null
               || graphics.StartupSize is not null
               || graphics.VSync is not null
               || graphics.FrameRateLimit is not null
               || graphics.FrameSkip is not null
               || graphics.FullscreenOnStartup is not null
               || graphics.FullscreenExclusive is not null
               || graphics.AspectRatio is not null
               || graphics.Fit is not null
               || graphics.AvPack is not null;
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
}
