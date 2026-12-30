/*
 * xbased native core - the console profile a host can ask for (Core2).
 */
#include "native/core/console_profile.h"

#include <string.h>

static const char *value(const char *arg, const char *name)
{
    const size_t n = strlen(name);
    return strncmp(arg, name, n) == 0 ? arg + n : NULL;
}

static int parse_switch(const char *v, int *out)
{
    if (!strcmp(v, "1") || !strcmp(v, "on")) {
        *out = 1;
        return 1;
    }
    if (!strcmp(v, "0") || !strcmp(v, "off")) {
        *out = 0;
        return 1;
    }
    return 0;
}

static bool parse_region(const char *v, uint32_t *out)
{
    if (!strcmp(v, "auto")) {
        *out = NC_CONSOLE_REGION_AUTO;
    } else if (!strcmp(v, "north_america") || !strcmp(v, "na")) {
        *out = NC_CONSOLE_REGION_NA;
    } else if (!strcmp(v, "japan") || !strcmp(v, "jp")) {
        *out = NC_CONSOLE_REGION_JP;
    } else if (!strcmp(v, "europe") || !strcmp(v, "eu")) {
        *out = NC_CONSOLE_REGION_EU;
    } else {
        return false;
    }
    return true;
}

static bool parse_video_standard(const char *v, uint32_t *out)
{
    if (!strcmp(v, "auto")) {
        *out = NC_CONSOLE_VIDEO_AUTO;
    } else if (!strcmp(v, "ntsc_m")) {
        *out = NC_CONSOLE_VIDEO_NTSC_M;
    } else if (!strcmp(v, "ntsc_j")) {
        *out = NC_CONSOLE_VIDEO_NTSC_J;
    } else if (!strcmp(v, "pal_i")) {
        *out = NC_CONSOLE_VIDEO_PAL_I;
    } else if (!strcmp(v, "pal_m")) {
        *out = NC_CONSOLE_VIDEO_PAL_M;
    } else {
        return false;
    }
    return true;
}

static void set_video_bit(NcConsoleProfile *p, uint32_t bit, bool on)
{
    p->video_flags_mask |= bit;
    if (on) {
        p->video_flags |= bit;
    } else {
        p->video_flags &= ~bit;
    }
}

static bool parse_video_aspect(NcConsoleProfile *p, const char *v)
{
    uint32_t value = 0;
    if (!strcmp(v, "auto")) {
        p->video_flags_mask &= ~NC_CONSOLE_FLAG_ASPECT_MASK;
        p->video_flags &= ~NC_CONSOLE_FLAG_ASPECT_MASK;
        return true;
    }
    if (!strcmp(v, "normal")) {
        value = 0;
    } else if (!strcmp(v, "widescreen")) {
        value = NC_CONSOLE_FLAG_WIDESCREEN;
    } else if (!strcmp(v, "letterbox")) {
        value = NC_CONSOLE_FLAG_LETTERBOX;
    } else {
        return false;
    }
    p->video_flags_mask |= NC_CONSOLE_FLAG_ASPECT_MASK;
    p->video_flags = (p->video_flags & ~NC_CONSOLE_FLAG_ASPECT_MASK) | value;
    return true;
}

static bool parse_dvd_region(const char *v, int *out)
{
    if (!strcmp(v, "auto")) {
        *out = -2;
        return true;
    }
    if (!strcmp(v, "free")) {
        *out = (int)NC_CONSOLE_DVD_FREE;
        return true;
    }
    const char *digits = v;
    if (!strncmp(digits, "region_", 7)) {
        digits += 7;
    }
    if (digits[0] >= '0' && digits[0] <= '9' && digits[1] == '\0') {
        const int region = digits[0] - '0';
        if (region >= (int)NC_CONSOLE_DVD_FIRST &&
            region <= (int)NC_CONSOLE_DVD_LAST) {
            *out = region;
            return true;
        }
    }
    return false;
}

static bool parse_audio_mode(const char *v, int *out)
{
    if (!strcmp(v, "auto")) {
        *out = -2;
    } else if (!strcmp(v, "stereo")) {
        *out = (int)NC_CONSOLE_AUDIO_STEREO;
    } else if (!strcmp(v, "mono")) {
        *out = (int)NC_CONSOLE_AUDIO_MONO;
    } else if (!strcmp(v, "surround")) {
        *out = (int)NC_CONSOLE_AUDIO_SURROUND;
    } else {
        return false;
    }
    return true;
}

static bool parse_flag_mode(const char *v, int *out)
{
    if (!strcmp(v, "auto")) {
        *out = -1;
        return true;
    }
    int on = 0;
    if (!parse_switch(v, &on)) {
        return false;
    }
    *out = on;
    return true;
}

void nc_console_profile_init(NcConsoleProfile *profile)
{
    memset(profile, 0, sizeof(*profile));
    profile->pal60 = -1;
    profile->dvd_region = -1;
    profile->audio_mode = -1;
    profile->ac3 = -1;
    profile->dts = -1;
}

bool nc_console_profile_option(NcConsoleProfile *profile, const char *arg)
{
    const char *v;
    if ((v = value(arg, "region="))) {
        (void)parse_region(v, &profile->region);
        return true;
    }
    if ((v = value(arg, "videostd="))) {
        (void)parse_video_standard(v, &profile->video_standard);
        return true;
    }
    if ((v = value(arg, "videoaspect="))) {
        (void)parse_video_aspect(profile, v);
        return true;
    }
    if ((v = value(arg, "p480="))) {
        int on = 0;
        if (parse_switch(v, &on)) {
            set_video_bit(profile, NC_CONSOLE_FLAG_480P, on != 0);
        }
        return true;
    }
    if ((v = value(arg, "p720="))) {
        int on = 0;
        if (parse_switch(v, &on)) {
            set_video_bit(profile, NC_CONSOLE_FLAG_720P, on != 0);
        }
        return true;
    }
    if ((v = value(arg, "i1080="))) {
        int on = 0;
        if (parse_switch(v, &on)) {
            set_video_bit(profile, NC_CONSOLE_FLAG_1080I, on != 0);
        }
        return true;
    }
    if ((v = value(arg, "pal60="))) {
        if (!strcmp(v, "auto")) {
            profile->pal60 = 2;
        } else {
            int on = 0;
            if (parse_switch(v, &on)) {
                profile->pal60 = on;
            }
        }
        return true;
    }
    if ((v = value(arg, "dvdregion="))) {
        (void)parse_dvd_region(v, &profile->dvd_region);
        return true;
    }
    if ((v = value(arg, "consoleaudio="))) {
        if (parse_audio_mode(v, &profile->audio_mode)) {
            profile->audio_profile_set = true;
        }
        return true;
    }
    if ((v = value(arg, "ac3="))) {
        if (parse_flag_mode(v, &profile->ac3)) {
            profile->audio_profile_set = true;
        }
        return true;
    }
    if ((v = value(arg, "dts="))) {
        if (parse_flag_mode(v, &profile->dts)) {
            profile->audio_profile_set = true;
        }
        return true;
    }
    return false;
}

uint32_t nc_console_profile_video_flags(const NcConsoleProfile *profile,
                                        uint32_t stored)
{
    return (stored & ~profile->video_flags_mask) |
           (profile->video_flags & profile->video_flags_mask);
}

uint32_t nc_console_profile_dvd_region(const NcConsoleProfile *profile,
                                       uint32_t stored, bool pal,
                                       bool created)
{
    if (profile->dvd_region >= 0) {
        return (uint32_t)profile->dvd_region;
    }
    if (profile->dvd_region == -2 && !created) {
        return stored;
    }
    return pal ? 2u : 1u;
}

uint32_t nc_console_profile_audio_flags(const NcConsoleProfile *profile,
                                        uint32_t stored,
                                        bool legacy_surround)
{
    if (!profile->audio_profile_set) {
        return legacy_surround ? (NC_CONSOLE_AUDIO_AC3 |
                                  NC_CONSOLE_AUDIO_SURROUND) : 0u;
    }
    uint32_t flags = stored;
    if (profile->audio_mode >= 0) {
        flags = (flags & ~NC_CONSOLE_AUDIO_MODE_MASK) |
                (uint32_t)profile->audio_mode;
    }
    if (profile->ac3 >= 0) {
        flags = profile->ac3 ? flags | NC_CONSOLE_AUDIO_AC3
                             : flags & ~NC_CONSOLE_AUDIO_AC3;
    }
    if (profile->dts >= 0) {
        flags = profile->dts ? flags | NC_CONSOLE_AUDIO_DTS
                             : flags & ~NC_CONSOLE_AUDIO_DTS;
    }
    return flags;
}
