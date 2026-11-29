using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the cover threshold, URL and directory defaults.</summary>
public sealed class CoverDefaultsTests
{
    [Theory]
    [InlineData(0.0, CoverDefaults.MinFuzzyThreshold)]
    [InlineData(0.5, CoverDefaults.MinFuzzyThreshold)]
    [InlineData(0.80, 0.80)]
    [InlineData(0.99, CoverDefaults.MaxFuzzyThreshold)]
    [InlineData(double.NaN, CoverDefaults.DefaultFuzzyThreshold)]
    [InlineData(double.PositiveInfinity, CoverDefaults.DefaultFuzzyThreshold)]
    public void ClampThreshold_ClampsAndRepairsNonFiniteValues(double value, double expected)
    {
        Assert.Equal(expected, CoverDefaults.ClampThreshold(value), 6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeCatalogUrl_BlankUsesTheDefault(string? value)
    {
        Assert.Equal(CoverDefaults.CatalogUrl, CoverDefaults.NormalizeCatalogUrl(value));
    }

    [Theory]
    [InlineData("https://example.test/", "https://example.test/catalog.json")]
    [InlineData("https://example.test", "https://example.test/catalog.json")]
    [InlineData("https://example.test/custom.JSON", "https://example.test/custom.JSON")]
    [InlineData("http://example.test/pack", "http://example.test/pack/catalog.json")]
    public void NormalizeCatalogUrl_AddsTheCatalogNameWhenMissing(string value, string expected)
    {
        Assert.Equal(expected, CoverDefaults.NormalizeCatalogUrl(value));
    }

    [Fact]
    public void NormalizeCatalogUrl_TrimsWhitespace()
    {
        Assert.Equal(
            "https://example.test/catalog.json",
            CoverDefaults.NormalizeCatalogUrl("  https://example.test/  "));
    }

    [Fact]
    public void NormalizeCatalogUrl_RejectsAnUnsupportedScheme()
    {
        Assert.Equal(CoverDefaults.CatalogUrl, CoverDefaults.NormalizeCatalogUrl("ftp://example.test/catalog.json"));
    }

    [Fact]
    public void NormalizeCatalogUrl_AcceptsAFilePath()
    {
        string path = Path.GetFullPath("catalog.json");
        string expected = new Uri(path).AbsoluteUri;

        Assert.Equal(expected, CoverDefaults.NormalizeCatalogUrl(path));
    }

    [Fact]
    public void ChihiroDirectoryNames_ContainBothKnownSpellings()
    {
        Assert.Contains("Sega Chiriro", CoverDefaults.ChihiroDirectoryNames, StringComparer.Ordinal);
        Assert.Contains("Sega Chihiro", CoverDefaults.ChihiroDirectoryNames, StringComparer.Ordinal);
    }

    [Fact]
    public void Limits_ArePositiveAndOrdered()
    {
        Assert.True(CoverDefaults.MinFuzzyThreshold < CoverDefaults.DefaultFuzzyThreshold);
        Assert.True(CoverDefaults.DefaultFuzzyThreshold < CoverDefaults.MaxFuzzyThreshold);
        Assert.True(CoverDefaults.MaxCatalogBytes > 0);
        Assert.True(CoverDefaults.MaxImageBytes > 0);
        Assert.True(CoverDefaults.MaxPackBytes >= CoverDefaults.MaxImageBytes);
    }
}
