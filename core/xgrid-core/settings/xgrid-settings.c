/*
 * XGrid runtime settings.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See settings/xgrid-settings.h. Values live in independent layers so the
 * winner can change without losing what a lower layer asked for: clearing a
 * command override falls back to the environment, the TOML file or the default. A
 * context owns one resolver; the compatibility wrappers use its resolver or a
 * default.
 */

#include "qemu/osdep.h"
#include "qemu/processor.h"
#include "qemu/thread.h"

#include "../display/xgrid-display.h"
#include "../events/xgrid-events.h"
#include "xgrid-settings.h"

#include <stdatomic.h>
#include <string.h>

typedef struct XGridSettingDef {
    const char *name;
    const char *environment;
    int minimum;
    int maximum;
    int default_value;
} XGridSettingDef;

static const XGridSettingDef g_defs[XGRID_SETTING__COUNT] = {
    [XGRID_SETTING_PRESENT_FILTER] = {
        "present.filter", "XGRID_PRESENT_FILTER", 0, XGRID_FILTER_FSR,
        XGRID_FILTER_BILINEAR,
    },
    [XGRID_SETTING_PRESENT_FPS_LIMIT] = {
        "present.fps-limit", "XGRID_FPS_LIMIT", XGRID_FRAME_LIMIT_AUTO,
        XGRID_FRAME_LIMIT_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_FRAME_SKIP] = {
        "present.frame-skip", "XGRID_FRAME_SKIP", 0, 1, 1,
    },
    [XGRID_SETTING_PRESENT_FPS_OVERLAY] = {
        "present.fps-overlay", "XGRID_FPS_OVERLAY", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY] = {
        "present.diagnostic-overlay", "XGRID_DIAGNOSTIC_OVERLAY", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_INPUT_OVERLAY] = {
        "present.input-overlay", "XGRID_INPUT_OVERLAY", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_INTEGER_SCALE] = {
        "present.integer-scale", NULL, 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_OVERSCAN] = {
        "present.overscan", NULL, XGRID_OVERSCAN_MIN, XGRID_OVERSCAN_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_BRIGHTNESS] = {
        "present.brightness", NULL, XGRID_COLOR_MIN, XGRID_COLOR_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_CONTRAST] = {
        "present.contrast", NULL, XGRID_COLOR_MIN, XGRID_COLOR_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_SATURATION] = {
        "present.saturation", NULL, XGRID_COLOR_MIN, XGRID_COLOR_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_GAMMA] = {
        "present.gamma", NULL, XGRID_GAMMA_MIN, XGRID_GAMMA_MAX, 100,
    },
    [XGRID_SETTING_PRESENT_SINK_MODE] = {
        "present.sink-mode", "XGRID_DISPLAY_SINK_MODE", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_MODE] = {
        "present.mode", "XGRID_PRESENT_MODE", 0, 4, 0,
    },
    [XGRID_SETTING_PRESENT_HDR] = {
        "present.hdr", "XGRID_PRESENT_HDR", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_HDR_MODE] = {
        "present.hdr-mode", "XGRID_PRESENT_HDR_MODE", 0, 2, 0,
    },
    [XGRID_SETTING_PRESENT_PAPER_WHITE] = {
        "present.paper-white", "XGRID_PRESENT_PAPER_WHITE", 100, 1000, 200,
    },
    [XGRID_SETTING_PRESENT_PEAK_WHITE] = {
        "present.peak-white", "XGRID_PRESENT_PEAK_WHITE", 400, 4000, 1000,
    },
    [XGRID_SETTING_PRESENT_TONE_MAP] = {
        "present.tone-map", "XGRID_PRESENT_TONE_MAP", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_OVERLAY_POSITION] = {
        "present.overlay-position", "XGRID_OVERLAY_POSITION", 0, 3, 0,
    },
    [XGRID_SETTING_PRESENT_OVERLAY_SCALE] = {
        "present.overlay-scale", "XGRID_OVERLAY_SCALE", 0, 4, 0,
    },
    [XGRID_SETTING_PRESENT_OVERLAY_OPACITY] = {
        "present.overlay-opacity", "XGRID_OVERLAY_OPACITY", 20, 100, 75,
    },
    [XGRID_SETTING_PRESENT_OVERLAY_DETAIL] = {
        "present.overlay-detail", "XGRID_OVERLAY_DETAIL", 0, 2, 1,
    },
    [XGRID_SETTING_PRESENT_OVERLAY_INTERVAL] = {
        "present.overlay-interval", "XGRID_OVERLAY_INTERVAL", 100, 2000, 250,
    },
    [XGRID_SETTING_PRESENT_OVERLAY_MARGIN] = {
        "present.overlay-margin", "XGRID_OVERLAY_MARGIN", 0, 96, 12,
    },
    [XGRID_SETTING_PRESENT_STATS_OVERLAY] = {
        "present.stats-overlay", "XGRID_STATS_OVERLAY", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_CROP_LEFT] = {
        "present.crop-left", "XGRID_CROP_LEFT", 0,
        XGRID_CROP_HORIZONTAL_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_CROP_RIGHT] = {
        "present.crop-right", "XGRID_CROP_RIGHT", 0,
        XGRID_CROP_HORIZONTAL_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_CROP_TOP] = {
        "present.crop-top", "XGRID_CROP_TOP", 0, XGRID_CROP_VERTICAL_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_CROP_BOTTOM] = {
        "present.crop-bottom", "XGRID_CROP_BOTTOM", 0,
        XGRID_CROP_VERTICAL_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_ANISOTROPY] = {
        "present.anisotropy", "XGRID_ANISOTROPY", 0, XGRID_ANISOTROPY_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_FXAA] = {
        "present.fxaa", "XGRID_FXAA", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_DOWNSAMPLE] = {
        "present.downsample", "XGRID_DOWNSAMPLE", 0, XGRID_DOWNSAMPLE_MAX, 0,
    },
};

typedef struct XGridStringSettingDef {
    const char *name;
    const char *environment;
    size_t capacity;
} XGridStringSettingDef;

static const XGridStringSettingDef
    g_string_defs[XGRID_STRING_SETTING__COUNT] = {
    [XGRID_STRING_SETTING_PRESENT_PRESET] = {
        "present.preset", "XGRID_PRESET", XGRID_PRESET_PATH_MAX,
    },
    [XGRID_STRING_SETTING_PRESET_PARAMS] = {
        "present.preset-params", "XGRID_PRESET_PARAMS",
        XGRID_PRESET_PARAMS_MAX,
    },
};

static const char *const g_filter_names[] = {
    "nearest",       "bilinear",    "scanline", "crt",
    "sharp-bilinear", "crt-curved", "bicubic",  "lanczos",
    "scale2x",       "crt-slot",    "crt-shadow", "cas",
    "fsr",
};

static const char *const g_present_mode_names[] = {
    "auto", "vsync", "mailbox", "immediate", "vrr",
};

static const char *const g_hdr_mode_names[] = {
    "off", "hdr10", "scrg",
};

static const char *const g_tone_map_names[] = {
    "clip", "soft",
};

typedef struct XGridSettingLayer {
    bool set;
    int value;
} XGridSettingLayer;

typedef struct XGridSettingCache {
    bool valid;
    int value;
    XGridSettingSource source;
} XGridSettingCache;

typedef struct XGridStringLayer {
    bool set;
    char value[XGRID_PRESET_PARAMS_MAX];
} XGridStringLayer;

typedef struct XGridStringCache {
    bool valid;
    XGridSettingSource source;
    char value[XGRID_PRESET_PARAMS_MAX];
} XGridStringCache;

struct XGridSettings {
    QemuMutex lock;
    gsize lock_once;

    XGridSettingLayer launch[XGRID_SETTING__COUNT];
    XGridSettingLayer command[XGRID_SETTING__COUNT];
    XGridSettingLayer toml[XGRID_SETTING__COUNT];
    XGridSettingCache cache[XGRID_SETTING__COUNT];

    bool environment_parsed[XGRID_SETTING__COUNT];
    bool environment_set[XGRID_SETTING__COUNT];
    int environment_value[XGRID_SETTING__COUNT];

    /*
     * String settings use the same precedence, without a lock-free snapshot:
     * presentation reads them only when the settings revision changes. They
     * fit comfortably in a fixed layer table, so reads never allocate.
     */
    XGridStringLayer string_launch[XGRID_STRING_SETTING__COUNT];
    XGridStringLayer string_command[XGRID_STRING_SETTING__COUNT];
    XGridStringLayer string_toml[XGRID_STRING_SETTING__COUNT];
    XGridStringCache string_cache[XGRID_STRING_SETTING__COUNT];
    bool string_environment_parsed[XGRID_STRING_SETTING__COUNT];
    bool string_environment_set[XGRID_STRING_SETTING__COUNT];
    char string_environment_value[XGRID_STRING_SETTING__COUNT]
                                 [XGRID_PRESET_PARAMS_MAX];

    /*
     * Lock-free read snapshot. The settings lock serialises refreshes; a
     * seqcount lets getters copy values without taking that lock.
     */
    atomic_uint snapshot_seq;
    atomic_bool snapshot_valid;
    atomic_uint_fast64_t snapshot_revision;
    atomic_int snapshot_values[XGRID_SETTING__COUNT];
    atomic_int snapshot_sources[XGRID_SETTING__COUNT];
};

static XGridSettings g_default_settings;
static XGridSettings *g_current_settings;
static atomic_uint_fast64_t g_settings_revision;

static void xgrid_settings_changed(void)
{
    atomic_fetch_add_explicit(&g_settings_revision, 1, memory_order_relaxed);
}

static void xgrid_settings_init(XGridSettings *settings)
{
    if (g_once_init_enter(&settings->lock_once)) {
        qemu_mutex_init(&settings->lock);
        atomic_init(&settings->snapshot_seq, 0);
        atomic_init(&settings->snapshot_valid, false);
        atomic_init(&settings->snapshot_revision, 0);
        for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
            atomic_init(&settings->snapshot_values[i], 0);
            atomic_init(&settings->snapshot_sources[i], 0);
        }
        g_once_init_leave(&settings->lock_once, 1);
    }
}

static XGridSettings *xgrid_settings_current(void)
{
    XGridSettings *settings = g_current_settings;

    if (settings == NULL) {
        settings = &g_default_settings;
        xgrid_settings_init(settings);
    }
    return settings;
}

XGridSettings *xgrid_settings_create(void)
{
    XGridSettings *settings = g_malloc0(sizeof(*settings));

    xgrid_settings_init(settings);
    return settings;
}

void xgrid_settings_destroy(XGridSettings *settings)
{
    if (settings == NULL) {
        return;
    }

    if (settings->lock_once != 0) {
        qemu_mutex_destroy(&settings->lock);
    }
    g_free(settings);
}

void xgrid_settings_select(XGridSettings *settings)
{
    g_current_settings = settings;
}

static bool xgrid_setting_is_bool(XGridSettingKey key)
{
    switch (key) {
    case XGRID_SETTING_PRESENT_FRAME_SKIP:
    case XGRID_SETTING_PRESENT_FPS_OVERLAY:
    case XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY:
    case XGRID_SETTING_PRESENT_INPUT_OVERLAY:
    case XGRID_SETTING_PRESENT_STATS_OVERLAY:
    case XGRID_SETTING_PRESENT_INTEGER_SCALE:
    case XGRID_SETTING_PRESENT_SINK_MODE:
    case XGRID_SETTING_PRESENT_HDR:
    case XGRID_SETTING_PRESENT_FXAA:
        return true;
    default:
        return false;
    }
}

static bool xgrid_setting_allowed_value(XGridSettingKey key, int value)
{
    switch (key) {
    case XGRID_SETTING_PRESENT_ANISOTROPY:
        return value == 0 || value == 2 || value == 4 || value == 8 ||
               value == 16;
    case XGRID_SETTING_PRESENT_DOWNSAMPLE:
        return value == 0 || value == 1 || value == 2 || value == 4;
    default:
        return true;
    }
}

static bool xgrid_setting_parse_bool(const char *text, int *value)
{
    if (g_ascii_strcasecmp(text, "1") == 0 ||
        g_ascii_strcasecmp(text, "on") == 0 ||
        g_ascii_strcasecmp(text, "true") == 0 ||
        g_ascii_strcasecmp(text, "yes") == 0) {
        *value = 1;
        return true;
    }

    if (g_ascii_strcasecmp(text, "0") == 0 ||
        g_ascii_strcasecmp(text, "off") == 0 ||
        g_ascii_strcasecmp(text, "false") == 0 ||
        g_ascii_strcasecmp(text, "no") == 0) {
        *value = 0;
        return true;
    }

    return false;
}

static bool xgrid_setting_parse_filter(const char *text, int *value)
{
    for (size_t i = 0; i < G_N_ELEMENTS(g_filter_names); i++) {
        if (g_ascii_strcasecmp(text, g_filter_names[i]) == 0) {
            *value = (int)i;
            return true;
        }
    }

    return false;
}

static bool xgrid_setting_parse_present_mode(const char *text, int *value)
{
    for (size_t i = 0; i < G_N_ELEMENTS(g_present_mode_names); i++) {
        if (g_ascii_strcasecmp(text, g_present_mode_names[i]) == 0) {
            *value = (int)i;
            return true;
        }
    }

    return false;
}

static bool xgrid_setting_parse_hdr_mode(const char *text, int *value)
{
    for (size_t i = 0; i < G_N_ELEMENTS(g_hdr_mode_names); i++) {
        if (g_ascii_strcasecmp(text, g_hdr_mode_names[i]) == 0) {
            *value = (int)i;
            return true;
        }
    }

    return false;
}

static bool xgrid_setting_parse_tone_map(const char *text, int *value)
{
    for (size_t i = 0; i < G_N_ELEMENTS(g_tone_map_names); i++) {
        if (g_ascii_strcasecmp(text, g_tone_map_names[i]) == 0) {
            *value = (int)i;
            return true;
        }
    }

    return false;
}

bool xgrid_setting_parse_value(XGridSettingKey key, const char *text,
                               int *value)
{
    const XGridSettingDef *def;
    char *end = NULL;
    long long parsed;

    if (key >= XGRID_SETTING__COUNT || text == NULL || text[0] == '\0' ||
        value == NULL) {
        return false;
    }

    def = &g_defs[key];

    if (key == XGRID_SETTING_PRESENT_FILTER) {
        if (xgrid_setting_parse_filter(text, value)) {
            return true;
        }
    } else if (key == XGRID_SETTING_PRESENT_MODE) {
        if (xgrid_setting_parse_present_mode(text, value)) {
            return true;
        }
    } else if (key == XGRID_SETTING_PRESENT_HDR_MODE) {
        if (xgrid_setting_parse_hdr_mode(text, value)) {
            return true;
        }
    } else if (key == XGRID_SETTING_PRESENT_TONE_MAP) {
        if (xgrid_setting_parse_tone_map(text, value)) {
            return true;
        }
    } else if (key == XGRID_SETTING_PRESENT_FPS_LIMIT &&
               g_ascii_strcasecmp(text, "auto") == 0) {
        *value = XGRID_FRAME_LIMIT_AUTO;
        return true;
    } else if (xgrid_setting_is_bool(key)) {
        if (xgrid_setting_parse_bool(text, value)) {
            return true;
        }
    }

    parsed = g_ascii_strtoll(text, &end, 10);
    if (end == text || *end != '\0' || parsed < def->minimum ||
        parsed > def->maximum) {
        return false;
    }

    if (!xgrid_setting_allowed_value(key, (int)parsed)) {
        return false;
    }

    *value = (int)parsed;
    return true;
}

const char *xgrid_setting_key_name(XGridSettingKey key)
{
    if (key >= XGRID_SETTING__COUNT) {
        return NULL;
    }

    return g_defs[key].name;
}

bool xgrid_setting_key_from_name(const char *name, XGridSettingKey *key)
{
    if (name == NULL || key == NULL) {
        return false;
    }

    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        if (strcmp(name, g_defs[i].name) == 0) {
            *key = (XGridSettingKey)i;
            return true;
        }
    }

    return false;
}

const char *xgrid_setting_source_name(XGridSettingSource source)
{
    switch (source) {
    case XGRID_SETTING_DEFAULT:
        return "default";
    case XGRID_SETTING_TOML:
        return "toml";
    case XGRID_SETTING_ENVIRONMENT:
        return "environment";
    case XGRID_SETTING_COMMAND:
        return "command";
    case XGRID_SETTING_LAUNCH:
        return "launch";
    default:
        return NULL;
    }
}

bool xgrid_setting_parse(const char *text, XGridSettingKey *key, int *value)
{
    const char *equals;
    char name[64];
    size_t length;
    XGridSettingKey parsed_key;

    if (text == NULL) {
        return false;
    }

    equals = strchr(text, '=');
    if (equals == NULL || equals == text) {
        return false;
    }

    length = (size_t)(equals - text);
    if (length >= sizeof(name)) {
        return false;
    }

    memcpy(name, text, length);
    name[length] = '\0';

    if (!xgrid_setting_key_from_name(name, &parsed_key) ||
        !xgrid_setting_parse_value(parsed_key, equals + 1, value)) {
        return false;
    }

    if (key != NULL) {
        *key = parsed_key;
    }
    return true;
}

const char *xgrid_string_setting_key_name(XGridStringSettingKey key)
{
    if ((unsigned)key >= XGRID_STRING_SETTING__COUNT) {
        return NULL;
    }

    return g_string_defs[key].name;
}

bool xgrid_string_setting_key_from_name(const char *name,
                                        XGridStringSettingKey *key)
{
    if (name == NULL || key == NULL) {
        return false;
    }

    for (int i = 0; i < XGRID_STRING_SETTING__COUNT; i++) {
        if (strcmp(name, g_string_defs[i].name) == 0) {
            *key = (XGridStringSettingKey)i;
            return true;
        }
    }

    return false;
}

static XGridStringLayer *xgrid_settings_string_layer(
    XGridSettings *settings, XGridStringSettingKey key,
    XGridSettingSource source)
{
    switch (source) {
    case XGRID_SETTING_TOML:
        return &settings->string_toml[key];
    case XGRID_SETTING_COMMAND:
        return &settings->string_command[key];
    case XGRID_SETTING_LAUNCH:
        return &settings->string_launch[key];
    default:
        return NULL;
    }
}

static bool xgrid_settings_string_environment_value(
    XGridSettings *settings, XGridStringSettingKey key, const char **value)
{
    const XGridStringSettingDef *def = &g_string_defs[key];
    const char *text;

    if (!settings->string_environment_parsed[key]) {
        settings->string_environment_parsed[key] = true;
        if (def->environment != NULL) {
            text = getenv(def->environment);
            if (text != NULL && strlen(text) < def->capacity) {
                settings->string_environment_set[key] = true;
                g_strlcpy(settings->string_environment_value[key], text,
                          sizeof(settings->string_environment_value[key]));
            }
        }
    }

    if (!settings->string_environment_set[key]) {
        return false;
    }

    *value = settings->string_environment_value[key];
    return true;
}

static void xgrid_settings_resolve_string(XGridSettings *settings,
                                          XGridStringSettingKey key,
                                          XGridStringCache *cache)
{
    const char *environment;

    if (cache->valid) {
        return;
    }

    if (settings->string_launch[key].set) {
        g_strlcpy(cache->value, settings->string_launch[key].value,
                  sizeof(cache->value));
        cache->source = XGRID_SETTING_LAUNCH;
    } else if (settings->string_command[key].set) {
        g_strlcpy(cache->value, settings->string_command[key].value,
                  sizeof(cache->value));
        cache->source = XGRID_SETTING_COMMAND;
    } else if (xgrid_settings_string_environment_value(settings, key,
                                                       &environment)) {
        g_strlcpy(cache->value, environment, sizeof(cache->value));
        cache->source = XGRID_SETTING_ENVIRONMENT;
    } else if (settings->string_toml[key].set) {
        g_strlcpy(cache->value, settings->string_toml[key].value,
                  sizeof(cache->value));
        cache->source = XGRID_SETTING_TOML;
    } else {
        cache->value[0] = '\0';
        cache->source = XGRID_SETTING_DEFAULT;
    }

    cache->valid = true;
}

bool xgrid_settings_get_string(XGridSettings *settings,
                               XGridStringSettingKey key, char *out,
                               size_t size, XGridSettingSource *source)
{
    XGridStringCache *cache;

    if (settings == NULL || (unsigned)key >= XGRID_STRING_SETTING__COUNT ||
        out == NULL || size == 0) {
        return false;
    }

    xgrid_settings_init(settings);
    qemu_mutex_lock(&settings->lock);
    cache = &settings->string_cache[key];
    xgrid_settings_resolve_string(settings, key, cache);
    g_strlcpy(out, cache->value, size);
    if (source != NULL) {
        *source = cache->source;
    }
    qemu_mutex_unlock(&settings->lock);
    return true;
}

bool xgrid_setting_get_string(XGridStringSettingKey key, char *out,
                              size_t size, XGridSettingSource *source)
{
    return xgrid_settings_get_string(xgrid_settings_current(), key, out, size,
                                     source);
}

bool xgrid_settings_set_string(XGridSettings *settings,
                               XGridStringSettingKey key, const char *value,
                               XGridSettingSource source)
{
    XGridStringLayer *layer;
    const XGridStringSettingDef *def;

    if (settings == NULL || (unsigned)key >= XGRID_STRING_SETTING__COUNT ||
        value == NULL) {
        return false;
    }

    layer = xgrid_settings_string_layer(settings, key, source);
    def = &g_string_defs[key];
    if (layer == NULL || strlen(value) >= def->capacity) {
        return false;
    }

    xgrid_settings_init(settings);
    qemu_mutex_lock(&settings->lock);
    layer->set = true;
    g_strlcpy(layer->value, value, sizeof(layer->value));
    settings->string_cache[key].valid = false;
    xgrid_settings_changed();
    qemu_mutex_unlock(&settings->lock);
    return true;
}

bool xgrid_setting_set_string(XGridStringSettingKey key, const char *value,
                              XGridSettingSource source)
{
    return xgrid_settings_set_string(xgrid_settings_current(), key, value,
                                     source);
}

bool xgrid_settings_clear_string(XGridSettings *settings,
                                 XGridStringSettingKey key,
                                 XGridSettingSource source)
{
    XGridStringLayer *layer;

    if (settings == NULL || (unsigned)key >= XGRID_STRING_SETTING__COUNT) {
        return false;
    }

    layer = xgrid_settings_string_layer(settings, key, source);
    if (layer == NULL) {
        return false;
    }

    xgrid_settings_init(settings);
    qemu_mutex_lock(&settings->lock);
    if (!layer->set) {
        qemu_mutex_unlock(&settings->lock);
        return false;
    }

    layer->set = false;
    layer->value[0] = '\0';
    settings->string_cache[key].valid = false;
    xgrid_settings_changed();
    qemu_mutex_unlock(&settings->lock);
    return true;
}

bool xgrid_setting_clear_string(XGridStringSettingKey key,
                                XGridSettingSource source)
{
    return xgrid_settings_clear_string(xgrid_settings_current(), key, source);
}

bool xgrid_setting_parse_string(const char *text, XGridStringSettingKey *key,
                                const char **value)
{
    const char *equals;
    char name[64];
    size_t length;
    XGridStringSettingKey parsed_key;

    if (text == NULL || key == NULL || value == NULL) {
        return false;
    }

    equals = strchr(text, '=');
    if (equals == NULL || equals == text) {
        return false;
    }

    length = (size_t)(equals - text);
    if (length >= sizeof(name)) {
        return false;
    }

    memcpy(name, text, length);
    name[length] = '\0';

    if (!xgrid_string_setting_key_from_name(name, &parsed_key) ||
        strlen(equals + 1) >= g_string_defs[parsed_key].capacity) {
        return false;
    }

    *key = parsed_key;
    *value = equals + 1;
    return true;
}

static void json_append_quoted(GString *out, const char *text)
{
    const unsigned char *p = (const unsigned char *)(text != NULL ? text : "");

    g_string_append_c(out, '"');
    for (; *p != '\0'; p++) {
        switch (*p) {
        case '"':
            g_string_append(out, "\\\"");
            break;
        case '\\':
            g_string_append(out, "\\\\");
            break;
        case '\b':
            g_string_append(out, "\\b");
            break;
        case '\f':
            g_string_append(out, "\\f");
            break;
        case '\n':
            g_string_append(out, "\\n");
            break;
        case '\r':
            g_string_append(out, "\\r");
            break;
        case '\t':
            g_string_append(out, "\\t");
            break;
        default:
            if (*p < 0x20) {
                g_string_append_printf(out, "\\u%04x", (unsigned)*p);
            } else {
                g_string_append_c(out, (char)*p);
            }
            break;
        }
    }
    g_string_append_c(out, '"');
}

void xgrid_settings_emit_string_one(XGridSettings *settings,
                                    XGridStringSettingKey key)
{
    char value[XGRID_PRESET_PARAMS_MAX];
    char message[XGRID_EVENT_MESSAGE_MAX];
    XGridSettingSource source = XGRID_SETTING_DEFAULT;
    GString *json;
    const char *name;

    if (settings == NULL || (unsigned)key >= XGRID_STRING_SETTING__COUNT) {
        return;
    }

    if (!xgrid_settings_get_string(settings, key, value, sizeof(value),
                                   &source)) {
        return;
    }

    name = g_string_defs[key].name;
    json = g_string_new("{\"key\":");
    json_append_quoted(json, name);
    g_string_append(json, ",\"value\":");
    json_append_quoted(json, value);
    g_string_append(json, ",\"source\":");
    json_append_quoted(json, xgrid_setting_source_name(source));
    g_string_append_c(json, '}');

    if (json->len < sizeof(message)) {
        memcpy(message, json->str, json->len + 1);
    } else {
        g_snprintf(message, sizeof(message),
                   "{\"key\":\"%s\",\"truncated\":true,\"source\":\"%s\"}",
                   name, xgrid_setting_source_name(source));
    }
    g_string_free(json, TRUE);
    xgrid_event_emit(XGRID_EVENT_CONFIG, XGRID_EVENT_INFO, "config", 0,
                     message);
}

void xgrid_setting_emit_string_one(XGridStringSettingKey key)
{
    xgrid_settings_emit_string_one(xgrid_settings_current(), key);
}

static bool xgrid_settings_environment_value(XGridSettings *settings,
                                             XGridSettingKey key, int *value)
{
    const XGridSettingDef *def = &g_defs[key];
    const char *text;
    int parsed;

    if (!settings->environment_parsed[key]) {
        settings->environment_parsed[key] = true;
        if (def->environment != NULL) {
            text = getenv(def->environment);
            if (text != NULL &&
                xgrid_setting_parse_value(key, text, &parsed)) {
                settings->environment_set[key] = true;
                settings->environment_value[key] = parsed;
            }
        }
    }

    if (!settings->environment_set[key]) {
        return false;
    }

    *value = settings->environment_value[key];
    return true;
}

static void xgrid_settings_resolve(XGridSettings *settings,
                                   XGridSettingKey key, int *value,
                                   XGridSettingSource *source)
{
    XGridSettingCache *cache = &settings->cache[key];
    int environment;

    if (cache->valid) {
        *value = cache->value;
        if (source != NULL) {
            *source = cache->source;
        }
        return;
    }

    if (settings->launch[key].set) {
        cache->value = settings->launch[key].value;
        cache->source = XGRID_SETTING_LAUNCH;
    } else if (settings->command[key].set) {
        cache->value = settings->command[key].value;
        cache->source = XGRID_SETTING_COMMAND;
    } else if (xgrid_settings_environment_value(settings, key, &environment)) {
        cache->value = environment;
        cache->source = XGRID_SETTING_ENVIRONMENT;
    } else if (settings->toml[key].set) {
        cache->value = settings->toml[key].value;
        cache->source = XGRID_SETTING_TOML;
    } else {
        cache->value = g_defs[key].default_value;
        cache->source = XGRID_SETTING_DEFAULT;
    }

    cache->valid = true;
    *value = cache->value;
    if (source != NULL) {
        *source = cache->source;
    }
}

static void xgrid_settings_refresh_snapshot(XGridSettings *settings)
{
    qemu_mutex_lock(&settings->lock);
    uint64_t revision = xgrid_settings_revision();
    if (atomic_load_explicit(&settings->snapshot_valid,
                             memory_order_acquire) &&
        atomic_load_explicit(&settings->snapshot_revision,
                             memory_order_acquire) == revision) {
        qemu_mutex_unlock(&settings->lock);
        return;
    }

    int values[XGRID_SETTING__COUNT];
    int sources[XGRID_SETTING__COUNT];
    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        XGridSettingSource source;
        xgrid_settings_resolve(settings, (XGridSettingKey)i, &values[i],
                               &source);
        sources[i] = (int)source;
    }

    unsigned int seq = atomic_load_explicit(&settings->snapshot_seq,
                                            memory_order_relaxed);
    assert((seq & 1u) == 0);
    atomic_store_explicit(&settings->snapshot_seq, seq + 1u,
                          memory_order_seq_cst);
    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        atomic_store_explicit(&settings->snapshot_values[i], values[i],
                              memory_order_relaxed);
        atomic_store_explicit(&settings->snapshot_sources[i], sources[i],
                              memory_order_relaxed);
    }
    atomic_store_explicit(&settings->snapshot_revision, revision,
                          memory_order_relaxed);
    atomic_store_explicit(&settings->snapshot_valid, true,
                          memory_order_relaxed);
    atomic_store_explicit(&settings->snapshot_seq, seq + 2u,
                          memory_order_seq_cst);
    qemu_mutex_unlock(&settings->lock);
}

static void xgrid_settings_ensure_snapshot(XGridSettings *settings)
{
    uint64_t revision = xgrid_settings_revision();

    if (atomic_load_explicit(&settings->snapshot_valid,
                             memory_order_acquire) &&
        atomic_load_explicit(&settings->snapshot_revision,
                             memory_order_acquire) == revision) {
        return;
    }
    xgrid_settings_refresh_snapshot(settings);
}

int xgrid_settings_get(XGridSettings *settings, XGridSettingKey key,
                       XGridSettingSource *source)
{
    if (settings == NULL || key >= XGRID_SETTING__COUNT) {
        return 0;
    }

    xgrid_settings_init(settings);
    xgrid_settings_ensure_snapshot(settings);
    for (;;) {
        unsigned int begin = atomic_load_explicit(&settings->snapshot_seq,
                                                  memory_order_seq_cst);
        if (begin & 1u) {
            cpu_relax();
            continue;
        }
        int value = atomic_load_explicit(&settings->snapshot_values[key],
                                         memory_order_seq_cst);
        int source_value =
            atomic_load_explicit(&settings->snapshot_sources[key],
                                 memory_order_seq_cst);
        unsigned int end = atomic_load_explicit(&settings->snapshot_seq,
                                                memory_order_seq_cst);
        if (begin == end) {
            if (source != NULL) {
                *source = (XGridSettingSource)source_value;
            }
            return value;
        }
    }
}

uint64_t xgrid_settings_snapshot(XGridSettings *settings,
                                 int values[XGRID_SETTING__COUNT])
{
    if (settings == NULL || values == NULL) {
        return 0;
    }

    xgrid_settings_init(settings);
    xgrid_settings_ensure_snapshot(settings);
    for (;;) {
        unsigned int begin = atomic_load_explicit(&settings->snapshot_seq,
                                                  memory_order_seq_cst);
        if (begin & 1u) {
            cpu_relax();
            continue;
        }
        for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
            values[i] = atomic_load_explicit(&settings->snapshot_values[i],
                                             memory_order_seq_cst);
        }
        uint64_t revision =
            atomic_load_explicit(&settings->snapshot_revision,
                                 memory_order_seq_cst);
        unsigned int end = atomic_load_explicit(&settings->snapshot_seq,
                                                memory_order_seq_cst);
        if (begin == end) {
            return revision;
        }
    }
}

static XGridSettingLayer *xgrid_settings_layer(XGridSettings *settings,
                                               XGridSettingKey key,
                                               XGridSettingSource source)
{
    switch (source) {
    case XGRID_SETTING_TOML:
        return &settings->toml[key];
    case XGRID_SETTING_COMMAND:
        return &settings->command[key];
    case XGRID_SETTING_LAUNCH:
        return &settings->launch[key];
    default:
        return NULL;
    }
}

bool xgrid_settings_set(XGridSettings *settings, XGridSettingKey key,
                        int value, XGridSettingSource source)
{
    XGridSettingLayer *layer;
    const XGridSettingDef *def;

    if (settings == NULL || key >= XGRID_SETTING__COUNT) {
        return false;
    }

    layer = xgrid_settings_layer(settings, key, source);
    def = &g_defs[key];
    if (layer == NULL || value < def->minimum || value > def->maximum ||
        !xgrid_setting_allowed_value(key, value)) {
        return false;
    }

    xgrid_settings_init(settings);
    qemu_mutex_lock(&settings->lock);
    layer->set = true;
    layer->value = value;
    settings->cache[key].valid = false;
    xgrid_settings_changed();
    qemu_mutex_unlock(&settings->lock);
    return true;
}

bool xgrid_settings_clear(XGridSettings *settings, XGridSettingKey key,
                          XGridSettingSource source)
{
    XGridSettingLayer *layer;

    if (settings == NULL || key >= XGRID_SETTING__COUNT) {
        return false;
    }

    layer = xgrid_settings_layer(settings, key, source);
    if (layer == NULL) {
        return false;
    }

    xgrid_settings_init(settings);
    qemu_mutex_lock(&settings->lock);
    if (!layer->set) {
        qemu_mutex_unlock(&settings->lock);
        return false;
    }

    layer->set = false;
    layer->value = 0;
    settings->cache[key].valid = false;
    xgrid_settings_changed();
    qemu_mutex_unlock(&settings->lock);
    return true;
}

void xgrid_settings_clear_source(XGridSettings *settings,
                                 XGridSettingSource source)
{
    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        (void)xgrid_settings_clear(settings, (XGridSettingKey)i, source);
    }
    for (int i = 0; i < XGRID_STRING_SETTING__COUNT; i++) {
        (void)xgrid_settings_clear_string(settings, (XGridStringSettingKey)i,
                                          source);
    }
}

void xgrid_settings_reset(XGridSettings *settings)
{
    if (settings == NULL) {
        return;
    }

    xgrid_settings_init(settings);
    qemu_mutex_lock(&settings->lock);
    memset(settings->launch, 0, sizeof(settings->launch));
    memset(settings->command, 0, sizeof(settings->command));
    memset(settings->toml, 0, sizeof(settings->toml));
    memset(settings->cache, 0, sizeof(settings->cache));
    memset(settings->environment_parsed, 0,
           sizeof(settings->environment_parsed));
    memset(settings->environment_set, 0, sizeof(settings->environment_set));
    memset(settings->environment_value, 0,
           sizeof(settings->environment_value));
    memset(settings->string_launch, 0, sizeof(settings->string_launch));
    memset(settings->string_command, 0, sizeof(settings->string_command));
    memset(settings->string_toml, 0, sizeof(settings->string_toml));
    memset(settings->string_cache, 0, sizeof(settings->string_cache));
    memset(settings->string_environment_parsed, 0,
           sizeof(settings->string_environment_parsed));
    memset(settings->string_environment_set, 0,
           sizeof(settings->string_environment_set));
    memset(settings->string_environment_value, 0,
           sizeof(settings->string_environment_value));
    xgrid_settings_changed();
    qemu_mutex_unlock(&settings->lock);
}

char *xgrid_settings_to_json(XGridSettings *settings, size_t *length)
{
    GString *out = g_string_new("{\"version\":1,\"settings\":[");

    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        XGridSettingSource source = XGRID_SETTING_DEFAULT;
        int value =
            xgrid_settings_get(settings, (XGridSettingKey)i, &source);

        if (i > 0) {
            g_string_append_c(out, ',');
        }
        g_string_append_printf(
            out, "{\"key\":\"%s\",\"value\":%d,\"source\":\"%s\"}",
            g_defs[i].name, value, xgrid_setting_source_name(source));
    }

    g_string_append(out, "],\"strings\":[");
    for (int i = 0; i < XGRID_STRING_SETTING__COUNT; i++) {
        char value[XGRID_PRESET_PARAMS_MAX];
        XGridSettingSource source = XGRID_SETTING_DEFAULT;

        if (i > 0) {
            g_string_append_c(out, ',');
        }
        (void)xgrid_settings_get_string(
            settings, (XGridStringSettingKey)i, value, sizeof(value), &source);
        g_string_append(out, "{\"key\":");
        json_append_quoted(out, g_string_defs[i].name);
        g_string_append(out, ",\"value\":");
        json_append_quoted(out, value);
        g_string_append(out, ",\"source\":");
        json_append_quoted(out, xgrid_setting_source_name(source));
        g_string_append_c(out, '}');
    }

    g_string_append(out, "]}");
    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, false);
}

void xgrid_settings_emit_one(XGridSettings *settings, XGridSettingKey key)
{
    char message[XGRID_EVENT_MESSAGE_MAX];
    XGridSettingSource source = XGRID_SETTING_DEFAULT;
    int value;

    if (settings == NULL || key >= XGRID_SETTING__COUNT) {
        return;
    }

    value = xgrid_settings_get(settings, key, &source);
    g_snprintf(message, sizeof(message),
               "{\"key\":\"%s\",\"value\":%d,\"source\":\"%s\"}",
               g_defs[key].name, value,
               xgrid_setting_source_name(source));
    xgrid_event_emit(XGRID_EVENT_CONFIG, XGRID_EVENT_INFO, "config", value,
                     message);
}

void xgrid_settings_emit_all(XGridSettings *settings)
{
    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        xgrid_settings_emit_one(settings, (XGridSettingKey)i);
    }
}

/*
 * Compatibility wrappers. These use the context's resolver when one is
 * selected, or the process default for tests and standalone helpers.
 */

int xgrid_setting_get(XGridSettingKey key, XGridSettingSource *source)
{
    return xgrid_settings_get(xgrid_settings_current(), key, source);
}

uint64_t xgrid_setting_snapshot(int values[XGRID_SETTING__COUNT])
{
    return xgrid_settings_snapshot(xgrid_settings_current(), values);
}

bool xgrid_setting_set(XGridSettingKey key, int value,
                       XGridSettingSource source)
{
    return xgrid_settings_set(xgrid_settings_current(), key, value, source);
}

bool xgrid_setting_clear(XGridSettingKey key, XGridSettingSource source)
{
    return xgrid_settings_clear(xgrid_settings_current(), key, source);
}

void xgrid_setting_clear_source(XGridSettingSource source)
{
    xgrid_settings_clear_source(xgrid_settings_current(), source);
}

void xgrid_setting_reset(void)
{
    xgrid_settings_reset(xgrid_settings_current());
}

char *xgrid_setting_to_json(size_t *length)
{
    return xgrid_settings_to_json(xgrid_settings_current(), length);
}

void xgrid_setting_emit_one(XGridSettingKey key)
{
    xgrid_settings_emit_one(xgrid_settings_current(), key);
}

void xgrid_setting_emit_all(void)
{
    xgrid_settings_emit_all(xgrid_settings_current());
}

uint64_t xgrid_settings_revision(void)
{
    return (uint64_t)atomic_load_explicit(&g_settings_revision,
                                          memory_order_relaxed);
}
