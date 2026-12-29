using System;
using System.Collections.Generic;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Region, language, video, audio and DVD profile applied to the Xbox EEPROM.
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

    /// <summary>Keep the EEPROM's current flag value.</summary>
    public const string FlagAuto = "auto";

    /// <summary>Set the flag bit.</summary>
    public const string FlagOn = "on";

    /// <summary>Clear the flag bit.</summary>
    public const string FlagOff = "off";

    /// <summary>Keep the EEPROM's current video aspect.</summary>
    public const string VideoAspectAuto = "auto";

    /// <summary>Normal 4:3 video aspect.</summary>
    public const string VideoAspectNormal = "normal";

    /// <summary>Widescreen 16:9 video aspect.</summary>
    public const string VideoAspectWidescreen = "widescreen";

    /// <summary>Letterbox video aspect.</summary>
    public const string VideoAspectLetterbox = "letterbox";

    /// <summary>Keep the EEPROM's current audio output mode.</summary>
    public const string AudioModeAuto = "auto";

    /// <summary>Stereo output.</summary>
    public const string AudioModeStereo = "stereo";

    /// <summary>Mono output.</summary>
    public const string AudioModeMono = "mono";

    /// <summary>Dolby Surround output.</summary>
    public const string AudioModeSurround = "surround";

    /// <summary>Keep the EEPROM's current DVD region.</summary>
    public const string DvdRegionAuto = "auto";

    /// <summary>DVD region free.</summary>
    public const string DvdRegionFree = "free";

    /// <summary>DVD region 1 (USA / Canada).</summary>
    public const string DvdRegion1 = "region_1";

    /// <summary>DVD region 2 (Europe / Japan / Middle East).</summary>
    public const string DvdRegion2 = "region_2";

    /// <summary>DVD region 3 (Southeast Asia / South Korea).</summary>
    public const string DvdRegion3 = "region_3";

    /// <summary>DVD region 4 (Latin America / Oceania).</summary>
    public const string DvdRegion4 = "region_4";

    /// <summary>DVD region 5 (Africa / Russia / North Korea).</summary>
    public const string DvdRegion5 = "region_5";

    /// <summary>DVD region 6 (China).</summary>
    public const string DvdRegion6 = "region_6";

    /// <summary>DVD region 7 (reserved).</summary>
    public const string DvdRegion7 = "region_7";

    /// <summary>DVD region 8 (international venues).</summary>
    public const string DvdRegion8 = "region_8";

    /// <summary>Gets or sets the console region key.</summary>
    public string Region { get; set; } = RegionAuto;

    /// <summary>Gets or sets the console language key.</summary>
    public string Language { get; set; } = LanguageAuto;

    /// <summary>Gets or sets the video-standard key.</summary>
    public string VideoStandard { get; set; } = VideoAuto;

    /// <summary>Gets or sets the user video-aspect key.</summary>
    public string VideoAspect { get; set; } = VideoAspectAuto;

    /// <summary>Gets or sets the 480p flag key.</summary>
    public string Video480p { get; set; } = FlagAuto;

    /// <summary>Gets or sets the 720p flag key.</summary>
    public string Video720p { get; set; } = FlagAuto;

    /// <summary>Gets or sets the 1080i flag key.</summary>
    public string Video1080i { get; set; } = FlagAuto;

    /// <summary>Gets or sets the PAL-60 flag key.</summary>
    public string VideoPal60 { get; set; } = FlagAuto;

    /// <summary>Gets or sets the audio output mode key.</summary>
    public string AudioMode { get; set; } = AudioModeAuto;

    /// <summary>Gets or sets the Dolby Digital (AC-3) flag key.</summary>
    public string AudioAc3 { get; set; } = FlagAuto;

    /// <summary>Gets or sets the DTS flag key.</summary>
    public string AudioDts { get; set; } = FlagAuto;

    /// <summary>Gets or sets the DVD playback region key.</summary>
    public string DvdRegion { get; set; } = DvdRegionAuto;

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

    /// <summary>Gets the selectable video-aspect keys.</summary>
    public static IReadOnlyList<string> VideoAspects { get; } =
    [
        VideoAspectAuto,
        VideoAspectNormal,
        VideoAspectWidescreen,
        VideoAspectLetterbox,
    ];

    /// <summary>Gets the selectable tri-state flag keys.</summary>
    public static IReadOnlyList<string> Flags { get; } =
    [
        FlagAuto,
        FlagOn,
        FlagOff,
    ];

    /// <summary>Gets the selectable audio-mode keys.</summary>
    public static IReadOnlyList<string> AudioModes { get; } =
    [
        AudioModeAuto,
        AudioModeStereo,
        AudioModeMono,
        AudioModeSurround,
    ];

    /// <summary>Gets the selectable DVD-region keys.</summary>
    public static IReadOnlyList<string> DvdRegions { get; } =
    [
        DvdRegionAuto,
        DvdRegionFree,
        DvdRegion1,
        DvdRegion2,
        DvdRegion3,
        DvdRegion4,
        DvdRegion5,
        DvdRegion6,
        DvdRegion7,
        DvdRegion8,
    ];

    /// <summary>Creates an independent copy of these options.</summary>
    public EepromSettings Clone()
    {
        return new EepromSettings
        {
            Region = Region,
            Language = Language,
            VideoStandard = VideoStandard,
            VideoAspect = VideoAspect,
            Video480p = Video480p,
            Video720p = Video720p,
            Video1080i = Video1080i,
            VideoPal60 = VideoPal60,
            AudioMode = AudioMode,
            AudioAc3 = AudioAc3,
            AudioDts = AudioDts,
            DvdRegion = DvdRegion,
        };
    }

    /// <summary>Repairs values loaded from disk.</summary>
    public void Normalize()
    {
        Region = Repair(Region, Regions, RegionAuto);
        Language = Repair(Language, Languages, LanguageAuto);
        VideoStandard = Repair(VideoStandard, VideoStandards, VideoAuto);
        VideoAspect = Repair(VideoAspect, VideoAspects, VideoAspectAuto);
        Video480p = Repair(Video480p, Flags, FlagAuto);
        Video720p = Repair(Video720p, Flags, FlagAuto);
        Video1080i = Repair(Video1080i, Flags, FlagAuto);
        VideoPal60 = Repair(VideoPal60, Flags, FlagAuto);
        AudioMode = Repair(AudioMode, AudioModes, AudioModeAuto);
        AudioAc3 = Repair(AudioAc3, Flags, FlagAuto);
        AudioDts = Repair(AudioDts, Flags, FlagAuto);
        DvdRegion = Repair(DvdRegion, DvdRegions, DvdRegionAuto);
    }

    /// <summary>Gets a readable label for a video-aspect key.</summary>
    /// <param name="key">Video-aspect key.</param>
    public static string VideoAspectLabel(string? key)
    {
        return key switch
        {
            VideoAspectNormal => "Normal",
            VideoAspectWidescreen => "Widescreen",
            VideoAspectLetterbox => "Letterbox",
            _ => "Auto (EEPROM)",
        };
    }

    /// <summary>Gets a readable label for a tri-state flag key.</summary>
    /// <param name="key">Flag key.</param>
    public static string FlagLabel(string? key)
    {
        return key switch
        {
            FlagOn => "On",
            FlagOff => "Off",
            _ => "Auto (EEPROM)",
        };
    }

    /// <summary>Gets a readable label for an audio-mode key.</summary>
    /// <param name="key">Audio-mode key.</param>
    public static string AudioModeLabel(string? key)
    {
        return key switch
        {
            AudioModeStereo => "Stereo",
            AudioModeMono => "Mono",
            AudioModeSurround => "Dolby Surround",
            _ => "Auto (EEPROM)",
        };
    }

    /// <summary>Gets a readable label for a DVD-region key.</summary>
    /// <param name="key">DVD-region key.</param>
    public static string DvdRegionLabel(string? key)
    {
        return key switch
        {
            DvdRegionFree => "Free",
            DvdRegion1 => "1 (USA / Canada)",
            DvdRegion2 => "2 (Europe / Japan)",
            DvdRegion3 => "3 (Southeast Asia / South Korea)",
            DvdRegion4 => "4 (Latin America / Oceania)",
            DvdRegion5 => "5 (Africa / Russia / North Korea)",
            DvdRegion6 => "6 (China)",
            DvdRegion7 => "7 (Reserved)",
            DvdRegion8 => "8 (International)",
            _ => "Auto (EEPROM)",
        };
    }

    private static string Repair(string? value, IReadOnlyList<string> allowed, string fallback)
    {
        if (value is not null)
        {
            foreach (string candidate in allowed)
            {
                if (string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }

        return fallback;
    }
}
