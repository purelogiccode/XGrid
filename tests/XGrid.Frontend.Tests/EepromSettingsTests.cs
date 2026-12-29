using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the EEPROM profile choices and their automatic resolution.</summary>
public sealed class EepromSettingsTests
{
    [Fact]
    public void DefaultsAreAutomatic()
    {
        var settings = new EepromSettings();

        Assert.Equal(EepromSettings.RegionAuto, settings.Region);
        Assert.Equal(EepromSettings.LanguageAuto, settings.Language);
        Assert.Equal(EepromSettings.VideoAuto, settings.VideoStandard);
        Assert.Equal(EepromSettings.VideoAspectAuto, settings.VideoAspect);
        Assert.Equal(EepromSettings.FlagAuto, settings.Video480p);
        Assert.Equal(EepromSettings.FlagAuto, settings.Video720p);
        Assert.Equal(EepromSettings.FlagAuto, settings.Video1080i);
        Assert.Equal(EepromSettings.FlagAuto, settings.VideoPal60);
        Assert.Equal(EepromSettings.AudioModeAuto, settings.AudioMode);
        Assert.Equal(EepromSettings.FlagAuto, settings.AudioAc3);
        Assert.Equal(EepromSettings.FlagAuto, settings.AudioDts);
        Assert.Equal(EepromSettings.DvdRegionAuto, settings.DvdRegion);
    }

    [Fact]
    public void Normalize_RepairsUnknownKeys()
    {
        var settings = new EepromSettings
        {
            Region = "mars",
            Language = "klingon",
            VideoStandard = "secam",
            VideoAspect = "panorama",
            Video480p = "maybe",
            Video720p = "yes",
            Video1080i = "no",
            VideoPal60 = "sometimes",
            AudioMode = "quad",
            AudioAc3 = "enabled",
            AudioDts = "disabled",
            DvdRegion = "region_9",
        };

        settings.Normalize();

        Assert.Equal(EepromSettings.RegionAuto, settings.Region);
        Assert.Equal(EepromSettings.LanguageAuto, settings.Language);
        Assert.Equal(EepromSettings.VideoAuto, settings.VideoStandard);
        Assert.Equal(EepromSettings.VideoAspectAuto, settings.VideoAspect);
        Assert.Equal(EepromSettings.FlagAuto, settings.Video480p);
        Assert.Equal(EepromSettings.FlagAuto, settings.Video720p);
        Assert.Equal(EepromSettings.FlagAuto, settings.Video1080i);
        Assert.Equal(EepromSettings.FlagAuto, settings.VideoPal60);
        Assert.Equal(EepromSettings.AudioModeAuto, settings.AudioMode);
        Assert.Equal(EepromSettings.FlagAuto, settings.AudioAc3);
        Assert.Equal(EepromSettings.FlagAuto, settings.AudioDts);
        Assert.Equal(EepromSettings.DvdRegionAuto, settings.DvdRegion);
    }

    [Fact]
    public void Normalize_KeepsTheNewConsoleChoices()
    {
        var settings = new EepromSettings
        {
            VideoAspect = "WIDESCREEN",
            Video480p = "ON",
            Video720p = "off",
            Video1080i = "on",
            VideoPal60 = "OFF",
            AudioMode = "SURROUND",
            AudioAc3 = "on",
            AudioDts = "off",
            DvdRegion = "REGION_2",
        };

        settings.Normalize();

        Assert.Equal(EepromSettings.VideoAspectWidescreen, settings.VideoAspect);
        Assert.Equal(EepromSettings.FlagOn, settings.Video480p);
        Assert.Equal(EepromSettings.FlagOff, settings.Video720p);
        Assert.Equal(EepromSettings.FlagOn, settings.Video1080i);
        Assert.Equal(EepromSettings.FlagOff, settings.VideoPal60);
        Assert.Equal(EepromSettings.AudioModeSurround, settings.AudioMode);
        Assert.Equal(EepromSettings.FlagOn, settings.AudioAc3);
        Assert.Equal(EepromSettings.FlagOff, settings.AudioDts);
        Assert.Equal(EepromSettings.DvdRegion2, settings.DvdRegion);
    }

    [Fact]
    public void Clone_DoesNotShareState()
    {
        var settings = new EepromSettings
        {
            Region = EepromSettings.RegionJapan,
            Language = EepromSettings.LanguageJapanese,
            VideoStandard = EepromSettings.VideoNtscJ,
            VideoAspect = EepromSettings.VideoAspectWidescreen,
            Video480p = EepromSettings.FlagOn,
            Video720p = EepromSettings.FlagOff,
            Video1080i = EepromSettings.FlagOn,
            VideoPal60 = EepromSettings.FlagOff,
            AudioMode = EepromSettings.AudioModeSurround,
            AudioAc3 = EepromSettings.FlagOn,
            AudioDts = EepromSettings.FlagOff,
            DvdRegion = EepromSettings.DvdRegion2,
        };

        EepromSettings clone = settings.Clone();
        clone.Region = EepromSettings.RegionEurope;
        clone.VideoAspect = EepromSettings.VideoAspectNormal;
        clone.Video480p = EepromSettings.FlagOff;
        clone.AudioMode = EepromSettings.AudioModeMono;
        clone.DvdRegion = EepromSettings.DvdRegion5;

        Assert.Equal(EepromSettings.RegionJapan, settings.Region);
        Assert.Equal(EepromSettings.RegionEurope, clone.Region);
        Assert.Equal(EepromSettings.VideoAspectWidescreen, settings.VideoAspect);
        Assert.Equal(EepromSettings.VideoAspectNormal, clone.VideoAspect);
        Assert.Equal(EepromSettings.FlagOn, settings.Video480p);
        Assert.Equal(EepromSettings.FlagOff, clone.Video480p);
        Assert.Equal(EepromSettings.AudioModeSurround, settings.AudioMode);
        Assert.Equal(EepromSettings.AudioModeMono, clone.AudioMode);
        Assert.Equal(EepromSettings.DvdRegion2, settings.DvdRegion);
        Assert.Equal(EepromSettings.DvdRegion5, clone.DvdRegion);
    }

    [Fact]
    public void LabelHelpersFormatEveryNewChoice()
    {
        Assert.Equal("Auto (EEPROM)", EepromSettings.VideoAspectLabel("auto"));
        Assert.Equal("Widescreen", EepromSettings.VideoAspectLabel("widescreen"));
        Assert.Equal("On", EepromSettings.FlagLabel("on"));
        Assert.Equal("Off", EepromSettings.FlagLabel("off"));
        Assert.Equal("Dolby Surround", EepromSettings.AudioModeLabel("surround"));
        Assert.Equal("2 (Europe / Japan)", EepromSettings.DvdRegionLabel("region_2"));
        Assert.Equal("Auto (EEPROM)", EepromSettings.DvdRegionLabel("unknown"));
    }

    [Theory]
    [InlineData(0x00000001u, EepromSettings.RegionNorthAmerica)]
    [InlineData(0x00000002u, EepromSettings.RegionJapan)]
    [InlineData(0x00000004u, EepromSettings.RegionEurope)]
    [InlineData(0x00000005u, EepromSettings.RegionNorthAmerica)]
    [InlineData(0x80000000u, EepromSettings.RegionAuto)]
    [InlineData(0u, EepromSettings.RegionAuto)]
    public void AutoRegionFollowsTheDiscMask(uint gameRegion, string expected)
    {
        Assert.Equal(
            expected,
            XemuLaunchPlan.ResolveEepromRegion(EepromSettings.RegionAuto, gameRegion));
    }

    [Fact]
    public void ExplicitRegionWinsOverTheDisc()
    {
        Assert.Equal(
            EepromSettings.RegionEurope,
            XemuLaunchPlan.ResolveEepromRegion(EepromSettings.RegionEurope, 0x00000001u));
    }

    [Theory]
    [InlineData("de", EepromSettings.LanguageGerman)]
    [InlineData("fr", EepromSettings.LanguageFrench)]
    [InlineData("es", EepromSettings.LanguageSpanish)]
    [InlineData("it", EepromSettings.LanguageItalian)]
    [InlineData("ja", EepromSettings.LanguageJapanese)]
    [InlineData("ko", EepromSettings.LanguageKorean)]
    [InlineData("zh", EepromSettings.LanguageChinese)]
    [InlineData("pt-br", EepromSettings.LanguagePortuguese)]
    [InlineData("en", EepromSettings.LanguageEnglish)]
    [InlineData("unknown", EepromSettings.LanguageEnglish)]
    public void AutoLanguageFollowsTheUiLocale(string locale, string expected)
    {
        Assert.Equal(
            expected,
            XemuLaunchPlan.ResolveEepromLanguage(EepromSettings.LanguageAuto, locale));
    }

    [Fact]
    public void ExplicitLanguageWins()
    {
        Assert.Equal(
            EepromSettings.LanguageItalian,
            XemuLaunchPlan.ResolveEepromLanguage(EepromSettings.LanguageItalian, "ja"));
    }

    [Theory]
    [InlineData(EepromSettings.RegionNorthAmerica, EepromSettings.VideoNtscM)]
    [InlineData(EepromSettings.RegionJapan, EepromSettings.VideoNtscJ)]
    [InlineData(EepromSettings.RegionEurope, EepromSettings.VideoPalI)]
    public void AutoVideoStandardFollowsTheRegion(string region, string expected)
    {
        Assert.Equal(
            expected,
            XemuLaunchPlan.ResolveEepromVideoStandard(EepromSettings.VideoAuto, region));
    }

    [Fact]
    public void AutoVideoStandardStaysAutoWhenTheRegionIsUnknown()
    {
        Assert.Equal(
            EepromSettings.VideoAuto,
            XemuLaunchPlan.ResolveEepromVideoStandard(
                EepromSettings.VideoAuto,
                EepromSettings.RegionAuto));
    }

    [Fact]
    public void ExplicitVideoStandardWins()
    {
        Assert.Equal(
            EepromSettings.VideoPalM,
            XemuLaunchPlan.ResolveEepromVideoStandard(
                EepromSettings.VideoPalM,
                EepromSettings.RegionNorthAmerica));
    }

    [Fact]
    public void EmulatorSettingsNormalizeRepairsMissingEepromBlock()
    {
        var settings = new EmulatorSettings { Eeprom = null! };

        settings.Normalize();

        Assert.NotNull(settings.Eeprom);
        Assert.Equal(EepromSettings.RegionAuto, settings.Eeprom.Region);
    }

    [Fact]
    public void EmulatorSettingsCloneCopiesTheEepromBlock()
    {
        var settings = new EmulatorSettings
        {
            Eeprom = new EepromSettings
            {
                Region = EepromSettings.RegionJapan,
                Language = EepromSettings.LanguageJapanese,
                VideoStandard = EepromSettings.VideoNtscJ,
            },
        };

        EmulatorSettings clone = settings.Clone();
        clone.Eeprom.Region = EepromSettings.RegionEurope;

        Assert.Equal(EepromSettings.RegionJapan, settings.Eeprom.Region);
        Assert.Equal(EepromSettings.RegionEurope, clone.Eeprom.Region);
    }
}
