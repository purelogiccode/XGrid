using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the dark/light theme palette switch and its readable contrast pairs.</summary>
public sealed class ThemeServiceTests
{
    [Fact]
    public void ApplyResources_SwitchesEveryPaletteColourAndBrush()
    {
        var resources = new ResourceDictionary();

        ThemeService.ApplyResources(resources, light: false);
        Color darkBackground = Assert.IsType<Color>(resources["XgBackgroundColor"]);
        Color darkText = Assert.IsType<Color>(resources["XgTextColor"]);
        var darkBrush = Assert.IsType<SolidColorBrush>(resources["XgBackgroundBrush"]);

        ThemeService.ApplyResources(resources, light: true);
        Color lightBackground = Assert.IsType<Color>(resources["XgBackgroundColor"]);
        Color lightText = Assert.IsType<Color>(resources["XgTextColor"]);
        var lightBrush = Assert.IsType<SolidColorBrush>(resources["XgBackgroundBrush"]);

        Assert.NotEqual(darkBackground, lightBackground);
        Assert.NotEqual(darkText, lightText);
        Assert.NotEqual(darkBrush.Color, lightBrush.Color);
        Assert.Equal(lightBackground, lightBrush.Color);
        var fieldBrush = Assert.IsType<SolidColorBrush>(resources["TextControlBackground"]);
        Assert.Equal(ThemePalette.Light["XgFieldColor"], fieldBrush.Color);
    }

    [Fact]
    public void AccentResources_ApplyIntoTheSameDictionary()
    {
        var resources = new ResourceDictionary();
        AccentPalette emerald = AccentPalette.Find("Emerald");

        AccentService.ApplyResources(resources, emerald);

        Assert.Equal(emerald.Color, Assert.IsType<Color>(resources["XgAccentColor"]));
        var brush = Assert.IsType<SolidColorBrush>(resources["XgAccentBrush"]);
        Assert.Equal(emerald.Color, brush.Color);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Palettes_KeepTextPairsAtReadableContrast(bool light)
    {
        ThemePalette palette = ThemePalette.For(light);
        Assert.True(Contrast(palette["XgTextColor"], palette["XgBackgroundColor"]) >= 4.5);
        Assert.True(Contrast(palette["XgTextColor"], palette["XgSurfaceColor"]) >= 4.5);
        Assert.True(Contrast(palette["XgTextSecondaryColor"], palette["XgBackgroundColor"]) >= 4.5);
        Assert.True(Contrast(palette["XgTextMutedColor"], palette["XgSurfaceColor"]) >= 4.5);
    }

    [Theory]
    [InlineData("dark", "Dark")]
    [InlineData("light", "Light")]
    [InlineData("system", "Default")]
    public void ResolveVariant_MatchesTheStoredThemeKey(string key, string expected)
    {
        ThemeVariant variant = ThemeService.ResolveVariant(key);
        Assert.Equal(expected, variant.ToString());
    }

    [Fact]
    public void Settings_NormalizeThemeAndUiScale()
    {
        var settings = new EmulatorSettings
        {
            Theme = "neon",
            UiScalePercent = 500,
        };
        settings.Normalize();
        Assert.Equal(EmulatorSettings.ThemeDark, settings.Theme);
        Assert.Equal(EmulatorSettings.MaxUiScalePercent, settings.UiScalePercent);

        settings.Theme = "light";
        settings.UiScalePercent = 10;
        settings.Normalize();
        Assert.Equal(EmulatorSettings.ThemeLight, settings.Theme);
        Assert.Equal(EmulatorSettings.MinUiScalePercent, settings.UiScalePercent);
    }

    [Fact]
    public void Settings_CloneCopiesComfortOptionsAndShortcuts()
    {
        var settings = new EmulatorSettings
        {
            PauseWhenMinimized = true,
            PauseWhenUnfocused = true,
            EnableTrayIcon = true,
            MinimizeToTray = true,
            CloseToTray = true,
            DiscordRichPresence = true,
            Theme = EmulatorSettings.ThemeLight,
            UiScalePercent = 125,
        };
        Assert.True(settings.Shortcuts.TrySetKey(ShortcutAction.QuickSave, "F1", out _));

        EmulatorSettings copy = settings.Clone();

        Assert.True(copy.PauseWhenMinimized);
        Assert.True(copy.PauseWhenUnfocused);
        Assert.True(copy.EnableTrayIcon);
        Assert.True(copy.MinimizeToTray);
        Assert.True(copy.CloseToTray);
        Assert.True(copy.DiscordRichPresence);
        Assert.Equal(EmulatorSettings.ThemeLight, copy.Theme);
        Assert.Equal(125, copy.UiScalePercent);
        Assert.Equal("F1", copy.Shortcuts.GetKeyName(ShortcutAction.QuickSave));
        Assert.NotSame(settings.Shortcuts, copy.Shortcuts);
    }

    private static double Contrast(Color foreground, Color background)
    {
        double left = RelativeLuminance(foreground);
        double right = RelativeLuminance(background);
        (left, right) = left >= right ? (left, right) : (right, left);
        return (left + 0.05) / (right + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            double srgb = value / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }
}
