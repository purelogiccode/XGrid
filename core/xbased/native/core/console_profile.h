/*
 * xbased native core - the console profile a host can ask for (Core2).
 *
 * The options mirror the XGrid console profile (region, video standard, video
 * and audio flags, DVD region) without replacing xbased's per-run defaults:
 * an option that was not given keeps xbased's existing behavior, `auto` keeps
 * the stored EEPROM value where xbased can, and a value overrides only its own
 * bits or field. The host options are parsed here so Core2 host tests can
 * cover the contract without the kernel.
 */
#ifndef NATIVE_CORE_CONSOLE_PROFILE_H
#define NATIVE_CORE_CONSOLE_PROFILE_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Region field values (EEPROM offset 0x2C). 0: automatic (follow the title). */
#define NC_CONSOLE_REGION_AUTO   0u
#define NC_CONSOLE_REGION_NA     0x00000001u
#define NC_CONSOLE_REGION_JP     0x00000002u
#define NC_CONSOLE_REGION_EU     0x00000004u

/* Video standard words (EEPROM offset 0x58). 0: automatic. */
#define NC_CONSOLE_VIDEO_AUTO    0u
#define NC_CONSOLE_VIDEO_NTSC_M  0x00400100u
#define NC_CONSOLE_VIDEO_NTSC_J  0x00400200u
#define NC_CONSOLE_VIDEO_PAL_I   0x00800300u
#define NC_CONSOLE_VIDEO_PAL_M   0x00400400u

/* User video flags (EEPROM offset 0x94). */
#define NC_CONSOLE_FLAG_WIDESCREEN 0x00010000u
#define NC_CONSOLE_FLAG_720P       0x00020000u
#define NC_CONSOLE_FLAG_1080I      0x00040000u
#define NC_CONSOLE_FLAG_480P       0x00080000u
#define NC_CONSOLE_FLAG_LETTERBOX  0x00100000u
#define NC_CONSOLE_FLAG_PAL60      0x00400000u
#define NC_CONSOLE_FLAG_ASPECT_MASK \
    (NC_CONSOLE_FLAG_WIDESCREEN | NC_CONSOLE_FLAG_LETTERBOX)
#define NC_CONSOLE_FLAG_VIDEO_MASK \
    (NC_CONSOLE_FLAG_ASPECT_MASK | NC_CONSOLE_FLAG_720P | \
     NC_CONSOLE_FLAG_1080I | NC_CONSOLE_FLAG_480P)

/* User audio flags (EEPROM offset 0x98). */
#define NC_CONSOLE_AUDIO_MODE_MASK 0x00000003u
#define NC_CONSOLE_AUDIO_STEREO    0u
#define NC_CONSOLE_AUDIO_MONO      1u
#define NC_CONSOLE_AUDIO_SURROUND  2u
#define NC_CONSOLE_AUDIO_AC3       0x00010000u
#define NC_CONSOLE_AUDIO_DTS       0x00020000u

/* DVD region field values (EEPROM offset 0xBC). */
#define NC_CONSOLE_DVD_FREE  0u
#define NC_CONSOLE_DVD_FIRST 1u
#define NC_CONSOLE_DVD_LAST  8u

typedef struct NcConsoleProfile {
    /* Region field value, or NC_CONSOLE_REGION_AUTO. */
    uint32_t region;
    /* Video standard word, or NC_CONSOLE_VIDEO_AUTO. */
    uint32_t video_standard;
    /* User video flags: bits in video_flags_mask replace the stored ones. */
    uint32_t video_flags;
    uint32_t video_flags_mask;
    /* -1 legacy default (PAL-60 on for PAL titles), 0 off, 1 on, 2 keep. */
    int pal60;
    /* -1 legacy default (PAL region 2, else 1), -2 keep stored, 0 free, 1..8. */
    int dvd_region;
    /* -1 legacy (audio= option), -2 keep stored, 0 stereo, 1 mono, 2 surround. */
    int audio_mode;
    /* Audio capability bits: -1 keep stored, 0 clear, 1 set. */
    int ac3;
    int dts;
    /* True when any console audio option was supplied, so the legacy audio=
     * option only selects host channels and no longer rewrites the EEPROM. */
    bool audio_profile_set;
} NcConsoleProfile;

/* Resets the profile to xbased's legacy defaults (all automatic). */
void nc_console_profile_init(NcConsoleProfile *profile);

/*
 * Parses one console-profile host option, `key=value`. Returns true when the
 * argument named one of the profile keys (even if its value was invalid and
 * left the profile unchanged), false for any other option.
 */
bool nc_console_profile_option(NcConsoleProfile *profile, const char *arg);

/* Resolves a full user video-flag word: stored bits outside the mask stay. */
uint32_t nc_console_profile_video_flags(const NcConsoleProfile *profile,
                                        uint32_t stored);

/*
 * Resolves the DVD-region field. `stored` is the loaded EEPROM value;
 * `created` is true while making a new EEPROM for a keep/default choice.
 */
uint32_t nc_console_profile_dvd_region(const NcConsoleProfile *profile,
                                       uint32_t stored, bool pal,
                                       bool created);

/*
 * Resolves the audio-flags word from the stored flags (or zero for a new
 * EEPROM), the legacy `audio=5.1` switch, and the console audio options.
 */
uint32_t nc_console_profile_audio_flags(const NcConsoleProfile *profile,
                                        uint32_t stored,
                                        bool legacy_surround);

#ifdef __cplusplus
}
#endif

#endif /* NATIVE_CORE_CONSOLE_PROFILE_H */
