/*
 * XGrid runtime settings.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One resolver for the integer settings a host can select at several levels.
 * The order is fixed and tested:
 *
 *   launch argument > command (CONFIG SET) > environment > TOML > default
 *
 * A layer stores its own value; the resolver caches the winning value and
 * invalidates the cache when a layer changes. Environment values are parsed
 * once and refreshed by xgrid_setting_reset(). The effective configuration is
 * available as JSON and as one `config` event per key.
 */

#ifndef XGRID_SETTINGS_H
#define XGRID_SETTINGS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Where an effective value came from, in increasing precedence. */
typedef enum XGridSettingSource {
    XGRID_SETTING_DEFAULT = 0,
    XGRID_SETTING_TOML = 1,
    XGRID_SETTING_ENVIRONMENT = 2,
    XGRID_SETTING_COMMAND = 3,
    XGRID_SETTING_LAUNCH = 4,
} XGridSettingSource;

/** Integer settings shared by the display and command surfaces. */
typedef enum XGridSettingKey {
    XGRID_SETTING_PRESENT_FILTER = 0,
    XGRID_SETTING_PRESENT_FPS_LIMIT,
    XGRID_SETTING_PRESENT_FRAME_SKIP,
    XGRID_SETTING_PRESENT_FPS_OVERLAY,
    XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY,
    XGRID_SETTING_PRESENT_INPUT_OVERLAY,
    XGRID_SETTING_PRESENT_INTEGER_SCALE,
    XGRID_SETTING_PRESENT_OVERSCAN,
    XGRID_SETTING_PRESENT_BRIGHTNESS,
    XGRID_SETTING_PRESENT_CONTRAST,
    XGRID_SETTING_PRESENT_SATURATION,
    XGRID_SETTING_PRESENT_GAMMA,
    XGRID_SETTING_PRESENT_SINK_MODE,
    XGRID_SETTING_PRESENT_MODE,
    XGRID_SETTING_PRESENT_HDR,
    XGRID_SETTING_PRESENT_HDR_MODE,
    XGRID_SETTING_PRESENT_PAPER_WHITE,
    XGRID_SETTING_PRESENT_PEAK_WHITE,
    XGRID_SETTING_PRESENT_TONE_MAP,
    XGRID_SETTING_PRESENT_OVERLAY_POSITION,
    XGRID_SETTING_PRESENT_OVERLAY_SCALE,
    XGRID_SETTING_PRESENT_OVERLAY_OPACITY,
    XGRID_SETTING_PRESENT_OVERLAY_DETAIL,
    XGRID_SETTING_PRESENT_OVERLAY_INTERVAL,
    XGRID_SETTING_PRESENT_OVERLAY_MARGIN,
    XGRID_SETTING_PRESENT_STATS_OVERLAY,
    XGRID_SETTING_PRESENT_CROP_LEFT,
    XGRID_SETTING_PRESENT_CROP_RIGHT,
    XGRID_SETTING_PRESENT_CROP_TOP,
    XGRID_SETTING_PRESENT_CROP_BOTTOM,
    XGRID_SETTING_PRESENT_ANISOTROPY,
    XGRID_SETTING_PRESENT_FXAA,
    XGRID_SETTING_PRESENT_DOWNSAMPLE,
    XGRID_SETTING__COUNT,
} XGridSettingKey;

/** One independent settings resolver, owned by a core context. */
typedef struct XGridSettings XGridSettings;

/** Creates an empty settings resolver. */
XGridSettings *xgrid_settings_create(void);

/** Destroys one settings resolver. */
void xgrid_settings_destroy(XGridSettings *settings);

/** Selects the resolver the compatibility wrappers use. */
void xgrid_settings_select(XGridSettings *settings);

/** Gets one effective value from a resolver. */
int xgrid_settings_get(XGridSettings *settings, XGridSettingKey key,
                       XGridSettingSource *source);

/**
 * Copies all effective setting values from one consistent cached snapshot.
 *
 * The cache is refreshed under the settings lock only after a control change;
 * steady-state reads are lock-free. Returns the settings revision represented
 * by the copied snapshot, or 0 for invalid arguments.
 */
uint64_t xgrid_settings_snapshot(XGridSettings *settings,
                                 int values[XGRID_SETTING__COUNT]);

/** Stores one layer value in a resolver. */
bool xgrid_settings_set(XGridSettings *settings, XGridSettingKey key,
                        int value, XGridSettingSource source);

/** Clears one layer value in a resolver. */
bool xgrid_settings_clear(XGridSettings *settings, XGridSettingKey key,
                          XGridSettingSource source);

/** Clears one writable layer in a resolver. */
void xgrid_settings_clear_source(XGridSettings *settings,
                                 XGridSettingSource source);

/** Drops every layer and cache in a resolver. */
void xgrid_settings_reset(XGridSettings *settings);

/** Builds a resolver's effective configuration as JSON. */
char *xgrid_settings_to_json(XGridSettings *settings, size_t *length);

/** Emits one `config` event for a resolver key. */
void xgrid_settings_emit_one(XGridSettings *settings, XGridSettingKey key);

/** Emits one `config` event for every resolver key. */
void xgrid_settings_emit_all(XGridSettings *settings);

/**
 * Writes the effective value of @p key to @p value.
 *
 * When @p source is not NULL it receives the layer that won. An unknown key
 * returns 0 and leaves the outputs untouched.
 */
int xgrid_setting_get(XGridSettingKey key, XGridSettingSource *source);

/**
 * Copies the selected resolver's cached setting snapshot into @p values.
 * Returns the settings revision represented by the snapshot.
 */
uint64_t xgrid_setting_snapshot(int values[XGRID_SETTING__COUNT]);

/**
 * Stores one layer value. ENV and DEFAULT are read-only sources and are
 * refused. Returns false for an unknown key, a read-only source or a value
 * outside the key's range.
 */
bool xgrid_setting_set(XGridSettingKey key, int value,
                       XGridSettingSource source);

/**
 * Removes one layer value, letting lower layers decide again. Returns false
 * for an unknown key, a read-only source or a layer that was not set.
 */
bool xgrid_setting_clear(XGridSettingKey key, XGridSettingSource source);

/** Removes every value in one writable layer. */
void xgrid_setting_clear_source(XGridSettingSource source);

/**
 * Drops every layer, cache and parsed environment value. Tests call this
 * between cases; a core process calls it once before loading settings.
 */
void xgrid_setting_reset(void);

/** Returns the stable name of a key, or NULL. */
const char *xgrid_setting_key_name(XGridSettingKey key);

/** Resolves a stable key name such as "present.filter". */
bool xgrid_setting_key_from_name(const char *name, XGridSettingKey *key);

/** Returns the stable name of a source ("default", "toml", ...), or NULL. */
const char *xgrid_setting_source_name(XGridSettingSource source);

/**
 * Parses "key=value" into a key and a value.
 *
 * Filter names, on/off booleans and plain decimal integers are accepted.
 * Returns false for an unknown key or an invalid value.
 */
bool xgrid_setting_parse(const char *text, XGridSettingKey *key, int *value);

/** Parses the value text for one known key. */
bool xgrid_setting_parse_value(XGridSettingKey key, const char *text,
                               int *value);

/**
 * Builds the effective configuration as JSON.
 *
 * The caller owns the returned string (g_free). @p length receives its byte
 * length when not NULL.
 */
char *xgrid_setting_to_json(size_t *length);

/**
 * Emits one `config` event for @p key with its effective value and source.
 * The message is a JSON object.
 */
void xgrid_setting_emit_one(XGridSettingKey key);

/** Emits a `config` event for every key. */
void xgrid_setting_emit_all(void);

/**
 * Returns a monotonic counter that changes whenever a setting layer is stored,
 * cleared or reset. The render loop uses it to notice live presentation
 * setting changes without polling every key.
 */
uint64_t xgrid_settings_revision(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_SETTINGS_H */
