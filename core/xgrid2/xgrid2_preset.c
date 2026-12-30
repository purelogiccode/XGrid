/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - librashader preset
 * helpers for the CRT beam simulator's subframe schedule.
 */
#include "xgrid2_preset.h"

#include <stddef.h>
#include <string.h>

static char ascii_lower(char c)
{
    return c >= 'A' && c <= 'Z' ? (char)(c - 'A' + 'a') : c;
}

bool xgrid2_preset_is_beam(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return false;
    }
    const char *base = path;
    for (const char *p = path; *p != '\0'; p++) {
        if (*p == '/' || *p == '\\') {
            base = p + 1;
        }
    }
    static const char name[] = "crt-beam-simulator.slangp";
    const size_t length = strlen(base);
    if (length != sizeof(name) - 1) {
        return false;
    }
    for (size_t i = 0; i < length; i++) {
        if (ascii_lower(base[i]) != name[i]) {
            return false;
        }
    }
    return true;
}

const char *xgrid2_preset_alias_path(const char *request, bool *signal)
{
    if (signal != NULL) {
        *signal = false;
    }
    if (request == NULL || request[0] == '\0') {
        return NULL;
    }
    static const struct {
        const char *request;
        const char *path;
    } aliases[] = {
        { "signal/ntsc-composite.slangp",
          "ntsc/shaders/decoupled-guest/decoupled-guest-advanced-ntsc 1-Composite.slangp" },
        { "signal/ntsc-svideo.slangp",
          "ntsc/decoupled-guest-advanced-ntsc 0-Svideo.slangp" },
        { "signal/ntsc-rf.slangp",
          "ntsc/decoupled-guest-advanced-ntsc 2-RF.slangp" },
        { "signal/pal-composite.slangp",
          "pal/shaders/decoupled-guest/decoupled-guest-advanced-pal 2-Composite.slangp" },
    };
    for (size_t i = 0; i < sizeof(aliases) / sizeof(aliases[0]); i++) {
        const char *want = aliases[i].request;
        const char *p = request;
        bool match = true;
        for (; *want != '\0'; want++, p++) {
            char c = *p == '\\' ? '/' : *p;
            if (c == '\0' || ascii_lower(c) != *want) {
                match = false;
                break;
            }
        }
        if (match && *p == '\0') {
            if (signal != NULL) {
                *signal = true;
            }
            return aliases[i].path;
        }
    }
    return NULL;
}

int xgrid2_preset_subframe_count(bool beam, int speed_multiplier,
                                 unsigned vblank_refreshes)
{
    if (!beam || speed_multiplier != 1 || vblank_refreshes < 2 ||
        vblank_refreshes > 8) {
        return 1;
    }
    return (int)vblank_refreshes;
}
