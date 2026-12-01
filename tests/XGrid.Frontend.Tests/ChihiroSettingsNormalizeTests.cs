using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins Chihiro settings repair for values coming from JSON.</summary>
public sealed class ChihiroSettingsNormalizeTests
{
    [Fact]
    public void Normalize_ClampsTheCabinetLink()
    {
        var settings = new ChihiroSettings
        {
            Link = new ChihiroLinkSettings
            {
                Cabinets = 99,
                Cabinet = 99,
                Host = "  10.0.0.2  ",
                Port = 70000,
            },
        };

        settings.Normalize();

        Assert.Equal(4, settings.Link.Cabinets);
        Assert.Equal(4, settings.Link.Cabinet);
        Assert.Equal("10.0.0.2", settings.Link.Host);
        Assert.Equal(9100, settings.Link.Port);
    }

    [Theory]
    [InlineData("auto", "jp", "type1")]
    [InlineData("jp", "us", "type3")]
    [InlineData("mars", "999", "type9")]
    public void Normalize_RepairsRegionDimmAndBoard(string region, string dimm, string board)
    {
        var settings = new ChihiroSettings
        {
            Region = region,
            DimmSize = dimm,
            BoardType = board,
        };

        settings.Normalize();

        Assert.True(settings.Region is "auto" or "jp" or "us" or "ex");
        Assert.True(settings.DimmSize is "auto" or "128" or "256" or "512" or "1024");
        Assert.True(settings.BoardType is "auto" or "type1" or "type3");
    }

    [Fact]
    public void Normalize_ClampsForceFeedbackAndWheelValues()
    {
        var settings = new ChihiroSettings
        {
            FfbStrength = 999,
            WheelWeight = -5,
            WheelAutocenterStrength = 999,
        };

        settings.Normalize();

        Assert.Equal(200, settings.FfbStrength);
        Assert.Equal(0, settings.WheelWeight);
        Assert.Equal(100, settings.WheelAutocenterStrength);
    }

    [Fact]
    public void Normalize_TrimsPathsAndPointers()
    {
        var settings = new ChihiroSettings
        {
            FirmwareDirectory = "  firmware  ",
            PointerP1 = "  pad one  ",
            PointerP2 = "  pad two  ",
        };

        settings.Normalize();

        Assert.Equal("firmware", settings.FirmwareDirectory);
        Assert.Equal("pad one", settings.PointerP1);
        Assert.Equal("pad two", settings.PointerP2);
    }

    [Fact]
    public void Normalize_TrimsDiscKeysAndDropsEmptyEntries()
    {
        var settings = new ChihiroSettings();
        settings.DiscKeys["  game.cue  "] = "  hotd3.zip  ";
        settings.DiscKeys[""] = "orphan.zip";
        settings.DiscKeys["game2.chd"] = "  ";

        settings.Normalize();

        Assert.Equal("hotd3.zip", settings.DiscKeys["game.cue"]);
        Assert.Single(settings.DiscKeys);
    }

    [Fact]
    public void Normalize_RecreatesMissingSections()
    {
        var settings = new ChihiroSettings
        {
            Link = null!,
            Gamepad = null!,
            Jvs = null!,
            JvsP2 = null!,
            CardReader = null!,
        };

        settings.Normalize();

        Assert.NotNull(settings.Link);
        Assert.NotNull(settings.Gamepad);
        Assert.NotNull(settings.Jvs);
        Assert.NotNull(settings.JvsP2);
        Assert.NotNull(settings.CardReader);
    }

    [Fact]
    public void Clone_CopiesEveryNestedSection()
    {
        var settings = new ChihiroSettings
        {
            FirmwareDirectory = "firmware",
            Link = new ChihiroLinkSettings { Cabinets = 3, Cabinet = 2 },
            Gamepad = new ChihiroGamepadSettings { Player1 = 1 },
        };

        settings.DiscKeys["game.cue"] = "hotd3.zip";
        ChihiroSettings copy = settings.Clone();
        copy.Link.Cabinets = 4;
        copy.Gamepad.Player1 = 2;
        copy.DiscKeys["game.cue"] = "other.zip";

        Assert.Equal(3, settings.Link.Cabinets);
        Assert.Equal(1, settings.Gamepad.Player1);
        Assert.Equal("hotd3.zip", settings.DiscKeys["game.cue"]);
    }
}
