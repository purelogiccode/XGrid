using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>A selectable accent color and its derived shades.</summary>
/// <remarks>Creates a palette entry.</remarks>
public sealed class AccentPalette(string key, string label, Color color)
{

    /// <summary>Gets the stable settings key.</summary>
    public string Key { get; } = key;

    /// <summary>Gets the display label.</summary>
    public string Label { get; } = label;

    /// <summary>Gets the primary accent color.</summary>
    public Color Color { get; } = color;

    /// <summary>Gets the pointer-over shade.</summary>
    public Color Hover { get; } = Mix(color, Colors.White, 0.24);

    /// <summary>Gets the translucent selection fill.</summary>
    public Color Soft { get; } = Color.FromArgb(38, color.R, color.G, color.B);

    /// <summary>Gets the swatch brush.</summary>
    public IBrush Brush => new SolidColorBrush(Color);

    /// <summary>The built-in palettes, in display order.</summary>
    public static IReadOnlyList<AccentPalette> All { get; } =
    [
        new AccentPalette("Blue", "Blue", Color.Parse("#3DAEE9")),
        new AccentPalette("Emerald", "Emerald", Color.Parse("#57E389")),
        new AccentPalette("Aqua", "Aqua", Color.Parse("#4CD7F2")),
        new AccentPalette("Violet", "Violet", Color.Parse("#A78BFA")),
        new AccentPalette("Amber", "Amber", Color.Parse("#F5B84C")),
        new AccentPalette("Crimson", "Crimson", Color.Parse("#FF6B81")),
    ];

    /// <summary>Resolves a palette key, falling back to Blue.</summary>
    public static AccentPalette Find(string? key)
    {
        foreach (AccentPalette palette in All)
        {
            if (string.Equals(palette.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return palette;
            }
        }

        return All[0];
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromArgb(
            Lerp(from.A, to.A, amount),
            Lerp(from.R, to.R, amount),
            Lerp(from.G, to.G, amount),
            Lerp(from.B, to.B, amount));
        static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + ((b - a) * t));
    }
}

/// <summary>Applies the selected accent palette to application resources at runtime.</summary>
public static class AccentService
{
    private static string _lastKey = "Blue";

    /// <summary>Applies a palette to the current Avalonia application.</summary>
    public static void Apply(AccentPalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _lastKey = palette.Key;
        if (Application.Current is not { } application)
        {
            return;
        }

        ApplyResources(application.Resources, palette);
    }

    /// <summary>Re-applies the last accent palette after a theme resource swap.</summary>
    public static void Reapply()
    {
        Apply(AccentPalette.Find(_lastKey));
    }

    /// <summary>Writes one accent palette into a resource dictionary.</summary>
    /// <param name="resources">Target resource dictionary.</param>
    /// <param name="palette">Palette to apply.</param>
    public static void ApplyResources(IResourceDictionary resources, AccentPalette palette)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(palette);
        Color color = palette.Color;
        resources["XgAccentColor"] = color;
        resources["XgAccentBrush"] = new SolidColorBrush(color);
        resources["XgAccentHoverBrush"] = new SolidColorBrush(palette.Hover);
        resources["XgAccentPressedBrush"] = new SolidColorBrush(Mix(color, Colors.Black, 0.28));
        resources["XgAccentSoftBrush"] = new SolidColorBrush(palette.Soft);
        resources["XgAccentTextBrush"] = new SolidColorBrush(Mix(color, Colors.Black, 0.78));
        resources["TextControlBorderBrushFocused"] = resources["XgAccentBrush"];

        resources["SystemAccentColor"] = color;
        resources["SystemAccentColorLight1"] = Mix(color, Colors.White, 0.12);
        resources["SystemAccentColorLight2"] = Mix(color, Colors.White, 0.24);
        resources["SystemAccentColorLight3"] = Mix(color, Colors.White, 0.36);
        resources["SystemAccentColorDark1"] = Mix(color, Colors.Black, 0.12);
        resources["SystemAccentColorDark2"] = Mix(color, Colors.Black, 0.24);
        resources["SystemAccentColorDark3"] = Mix(color, Colors.Black, 0.36);
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromArgb(
            Lerp(from.A, to.A, amount),
            Lerp(from.R, to.R, amount),
            Lerp(from.G, to.G, amount),
            Lerp(from.B, to.B, amount));
        static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + ((b - a) * t));
    }
}
