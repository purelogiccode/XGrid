using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins shortcut argument quoting for spaces, non-ASCII and fullscreen.</summary>
public sealed class ShortcutServiceTests
{
    [Fact]
    public void BuildArguments_QuotesSpacesAndNonAsciiPaths()
    {
        string arguments = ShortcutService.BuildArguments(
            "E:\\Microsoft Xbox\\Halo - Combat Evolved.iso",
            fullscreen: false);

        Assert.Equal("--disc \"E:\\Microsoft Xbox\\Halo - Combat Evolved.iso\"", arguments);
    }

    [Fact]
    public void BuildArguments_AddsFullscreen()
    {
        string arguments = ShortcutService.BuildArguments(
            "E:\\Jeux\\Émission spéciale.chd",
            fullscreen: true);

        Assert.Equal("--disc \"E:\\Jeux\\Émission spéciale.chd\" --fullscreen", arguments);
    }

    [Fact]
    public void Quote_WrapsAndEscapes()
    {
        Assert.Equal("\"a b\"", ShortcutService.Quote("a b"));
        Assert.Equal("\"a \\\"quoted\\\" b\"", ShortcutService.Quote("a \"quoted\" b"));
    }

    [Fact]
    public void SanitizeFileName_RemovesInvalidCharactersAndKeepsReadableText()
    {
        Assert.Equal("Halo- Combat Evolved", ShortcutService.SanitizeFileName("Halo: Combat Evolved"));
        Assert.Equal("Émission spéciale", ShortcutService.SanitizeFileName("Émission spéciale"));
        Assert.Equal("Game", ShortcutService.SanitizeFileName("   "));
    }
}
