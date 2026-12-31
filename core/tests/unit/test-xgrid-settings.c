/*
 * XGrid runtime settings tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-display.h"
#include "../../xgrid-core/events/xgrid-events.h"
#include "../../xgrid-core/settings/xgrid-settings.h"

static bool g_event_seen;
static XGridEvent g_event;

static void event_callback(const XGridEvent *event, void *opaque);

static void clear_environment(void)
{
    g_unsetenv("XGRID_PRESENT_FILTER");
    g_unsetenv("XGRID_FPS_LIMIT");
    g_unsetenv("XGRID_FRAME_SKIP");
    g_unsetenv("XGRID_FPS_OVERLAY");
    g_unsetenv("XGRID_DIAGNOSTIC_OVERLAY");
    g_unsetenv("XGRID_INPUT_OVERLAY");
    g_unsetenv("XGRID_STATS_OVERLAY");
    g_unsetenv("XGRID_CROP_LEFT");
    g_unsetenv("XGRID_CROP_RIGHT");
    g_unsetenv("XGRID_CROP_TOP");
    g_unsetenv("XGRID_CROP_BOTTOM");
    g_unsetenv("XGRID_ANISOTROPY");
    g_unsetenv("XGRID_FXAA");
    g_unsetenv("XGRID_DOWNSAMPLE");
    g_unsetenv("XGRID_PRESET");
    g_unsetenv("XGRID_PRESET_PARAMS");
}

static void reset_settings(void)
{
    clear_environment();
    xgrid_setting_reset();
}

static void test_defaults(void)
{
    XGridSettingSource source = XGRID_SETTING_LAUNCH;
    char path[XGRID_PRESET_PATH_MAX];
    char params[XGRID_PRESET_PARAMS_MAX];

    reset_settings();

    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_BILINEAR);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_LIMIT, &source), ==, 0);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_GAMMA, &source), ==, 100);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FRAME_SKIP, &source), ==, 1);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERLAY_POSITION, &source),
        ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERLAY_SCALE, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERLAY_OPACITY, &source),
        ==, 75);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERLAY_DETAIL, &source), ==,
        1);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERLAY_INTERVAL, &source),
        ==, 250);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERLAY_MARGIN, &source), ==,
        12);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_INPUT_OVERLAY, &source), ==,
        0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_STATS_OVERLAY, &source), ==,
        0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_OVERSCAN, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_CROP_LEFT, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_CROP_RIGHT, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_CROP_TOP, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_CROP_BOTTOM, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_ANISOTROPY, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FXAA, &source), ==, 0);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_DOWNSAMPLE, &source), ==, 0);
    g_assert_true(xgrid_setting_get_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, path, sizeof(path), &source));
    g_assert_cmpstr(path, ==, "");
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
    g_assert_true(xgrid_setting_get_string(
        XGRID_STRING_SETTING_PRESET_PARAMS, params, sizeof(params), &source));
    g_assert_cmpstr(params, ==, "");
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
}

static void test_precedence(void)
{
    XGridSettingSource source;

    reset_settings();

    g_setenv("XGRID_PRESENT_FILTER", "scanline", TRUE);
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                                    XGRID_FILTER_CRT, XGRID_SETTING_TOML));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_SCANLINE);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);

    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                                    XGRID_FILTER_FSR, XGRID_SETTING_COMMAND));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_FSR);
    g_assert_cmpint(source, ==, XGRID_SETTING_COMMAND);

    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                                    XGRID_FILTER_CAS, XGRID_SETTING_LAUNCH));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_CAS);
    g_assert_cmpint(source, ==, XGRID_SETTING_LAUNCH);

    g_assert_true(xgrid_setting_clear(XGRID_SETTING_PRESENT_FILTER,
                                      XGRID_SETTING_LAUNCH));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_FSR);
    g_assert_cmpint(source, ==, XGRID_SETTING_COMMAND);

    g_assert_true(xgrid_setting_clear(XGRID_SETTING_PRESENT_FILTER,
                                      XGRID_SETTING_COMMAND));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_SCANLINE);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);
}

static void test_toml(void)
{
    XGridSettingSource source;

    reset_settings();

    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                                    XGRID_FILTER_CRT, XGRID_SETTING_TOML));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_CRT);
    g_assert_cmpint(source, ==, XGRID_SETTING_TOML);

    g_assert_true(xgrid_setting_clear(XGRID_SETTING_PRESENT_FILTER,
                                      XGRID_SETTING_TOML));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_BILINEAR);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
}

static void test_rejects_invalid_values(void)
{
    reset_settings();

    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER, 99,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_FPS_LIMIT, 1001,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_FPS_LIMIT, -2,
                                     XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FPS_LIMIT, -1,
                                    XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_GAMMA, 10,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERSCAN, 21,
                                     XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERSCAN, -20,
                                    XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERSCAN, -21,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_LEFT, 97,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_RIGHT, -1,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_TOP, 73,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_BOTTOM, -1,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_ANISOTROPY, 3,
                                     XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_ANISOTROPY, 16,
                                    XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_ANISOTROPY, 32,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_DOWNSAMPLE, 3,
                                     XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_DOWNSAMPLE, 4,
                                    XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_FXAA, 2,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERLAY_POSITION,
                                     4, XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERLAY_SCALE, 5,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERLAY_OPACITY, 19,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERLAY_DETAIL, 3,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERLAY_INTERVAL,
                                     99, XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERLAY_MARGIN, 97,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_STATS_OVERLAY, 2,
                                     XGRID_SETTING_COMMAND));
    g_assert_false(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER, 1,
                                     XGRID_SETTING_ENVIRONMENT));
    g_assert_false(xgrid_setting_clear(XGRID_SETTING_PRESENT_FILTER,
                                       XGRID_SETTING_DEFAULT));
}

static void test_environment(void)
{
    XGridSettingSource source;

    reset_settings();

    g_setenv("XGRID_FPS_LIMIT", "60", TRUE);
    g_setenv("XGRID_FRAME_SKIP", "true", TRUE);
    g_setenv("XGRID_ANISOTROPY", "8", TRUE);
    g_setenv("XGRID_FXAA", "on", TRUE);
    g_setenv("XGRID_CROP_LEFT", "12", TRUE);
    g_setenv("XGRID_DOWNSAMPLE", "2", TRUE);
    g_setenv("XGRID_PRESENT_MODE", "vsync", TRUE);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_LIMIT, &source), ==, 60);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FRAME_SKIP, &source), ==, 1);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_ANISOTROPY, &source), ==, 8);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FXAA, &source), ==, 1);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_CROP_LEFT, &source), ==, 12);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_DOWNSAMPLE, &source), ==, 2);
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_MODE, &source), ==, 1);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);
    /* A live command-layer change overrides the initial environment value. */
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_MODE, 2,
                                    XGRID_SETTING_COMMAND));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_MODE, &source), ==, 2);
    g_assert_cmpint(source, ==, XGRID_SETTING_COMMAND);
    g_assert_true(xgrid_setting_clear(XGRID_SETTING_PRESENT_MODE,
                                      XGRID_SETTING_COMMAND));
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_MODE, &source), ==, 1);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);

    /* An invalid value is ignored instead of becoming zero. */
    g_setenv("XGRID_ANISOTROPY", "3", TRUE);
    xgrid_setting_reset();
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_ANISOTROPY, &source), ==, 0);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
    g_setenv("XGRID_FPS_LIMIT", "auto", TRUE);
    xgrid_setting_reset();
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_LIMIT, &source), ==,
        XGRID_FRAME_LIMIT_AUTO);
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);

    g_setenv("XGRID_FPS_LIMIT", "banana", TRUE);
    xgrid_setting_reset();
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_LIMIT, &source), ==, 0);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);

    /* An unknown filter name falls through to the next layer. */
    g_setenv("XGRID_PRESENT_FILTER", "bogus", TRUE);
    xgrid_setting_reset();
    g_assert_cmpint(
        xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_BILINEAR);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);
}

static void test_parse_assignment(void)
{
    XGridSettingKey key = XGRID_SETTING_PRESENT_GAMMA;
    int value = -1;

    g_assert_true(
        xgrid_setting_parse("present.filter=crt", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_FILTER);
    g_assert_cmpint(value, ==, XGRID_FILTER_CRT);

    g_assert_true(
        xgrid_setting_parse("present.frame-skip=on", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_FRAME_SKIP);
    g_assert_cmpint(value, ==, 1);

    g_assert_true(
        xgrid_setting_parse("present.fps-limit=144", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_FPS_LIMIT);
    g_assert_cmpint(value, ==, 144);
    g_assert_true(
        xgrid_setting_parse("present.fps-limit=auto", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_FPS_LIMIT);
    g_assert_cmpint(value, ==, XGRID_FRAME_LIMIT_AUTO);
    g_assert_true(
        xgrid_setting_parse("present.fps-limit=-1", &key, &value));
    g_assert_cmpint(value, ==, XGRID_FRAME_LIMIT_AUTO);
    g_assert_false(
        xgrid_setting_parse("present.fps-limit=-2", &key, &value));

    g_assert_true(
        xgrid_setting_parse("present.sink-mode=on", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_SINK_MODE);
    g_assert_cmpint(value, ==, 1);
    g_assert_true(
        xgrid_setting_parse("present.input-overlay=on", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_INPUT_OVERLAY);
    g_assert_cmpint(value, ==, 1);
    g_assert_true(
        xgrid_setting_parse("present.stats-overlay=on", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_STATS_OVERLAY);
    g_assert_cmpint(value, ==, 1);

    g_assert_true(
        xgrid_setting_parse("present.mode=mailbox", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_MODE);
    g_assert_cmpint(value, ==, 2);
    g_assert_true(xgrid_setting_parse("present.mode=VRR", &key, &value));
    g_assert_cmpint(value, ==, 4);
    g_assert_true(xgrid_setting_parse("present.mode=auto", &key, &value));
    g_assert_cmpint(value, ==, 0);

    g_assert_true(xgrid_setting_parse("present.hdr=on", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_HDR);
    g_assert_cmpint(value, ==, 1);
    g_assert_true(xgrid_setting_parse("present.hdr-mode=scrg", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_HDR_MODE);
    g_assert_cmpint(value, ==, 2);
    g_assert_true(xgrid_setting_parse("present.hdr-mode=1", &key, &value));
    g_assert_cmpint(value, ==, 1);
    g_assert_false(xgrid_setting_parse("present.hdr-mode=dolby", &key, &value));
    g_assert_true(
        xgrid_setting_parse("present.paper-white=300", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_PAPER_WHITE);
    g_assert_cmpint(value, ==, 300);
    g_assert_true(
        xgrid_setting_parse("present.peak-white=1500", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_PEAK_WHITE);
    g_assert_cmpint(value, ==, 1500);
    g_assert_true(xgrid_setting_parse("present.tone-map=soft", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_TONE_MAP);
    g_assert_cmpint(value, ==, 1);
    g_assert_true(xgrid_setting_parse("present.tone-map=clip", &key, &value));
    g_assert_cmpint(value, ==, 0);
    g_assert_false(xgrid_setting_parse("present.tone-map=hable", &key, &value));

    g_assert_true(xgrid_setting_parse("present.overlay-position=3", &key,
                                      &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_OVERLAY_POSITION);
    g_assert_cmpint(value, ==, 3);
    g_assert_true(xgrid_setting_parse("present.overlay-scale=4", &key,
                                      &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_OVERLAY_SCALE);
    g_assert_cmpint(value, ==, 4);
    g_assert_true(xgrid_setting_parse("present.overlay-opacity=90", &key,
                                      &value));
    g_assert_cmpint(value, ==, 90);
    g_assert_true(xgrid_setting_parse("present.overlay-detail=0", &key,
                                      &value));
    g_assert_cmpint(value, ==, 0);
    g_assert_true(xgrid_setting_parse("present.overlay-interval=1000", &key,
                                      &value));
    g_assert_cmpint(value, ==, 1000);
    g_assert_true(xgrid_setting_parse("present.overlay-margin=0", &key,
                                      &value));
    g_assert_cmpint(value, ==, 0);

    g_assert_true(
        xgrid_setting_parse("present.crop-left=96", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_CROP_LEFT);
    g_assert_cmpint(value, ==, 96);
    g_assert_true(
        xgrid_setting_parse("present.crop-bottom=72", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_CROP_BOTTOM);
    g_assert_cmpint(value, ==, 72);
    g_assert_false(
        xgrid_setting_parse("present.crop-right=97", &key, &value));
    g_assert_true(
        xgrid_setting_parse("present.anisotropy=8", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_ANISOTROPY);
    g_assert_cmpint(value, ==, 8);
    g_assert_false(
        xgrid_setting_parse("present.anisotropy=3", &key, &value));
    g_assert_true(xgrid_setting_parse("present.fxaa=on", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_FXAA);
    g_assert_cmpint(value, ==, 1);
    g_assert_true(
        xgrid_setting_parse("present.downsample=4", &key, &value));
    g_assert_cmpint(key, ==, XGRID_SETTING_PRESENT_DOWNSAMPLE);
    g_assert_cmpint(value, ==, 4);
    g_assert_false(
        xgrid_setting_parse("present.downsample=3", &key, &value));

    g_assert_false(xgrid_setting_parse("unknown=1", &key, &value));
    g_assert_false(xgrid_setting_parse("present.filter=bogus", &key, &value));
    g_assert_false(xgrid_setting_parse("present.filter", &key, &value));
    g_assert_false(xgrid_setting_parse("present.mode=bogus", &key, &value));
}

static void test_string_settings(void)
{
    XGridSettingSource source = XGRID_SETTING_DEFAULT;
    char value[XGRID_PRESET_PARAMS_MAX];
    char oversized[XGRID_PRESET_PATH_MAX + 1];
    const char *parsed_value = NULL;
    XGridStringSettingKey string_key = XGRID_STRING_SETTING__COUNT;
    char *json;

    reset_settings();

    g_assert_true(xgrid_setting_set_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, "crt/crt-lottes.slangp",
        XGRID_SETTING_TOML));
    g_assert_true(xgrid_setting_get_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, value, sizeof(value), &source));
    g_assert_cmpstr(value, ==, "crt/crt-lottes.slangp");
    g_assert_cmpint(source, ==, XGRID_SETTING_TOML);

    g_setenv("XGRID_PRESET", "crt/crt-geom.slangp", TRUE);
    xgrid_setting_reset();
    g_assert_true(xgrid_setting_get_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, value, sizeof(value), &source));
    g_assert_cmpstr(value, ==, "crt/crt-geom.slangp");
    g_assert_cmpint(source, ==, XGRID_SETTING_ENVIRONMENT);

    g_assert_true(xgrid_setting_set_string(
        XGRID_STRING_SETTING_PRESET_PARAMS, "shadowMask=1.5;maskstr=0.5",
        XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_get_string(
        XGRID_STRING_SETTING_PRESET_PARAMS, value, sizeof(value), &source));
    g_assert_cmpstr(value, ==, "shadowMask=1.5;maskstr=0.5");
    g_assert_cmpint(source, ==, XGRID_SETTING_COMMAND);
    g_assert_true(xgrid_setting_clear_string(
        XGRID_STRING_SETTING_PRESET_PARAMS, XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_get_string(
        XGRID_STRING_SETTING_PRESET_PARAMS, value, sizeof(value), &source));
    g_assert_cmpstr(value, ==, "");
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);

    g_assert_false(xgrid_setting_set_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, "x", XGRID_SETTING_ENVIRONMENT));
    g_assert_false(xgrid_setting_clear_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, XGRID_SETTING_DEFAULT));

    memset(oversized, 'a', XGRID_PRESET_PATH_MAX);
    oversized[XGRID_PRESET_PATH_MAX] = '\0';
    g_assert_false(xgrid_setting_set_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, oversized,
        XGRID_SETTING_COMMAND));

    g_assert_true(xgrid_setting_parse_string(
        "present.preset=crt/crt-guest-advanced.slangp", &string_key,
        &parsed_value));
    g_assert_cmpint(string_key, ==, XGRID_STRING_SETTING_PRESENT_PRESET);
    g_assert_cmpstr(parsed_value, ==, "crt/crt-guest-advanced.slangp");
    g_assert_true(xgrid_setting_parse_string(
        "present.preset-params=hardScan=-8;maskDark=0.5", &string_key,
        &parsed_value));
    g_assert_cmpint(string_key, ==, XGRID_STRING_SETTING_PRESET_PARAMS);
    g_assert_cmpstr(parsed_value, ==, "hardScan=-8;maskDark=0.5");
    g_assert_false(xgrid_setting_parse_string("present.preset", &string_key,
                                              &parsed_value));
    g_assert_false(xgrid_setting_parse_string("unknown=value", &string_key,
                                              &parsed_value));

    g_unsetenv("XGRID_PRESET");
    reset_settings();
    g_assert_true(xgrid_setting_set_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, "a\"b\\c\n", XGRID_SETTING_TOML));
    json = xgrid_setting_to_json(NULL);
    g_assert_nonnull(json);
    g_assert_nonnull(strstr(json, "\"strings\":["));
    g_assert_nonnull(strstr(json, "\"key\":\"present.preset\""));
    g_assert_nonnull(strstr(json, "\"value\":\"a\\\"b\\\\c\\n\""));
    g_free(json);

    reset_settings();
    g_event_seen = false;
    xgrid_event_set_callback(event_callback, NULL);
    g_assert_true(xgrid_setting_set_string(
        XGRID_STRING_SETTING_PRESENT_PRESET, "crt/crt-lottes.slangp",
        XGRID_SETTING_COMMAND));
    xgrid_setting_emit_string_one(XGRID_STRING_SETTING_PRESENT_PRESET);
    g_assert_true(g_event_seen);
    g_assert_cmpint(g_event.type, ==, XGRID_EVENT_CONFIG);
    g_assert_nonnull(strstr(g_event.message, "\"key\":\"present.preset\""));
    g_assert_nonnull(
        strstr(g_event.message, "\"value\":\"crt/crt-lottes.slangp\""));
    g_assert_nonnull(strstr(g_event.message, "\"source\":\"command\""));
    xgrid_event_set_callback(NULL, NULL);
    reset_settings();
}

static void test_json(void)
{
    size_t length = 0;
    char *json;

    reset_settings();
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                                    XGRID_FILTER_CRT, XGRID_SETTING_TOML));

    json = xgrid_setting_to_json(&length);
    g_assert_nonnull(json);
    g_assert_cmpuint(length, >, 0);
    g_assert_nonnull(strstr(json, "\"version\":1"));
    g_assert_nonnull(strstr(json, "\"key\":\"present.filter\""));
    g_assert_nonnull(strstr(json, "\"source\":\"toml\""));
    g_free(json);
}

static void event_callback(const XGridEvent *event, void *opaque)
{
    (void)opaque;

    if (event->type == XGRID_EVENT_CONFIG) {
        g_event_seen = true;
        g_event = *event;
    }
}

static void test_event(void)
{
    reset_settings();
    g_event_seen = false;
    xgrid_event_set_callback(event_callback, NULL);

    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_GAMMA, 150,
                                    XGRID_SETTING_TOML));
    xgrid_setting_emit_one(XGRID_SETTING_PRESENT_GAMMA);

    g_assert_true(g_event_seen);
    g_assert_cmpint(g_event.type, ==, XGRID_EVENT_CONFIG);
    g_assert_cmpint(g_event.level, ==, XGRID_EVENT_INFO);
    g_assert_cmpint(g_event.value, ==, 150);
    g_assert_nonnull(strstr(g_event.message, "\"key\":\"present.gamma\""));
    g_assert_nonnull(strstr(g_event.message, "\"source\":\"toml\""));

    xgrid_event_set_callback(NULL, NULL);
}

static void test_settings_objects_are_independent(void)
{
    XGridSettings *first = xgrid_settings_create();
    XGridSettings *second = xgrid_settings_create();
    XGridSettingSource source;

    clear_environment();
    g_assert_nonnull(first);
    g_assert_nonnull(second);

    g_assert_true(xgrid_settings_set(first, XGRID_SETTING_PRESENT_FILTER,
                                     XGRID_FILTER_CRT, XGRID_SETTING_TOML));
    g_assert_cmpint(
        xgrid_settings_get(first, XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_CRT);
    g_assert_cmpint(source, ==, XGRID_SETTING_TOML);
    g_assert_cmpint(
        xgrid_settings_get(second, XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_BILINEAR);
    g_assert_cmpint(source, ==, XGRID_SETTING_DEFAULT);

    xgrid_settings_reset(first);
    g_assert_cmpint(
        xgrid_settings_get(first, XGRID_SETTING_PRESENT_FILTER, &source), ==,
        XGRID_FILTER_BILINEAR);

    xgrid_settings_destroy(first);
    xgrid_settings_destroy(second);
}

static void test_snapshot_cache(void)
{
    int values[XGRID_SETTING__COUNT];
    uint64_t revision;

    reset_settings();
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_BRIGHTNESS, 20,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_CONTRAST, -15,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_SATURATION, 35,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_GAMMA, 150,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_INTEGER_SCALE, 1,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_OVERSCAN, 10,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(
        XGRID_SETTING_PRESENT_OVERLAY_POSITION, 3, XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(
        XGRID_SETTING_PRESENT_OVERLAY_SCALE, 4, XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(
        XGRID_SETTING_PRESENT_OVERLAY_OPACITY, 90, XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(
        XGRID_SETTING_PRESENT_OVERLAY_DETAIL, 0, XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(
        XGRID_SETTING_PRESENT_OVERLAY_INTERVAL, 1000,
        XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(
        XGRID_SETTING_PRESENT_OVERLAY_MARGIN, 0, XGRID_SETTING_COMMAND));

    revision = xgrid_setting_snapshot(values);
    g_assert_cmpuint(revision, >, 0);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_BRIGHTNESS], ==, 20);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_CONTRAST], ==, -15);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_SATURATION], ==, 35);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_GAMMA], ==, 150);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_INTEGER_SCALE], ==, 1);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERSCAN], ==, 10);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERLAY_POSITION], ==, 3);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERLAY_SCALE], ==, 4);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERLAY_OPACITY], ==, 90);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERLAY_DETAIL], ==, 0);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERLAY_INTERVAL], ==,
                    1000);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_OVERLAY_MARGIN], ==, 0);

    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_GAMMA, 220,
                                    XGRID_SETTING_COMMAND));
    g_assert_cmpuint(xgrid_setting_snapshot(values), >, revision);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_GAMMA], ==, 220);
    g_assert_cmpint(values[XGRID_SETTING_PRESENT_BRIGHTNESS], ==, 20);

    reset_settings();
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/settings/defaults", test_defaults);
    g_test_add_func("/xgrid/settings/precedence", test_precedence);
    g_test_add_func("/xgrid/settings/toml", test_toml);
    g_test_add_func("/xgrid/settings/invalid", test_rejects_invalid_values);
    g_test_add_func("/xgrid/settings/environment", test_environment);
    g_test_add_func("/xgrid/settings/parse", test_parse_assignment);
    g_test_add_func("/xgrid/settings/strings", test_string_settings);
    g_test_add_func("/xgrid/settings/json", test_json);
    g_test_add_func("/xgrid/settings/event", test_event);
    g_test_add_func("/xgrid/settings/objects",
                    test_settings_objects_are_independent);
    g_test_add_func("/xgrid/settings/snapshot", test_snapshot_cache);

    return g_test_run();
}
