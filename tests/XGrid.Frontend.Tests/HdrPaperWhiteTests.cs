using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins automatic HDR paper-white resolution and the explicit override range.
/// </summary>
public sealed class HdrPaperWhiteTests
{
    [Theory]
    [InlineData(0, 240, 240)]
    [InlineData(0, 200, 200)]
    [InlineData(0, 50, 100)]
    [InlineData(0, 5000, 1000)]
    [InlineData(300, 240, 300)]
    [InlineData(5000, 240, 1000)]
    [InlineData(50, 240, 100)]
    public void Resolve_ClampsExplicitAndAutomaticValues(
        int configured,
        int? display,
        int expected)
    {
        Assert.Equal(expected, HdrPaperWhite.Resolve(configured, display));
    }

    [Fact]
    public void Resolve_UsesTheFallbackWhenAutomaticHasNoDisplayValue()
    {
        Assert.Equal(
            HdrPaperWhite.FallbackNits,
            HdrPaperWhite.Resolve(GraphicsSettings.HdrPaperWhiteAuto, null));
    }

    [Theory]
    [InlineData(1000, 240, 1000)]
    [InlineData(400, 240, 400)]
    [InlineData(400, 600, 600)]
    public void ResolvePeak_KeepsThePeakAtOrAbovePaperWhite(
        int configuredPeak,
        int paperWhite,
        int expected)
    {
        Assert.Equal(expected, HdrPaperWhite.ResolvePeak(configuredPeak, paperWhite));
    }

    [Fact]
    public void Normalize_KeepsTheAutomaticSentinel()
    {
        var graphics = new GraphicsSettings
        {
            HdrPaperWhiteNits = GraphicsSettings.HdrPaperWhiteAuto,
        };

        graphics.Normalize();

        Assert.Equal(GraphicsSettings.HdrPaperWhiteAuto, graphics.HdrPaperWhiteNits);
    }
}
