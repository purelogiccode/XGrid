using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>A complete dark or light shell palette keyed by resource name.</summary>
public sealed class ThemePalette
{
    private readonly Dictionary<string, Color> _colors;

    private ThemePalette(bool isLight)
    {
        IsLight = isLight;
        _colors = isLight ? CreateLight() : CreateDark();
    }

    /// <summary>Gets the dark palette (the shipped default).</summary>
    public static ThemePalette Dark { get; } = new(isLight: false);

    /// <summary>Gets the light palette.</summary>
    public static ThemePalette Light { get; } = new(isLight: true);

    /// <summary>Gets a value indicating whether this is the light palette.</summary>
    public bool IsLight { get; }

    /// <summary>Gets every named palette colour.</summary>
    public IReadOnlyDictionary<string, Color> Colors => _colors;

    /// <summary>Returns the palette for a light or dark choice.</summary>
    /// <param name="light">True for the light palette.</param>
    /// <returns>The palette.</returns>
    public static ThemePalette For(bool light)
    {
        return light ? Light : Dark;
    }

    /// <summary>Gets one named colour from the palette.</summary>
    /// <param name="name">Resource colour name, such as <c>XgTextColor</c>.</param>
    /// <returns>The colour.</returns>
    public Color this[string name] => _colors[name];

    private static Dictionary<string, Color> CreateDark()
    {
        return new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["XgBackgroundColor"] = Color.Parse("#17181B"),
            ["XgSidebarColor"] = Color.Parse("#1B1D20"),
            ["XgSurfaceColor"] = Color.Parse("#1E2024"),
            ["XgSurfaceAltColor"] = Color.Parse("#25282D"),
            ["XgSurfaceHoverColor"] = Color.Parse("#2C3036"),
            ["XgBorderColor"] = Color.Parse("#32353B"),
            ["XgBorderStrongColor"] = Color.Parse("#3E4249"),
            ["XgTextColor"] = Color.Parse("#E7E9EC"),
            ["XgTextSecondaryColor"] = Color.Parse("#B2B8C0"),
            ["XgTextMutedColor"] = Color.Parse("#8E96A1"),
            ["XgErrorColor"] = Color.Parse("#F08A8A"),
            ["XgWarningColor"] = Color.Parse("#E8BE68"),
            ["XgInsetColor"] = Color.Parse("#141518"),
            ["XgOverlayColor"] = Color.Parse("#F0141519"),
            ["XgErrorSoftColor"] = Color.Parse("#26E06C6C"),
            ["XgWarningSoftColor"] = Color.Parse("#26E0B050"),
            ["XgToolbarColor"] = Color.Parse("#202226"),
            ["XgStatusBarColor"] = Color.Parse("#181A1D"),
            ["XgFieldColor"] = Color.Parse("#141518"),
            ["XgSelectionColor"] = Color.Parse("#263F52"),
            ["XgSuccessColor"] = Color.Parse("#6BD98C"),
            ["XgWarningBorderColor"] = Color.Parse("#66E0B050"),
            ["XgDangerHoverColor"] = Color.Parse("#40FF6B7D"),
            ["XgDangerHoverTextColor"] = Color.Parse("#FFC3CB"),
            ["XgCoverFrameColor"] = Color.Parse("#111216"),
            ["XgToastShadowColor"] = Color.Parse("#80000000"),
        };
    }

    private static Dictionary<string, Color> CreateLight()
    {
        return new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["XgBackgroundColor"] = Color.Parse("#F5F6F8"),
            ["XgSidebarColor"] = Color.Parse("#ECEFF3"),
            ["XgSurfaceColor"] = Color.Parse("#FFFFFF"),
            ["XgSurfaceAltColor"] = Color.Parse("#F1F3F6"),
            ["XgSurfaceHoverColor"] = Color.Parse("#E5E9EF"),
            ["XgBorderColor"] = Color.Parse("#D2D7DF"),
            ["XgBorderStrongColor"] = Color.Parse("#B4BCC8"),
            ["XgTextColor"] = Color.Parse("#1A1D22"),
            ["XgTextSecondaryColor"] = Color.Parse("#454D59"),
            ["XgTextMutedColor"] = Color.Parse("#5E6774"),
            ["XgErrorColor"] = Color.Parse("#B42323"),
            ["XgWarningColor"] = Color.Parse("#7A4F00"),
            ["XgInsetColor"] = Color.Parse("#EEF1F5"),
            ["XgOverlayColor"] = Color.Parse("#F2FFFFFF"),
            ["XgErrorSoftColor"] = Color.Parse("#26B42323"),
            ["XgWarningSoftColor"] = Color.Parse("#267A4F00"),
            ["XgToolbarColor"] = Color.Parse("#EDF0F4"),
            ["XgStatusBarColor"] = Color.Parse("#E8ECF1"),
            ["XgFieldColor"] = Color.Parse("#FFFFFF"),
            ["XgSelectionColor"] = Color.Parse("#D6E8F7"),
            ["XgSuccessColor"] = Color.Parse("#217A3C"),
            ["XgWarningBorderColor"] = Color.Parse("#807A4F00"),
            ["XgDangerHoverColor"] = Color.Parse("#33FF6B7D"),
            ["XgDangerHoverTextColor"] = Color.Parse("#7A1515"),
            ["XgCoverFrameColor"] = Color.Parse("#E9EDF2"),
            ["XgToastShadowColor"] = Color.Parse("#30000000"),
        };
    }
}

/// <summary>Applies the shell theme palette and theme variant at runtime.</summary>
public static class ThemeService
{
    private static bool _trackingSystemTheme;
    private static string _lastThemeKey = EmulatorSettings.ThemeDark;

    /// <summary>Gets the theme variant for a stored theme key.</summary>
    /// <param name="themeKey">Stored key: <c>dark</c>, <c>light</c> or <c>system</c>.</param>
    /// <returns>The Avalonia theme variant.</returns>
    public static ThemeVariant ResolveVariant(string? themeKey)
    {
        return themeKey switch
        {
            EmulatorSettings.ThemeLight => ThemeVariant.Light,
            EmulatorSettings.ThemeSystem => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
    }

    /// <summary>Returns true when a theme key asks for the light palette on its own.</summary>
    /// <param name="themeKey">Stored theme key.</param>
    /// <returns>True for the explicit light key.</returns>
    public static bool IsExplicitLight(string? themeKey)
    {
        return string.Equals(themeKey, EmulatorSettings.ThemeLight, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Applies a theme key and accent palette to the current application. The
    /// system key follows the host theme and re-applies when the host changes.
    /// </summary>
    /// <param name="themeKey">Stored theme key.</param>
    /// <param name="accentKey">Stored accent palette key.</param>
    public static void Apply(string? themeKey, string accentKey)
    {
        ThemeVariant variant = ResolveVariant(themeKey);
        _lastThemeKey = themeKey ?? EmulatorSettings.ThemeDark;
        if (Application.Current is not { } application)
        {
            return;
        }

        application.RequestedThemeVariant = variant;
        bool light = IsLight(application, _lastThemeKey);
        ApplyResources(application.Resources, light);
        AccentService.Apply(AccentPalette.Find(accentKey));
        if (!_trackingSystemTheme)
        {
            _trackingSystemTheme = true;
            application.ActualThemeVariantChanged += (_, _) =>
            {
                if (Application.Current is { } current
                    && string.Equals(_lastThemeKey, EmulatorSettings.ThemeSystem, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyResources(current.Resources, current.ActualThemeVariant == ThemeVariant.Light);
                    AccentService.Reapply();
                }
            };
        }
    }

    /// <summary>
    /// Writes a palette into a resource dictionary. Tests call this without an
    /// application to prove that switching themes replaces every colour and
    /// brush resource used by the shell.
    /// </summary>
    /// <param name="resources">Target resource dictionary.</param>
    /// <param name="light">True for the light palette.</param>
    public static void ApplyResources(IResourceDictionary resources, bool light)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ThemePalette palette = ThemePalette.For(light);
        foreach (KeyValuePair<string, Color> pair in palette.Colors)
        {
            resources[pair.Key] = pair.Value;
        }

        resources["XgBackgroundBrush"] = Brush(palette["XgBackgroundColor"]);
        resources["XgSidebarBrush"] = Brush(palette["XgSidebarColor"]);
        resources["XgSurfaceBrush"] = Brush(palette["XgSurfaceColor"]);
        resources["XgSurfaceAltBrush"] = Brush(palette["XgSurfaceAltColor"]);
        resources["XgSurfaceHoverBrush"] = Brush(palette["XgSurfaceHoverColor"]);
        resources["XgBorderBrush"] = Brush(palette["XgBorderColor"]);
        resources["XgBorderStrongBrush"] = Brush(palette["XgBorderStrongColor"]);
        resources["XgTextBrush"] = Brush(palette["XgTextColor"]);
        resources["XgTextSecondaryBrush"] = Brush(palette["XgTextSecondaryColor"]);
        resources["XgTextMutedBrush"] = Brush(palette["XgTextMutedColor"]);
        resources["XgErrorBrush"] = Brush(palette["XgErrorColor"]);
        resources["XgWarningBrush"] = Brush(palette["XgWarningColor"]);
        resources["XgInsetBrush"] = Brush(palette["XgInsetColor"]);
        resources["XgOverlayBrush"] = Brush(palette["XgOverlayColor"]);
        resources["XgErrorSoftBrush"] = Brush(palette["XgErrorSoftColor"]);
        resources["XgWarningSoftBrush"] = Brush(palette["XgWarningSoftColor"]);
        resources["XgToolbarBrush"] = Brush(palette["XgToolbarColor"]);
        resources["XgStatusBarBrush"] = Brush(palette["XgStatusBarColor"]);
        resources["XgFieldBrush"] = Brush(palette["XgFieldColor"]);
        resources["XgSelectionBrush"] = Brush(palette["XgSelectionColor"]);
        resources["XgSuccessBrush"] = Brush(palette["XgSuccessColor"]);
        resources["XgWarningBorderBrush"] = Brush(palette["XgWarningBorderColor"]);
        resources["XgDangerHoverBrush"] = Brush(palette["XgDangerHoverColor"]);
        resources["XgDangerHoverTextBrush"] = Brush(palette["XgDangerHoverTextColor"]);
        resources["XgCoverFrameBrush"] = Brush(palette["XgCoverFrameColor"]);
        resources["XgToastShadowBrush"] = Brush(palette["XgToastShadowColor"]);

        resources["TextControlBackground"] = resources["XgFieldBrush"];
        resources["TextControlBackgroundPointerOver"] = resources["XgSurfaceAltBrush"];
        resources["TextControlBackgroundFocused"] = resources["XgSurfaceBrush"];
        resources["TextControlBorderBrush"] = resources["XgBorderBrush"];
        resources["TextControlBorderBrushPointerOver"] = resources["XgBorderStrongBrush"];
        resources["ComboBoxBackground"] = resources["XgFieldBrush"];
        resources["ComboBoxBackgroundPointerOver"] = resources["XgSurfaceAltBrush"];
        resources["ComboBoxBorderBrush"] = resources["XgBorderBrush"];
        resources["ButtonBackground"] = resources["XgSurfaceAltBrush"];
        resources["ButtonBackgroundPointerOver"] = resources["XgSurfaceHoverBrush"];
        resources["ButtonBackgroundPressed"] = resources["XgSelectionBrush"];
        resources["ButtonBorderBrush"] = resources["XgBorderBrush"];
        resources["ButtonBorderBrushPointerOver"] = resources["XgBorderStrongBrush"];
    }

    private static bool IsLight(Application application, string themeKey)
    {
        return IsExplicitLight(themeKey)
               || (string.Equals(themeKey, EmulatorSettings.ThemeSystem, StringComparison.OrdinalIgnoreCase)
                   && application.ActualThemeVariant == ThemeVariant.Light);
    }

    private static SolidColorBrush Brush(Color color)
    {
        return new SolidColorBrush(color);
    }
}
