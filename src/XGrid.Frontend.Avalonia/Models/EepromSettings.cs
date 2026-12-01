using System;
using System.Collections.Generic;
using System.Linq;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Region, language and video-standard profile applied to the Xbox EEPROM.
/// The core patches the existing file in place, preserving its serial, MAC,
/// HDD key and online key.
/// </summary>
public sealed class EepromSettings
{
    /// <summary>Resolve the console region from the disc's XBE certificate.</summary>
    public const string RegionAuto = "auto";

    /// <summary>North America (EEPROM region 1).</summary>
    public const string RegionNorthAmerica = "north_america";

    /// <summary>Japan (EEPROM region 2).</summary>
    public const string RegionJapan = "japan";

    /// <summary>Europe and Australia (EEPROM region 4).</summary>
    public const string RegionEurope = "europe";

    /// <summary>Follow the shell/UI language.</summary>
    public const string LanguageAuto = "auto";

    /// <summary>English (EEPROM language 1).</summary>
    public const string LanguageEnglish = "english";

    /// <summary>Japanese (EEPROM language 2).</summary>
    public const string LanguageJapanese = "japanese";

    /// <summary>German (EEPROM language 3).</summary>
    public const string LanguageGerman = "german";

    /// <summary>French (EEPROM language 4).</summary>
    public const string LanguageFrench = "french";

    /// <summary>Spanish (EEPROM language 5).</summary>
    public const string LanguageSpanish = "spanish";

    /// <summary>Italian (EEPROM language 6).</summary>
    public const string LanguageItalian = "italian";

    /// <summary>Korean (EEPROM language 7).</summary>
    public const string LanguageKorean = "korean";

    /// <summary>Chinese (EEPROM language 8).</summary>
    public const string LanguageChinese = "chinese";

    /// <summary>Portuguese (EEPROM language 9).</summary>
    public const string LanguagePortuguese = "portuguese";

    /// <summary>Derive the video standard from the region.</summary>
    public const string VideoAuto = "auto";

    /// <summary>NTSC-M.</summary>
    public const string VideoNtscM = "ntsc_m";

    /// <summary>NTSC-J.</summary>
    public const string VideoNtscJ = "ntsc_j";

    /// <summary>PAL-I.</summary>
    public const string VideoPalI = "pal_i";

    /// <summary>PAL-M (Brazil).</summary>
    public const string VideoPalM = "pal_m";

    /// <summary>Gets or sets the console region key.</summary>
    public string Region { get; set; } = RegionAuto;

    /// <summary>Gets or sets the console language key.</summary>
    public string Language { get; set; } = LanguageAuto;

    /// <summary>Gets or sets the video-standard key.</summary>
    public string VideoStandard { get; set; } = VideoAuto;

    /// <summary>Gets the selectable region keys.</summary>
    public static IReadOnlyList<string> Regions { get; } =
    [
        RegionAuto,
        RegionNorthAmerica,
        RegionJapan,
        RegionEurope,
    ];

    /// <summary>Gets the selectable language keys.</summary>
    public static IReadOnlyList<string> Languages { get; } =
    [
        LanguageAuto,
        LanguageEnglish,
        LanguageJapanese,
        LanguageGerman,
        LanguageFrench,
        LanguageSpanish,
        LanguageItalian,
        LanguageKorean,
        LanguageChinese,
        LanguagePortuguese,
    ];

    /// <summary>Gets the selectable video-standard keys.</summary>
    public static IReadOnlyList<string> VideoStandards { get; } =
    [
        VideoAuto,
        VideoNtscM,
        VideoNtscJ,
        VideoPalI,
        VideoPalM,
    ];

    /// <summary>Creates an independent copy of these options.</summary>
    public EepromSettings Clone()
    {
        return new EepromSettings
        {
            Region = Region,
            Language = Language,
            VideoStandard = VideoStandard,
        };
    }

    /// <summary>Repairs values loaded from disk.</summary>
    public void Normalize()
    {
        Region = Regions.Contains(Region, StringComparer.Ordinal) ? Region : RegionAuto;
        Language = Languages.Contains(Language, StringComparer.Ordinal) ? Language : LanguageAuto;
        VideoStandard = VideoStandards.Contains(VideoStandard, StringComparer.Ordinal)
            ? VideoStandard
            : VideoAuto;
    }
}
