/*
 * XGrid runtime settings.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See settings/xgrid-settings.h. Values live in independent layers so the
 * winner can change without losing what a lower layer asked for: clearing an
 * ABI override falls back to the environment, the TOML file or the default.
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"

#include "../display/xgrid-display.h"
#include "../events/xgrid-events.h"
#include "xgrid-settings.h"

#include <string.h>

#define XGRID_SETTING_FPS_MAX 1000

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
        "present.fps-limit", "XGRID_FPS_LIMIT", 0, XGRID_SETTING_FPS_MAX, 0,
    },
    [XGRID_SETTING_PRESENT_FRAME_SKIP] = {
        "present.frame-skip", "XGRID_FRAME_SKIP", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_FPS_OVERLAY] = {
        "present.fps-overlay", "XGRID_FPS_OVERLAY", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY] = {
        "present.diagnostic-overlay", "XGRID_DIAGNOSTIC_OVERLAY", 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_INTEGER_SCALE] = {
        "present.integer-scale", NULL, 0, 1, 0,
    },
    [XGRID_SETTING_PRESENT_OVERSCAN] = {
        "present.overscan", NULL, 0, XGRID_OVERSCAN_MAX, 0,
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
    [XGRID_SETTING_EMBED] = {
        "embed", "XGRID_EMBED", 0, 1, 0,
    },
};

static const char *const g_filter_names[] = {
    "nearest",       "bilinear",    "scanline", "crt",
    "sharp-bilinear", "crt-curved", "bicubic",  "lanczos",
    "scale2x",       "crt-slot",    "crt-shadow", "cas",
    "fsr",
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

static QemuMutex g_lock;
static gsize g_lock_once;

static XGridSettingLayer g_launch[XGRID_SETTING__COUNT];
static XGridSettingLayer g_command[XGRID_SETTING__COUNT];
static XGridSettingLayer g_toml[XGRID_SETTING__COUNT];
static XGridSettingCache g_cache[XGRID_SETTING__COUNT];

static bool g_environment_parsed[XGRID_SETTING__COUNT];
static bool g_environment_set[XGRID_SETTING__COUNT];
static int g_environment_value[XGRID_SETTING__COUNT];

static void xgrid_setting_init(void)
{
    if (g_once_init_enter(&g_lock_once)) {
        qemu_mutex_init(&g_lock);
        g_once_init_leave(&g_lock_once, 1);
    }
}

static bool xgrid_setting_is_bool(XGridSettingKey key)
{
    switch (key) {
    case XGRID_SETTING_PRESENT_FRAME_SKIP:
    case XGRID_SETTING_PRESENT_FPS_OVERLAY:
    case XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY:
    case XGRID_SETTING_PRESENT_INTEGER_SCALE:
    case XGRID_SETTING_EMBED:
        return true;
    default:
        return false;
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

static bool xgrid_setting_environment_value(XGridSettingKey key, int *value)
{
    const XGridSettingDef *def = &g_defs[key];
    const char *text;
    int parsed;

    if (!g_environment_parsed[key]) {
        g_environment_parsed[key] = true;
        if (def->environment != NULL) {
            text = getenv(def->environment);
            if (text != NULL &&
                xgrid_setting_parse_value(key, text, &parsed)) {
                g_environment_set[key] = true;
                g_environment_value[key] = parsed;
            }
        }
    }

    if (!g_environment_set[key]) {
        return false;
    }

    *value = g_environment_value[key];
    return true;
}

static void xgrid_setting_resolve(XGridSettingKey key, int *value,
                                   XGridSettingSource *source)
{
    XGridSettingCache *cache = &g_cache[key];
    int environment;

    if (cache->valid) {
        *value = cache->value;
        if (source != NULL) {
            *source = cache->source;
        }
        return;
    }

    if (g_launch[key].set) {
        cache->value = g_launch[key].value;
        cache->source = XGRID_SETTING_LAUNCH;
    } else if (g_command[key].set) {
        cache->value = g_command[key].value;
        cache->source = XGRID_SETTING_COMMAND;
    } else if (xgrid_setting_environment_value(key, &environment)) {
        cache->value = environment;
        cache->source = XGRID_SETTING_ENVIRONMENT;
    } else if (g_toml[key].set) {
        cache->value = g_toml[key].value;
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

int xgrid_setting_get(XGridSettingKey key, XGridSettingSource *source)
{
    int value = 0;

    if (key >= XGRID_SETTING__COUNT) {
        return 0;
    }

    xgrid_setting_init();
    qemu_mutex_lock(&g_lock);
    xgrid_setting_resolve(key, &value, source);
    qemu_mutex_unlock(&g_lock);
    return value;
}

static XGridSettingLayer *xgrid_setting_layer(XGridSettingKey key,
                                              XGridSettingSource source)
{
    switch (source) {
    case XGRID_SETTING_TOML:
        return &g_toml[key];
    case XGRID_SETTING_COMMAND:
        return &g_command[key];
    case XGRID_SETTING_LAUNCH:
        return &g_launch[key];
    default:
        return NULL;
    }
}

bool xgrid_setting_set(XGridSettingKey key, int value,
                       XGridSettingSource source)
{
    XGridSettingLayer *layer;
    const XGridSettingDef *def;

    if (key >= XGRID_SETTING__COUNT) {
        return false;
    }

    layer = xgrid_setting_layer(key, source);
    def = &g_defs[key];
    if (layer == NULL || value < def->minimum || value > def->maximum) {
        return false;
    }

    xgrid_setting_init();
    qemu_mutex_lock(&g_lock);
    layer->set = true;
    layer->value = value;
    g_cache[key].valid = false;
    qemu_mutex_unlock(&g_lock);
    return true;
}

bool xgrid_setting_clear(XGridSettingKey key, XGridSettingSource source)
{
    XGridSettingLayer *layer;

    if (key >= XGRID_SETTING__COUNT) {
        return false;
    }

    layer = xgrid_setting_layer(key, source);
    if (layer == NULL) {
        return false;
    }

    xgrid_setting_init();
    qemu_mutex_lock(&g_lock);
    if (!layer->set) {
        qemu_mutex_unlock(&g_lock);
        return false;
    }

    layer->set = false;
    layer->value = 0;
    g_cache[key].valid = false;
    qemu_mutex_unlock(&g_lock);
    return true;
}

void xgrid_setting_clear_source(XGridSettingSource source)
{
    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        (void)xgrid_setting_clear((XGridSettingKey)i, source);
    }
}

void xgrid_setting_reset(void)
{
    xgrid_setting_init();
    qemu_mutex_lock(&g_lock);
    memset(g_launch, 0, sizeof(g_launch));
    memset(g_command, 0, sizeof(g_command));
    memset(g_toml, 0, sizeof(g_toml));
    memset(g_cache, 0, sizeof(g_cache));
    memset(g_environment_parsed, 0, sizeof(g_environment_parsed));
    memset(g_environment_set, 0, sizeof(g_environment_set));
    memset(g_environment_value, 0, sizeof(g_environment_value));
    qemu_mutex_unlock(&g_lock);
}

char *xgrid_setting_to_json(size_t *length)
{
    GString *out = g_string_new("{\"version\":1,\"settings\":[");

    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        XGridSettingSource source;
        int value = xgrid_setting_get((XGridSettingKey)i, &source);

        if (i > 0) {
            g_string_append_c(out, ',');
        }
        g_string_append_printf(
            out, "{\"key\":\"%s\",\"value\":%d,\"source\":\"%s\"}",
            g_defs[i].name, value, xgrid_setting_source_name(source));
    }

    g_string_append(out, "]}");
    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, false);
}

void xgrid_setting_emit_one(XGridSettingKey key)
{
    char message[XGRID_EVENT_MESSAGE_MAX];
    XGridSettingSource source;
    int value;

    if (key >= XGRID_SETTING__COUNT) {
        return;
    }

    value = xgrid_setting_get(key, &source);
    g_snprintf(message, sizeof(message),
               "{\"key\":\"%s\",\"value\":%d,\"source\":\"%s\"}",
               g_defs[key].name, value,
               xgrid_setting_source_name(source));
    xgrid_event_emit(XGRID_EVENT_CONFIG, XGRID_EVENT_INFO, "config", value,
                     message);
}

void xgrid_setting_emit_all(void)
{
    for (int i = 0; i < XGRID_SETTING__COUNT; i++) {
        xgrid_setting_emit_one((XGridSettingKey)i);
    }
}
