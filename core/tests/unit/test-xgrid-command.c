/*
 * XGrid command dispatcher tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/abi/xgrid-core.h"
#include "../../xgrid-core/command/xgrid-command.h"
#include "../../xgrid-core/display/xgrid-display.h"
#include "../../xgrid-core/settings/xgrid-settings.h"

#define TEST_COMMAND_ID 9u

static int g_calls;

static int test_handler(void *opaque, const XGridCommand *command,
                        XGridCommandResult *result)
{
    (void)opaque;
    g_calls++;
    result->value = command->argc > 0 ? command->args[0] * 2 : 7;
    return XGRID_STATUS_OK;
}

static void test_ping(void)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = XGRID_CMD_PING,
    };
    XGridCommandResult result;

    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, &result), ==,
                    XGRID_STATUS_OK);
    g_assert_cmpint(result.value, ==, XGRID_PROTOCOL_VERSION);
}

static void test_unknown_command(void)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = 999,
    };
    XGridCommandResult result;

    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, &result), ==,
                    XGRID_STATUS_UNKNOWN_COMMAND);
}

static void test_bad_version(void)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION + 1,
        .id = XGRID_CMD_PING,
    };
    XGridCommandResult result;

    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, &result), ==,
                    XGRID_STATUS_BAD_VERSION);
}

static void test_argument_count(void)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = TEST_COMMAND_ID,
        .argc = 0,
    };
    XGridCommandResult result;

    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, &result), ==,
                    XGRID_STATUS_BAD_ARGUMENT);

    command.argc = 2;
    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, &result), ==,
                    XGRID_STATUS_BAD_ARGUMENT);
}

static void test_runs_the_handler(void)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = TEST_COMMAND_ID,
        .argc = 1,
        .args = { 21 },
    };
    XGridCommandResult result;
    int before = g_calls;

    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, &result), ==,
                    XGRID_STATUS_OK);
    g_assert_cmpint(result.value, ==, 42);
    g_assert_cmpint(g_calls, ==, before + 1);
}

static void test_rejects_null_input(void)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = XGRID_CMD_PING,
    };
    XGridCommandResult result;

    g_assert_cmpint(xgrid_command_dispatch(NULL, NULL, &result), ==,
                    XGRID_STATUS_BAD_ARGUMENT);
    g_assert_cmpint(xgrid_command_dispatch(NULL, &command, NULL), ==,
                    XGRID_STATUS_BAD_ARGUMENT);
}

static void test_registries_are_independent(void)
{
    XGridCommandRegistry *first = xgrid_command_registry_create();
    XGridCommandRegistry *second = xgrid_command_registry_create();
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = TEST_COMMAND_ID,
        .argc = 1,
        .args = { 21 },
    };
    XGridCommandResult result;

    g_assert_nonnull(first);
    g_assert_nonnull(second);
    g_assert_true(xgrid_command_registry_register_on_thread(
        first, TEST_COMMAND_ID, "TEST", 1, 1, XGRID_THREAD_MAIN,
        test_handler));

    g_assert_cmpint(xgrid_command_registry_dispatch(first, NULL, &command,
                                                    &result),
                    ==, XGRID_STATUS_OK);
    g_assert_cmpint(result.value, ==, 42);
    g_assert_cmpint(xgrid_command_registry_dispatch(second, NULL, &command,
                                                    &result),
                    ==, XGRID_STATUS_UNKNOWN_COMMAND);

    xgrid_command_registry_destroy(first);
    xgrid_command_registry_destroy(second);
}

static void test_frame_limit_resolution(void)
{
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 59.94), ==, 60);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 119.88), ==, 120);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 165.0), ==, 165);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 0.0), ==, 60);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, -1.0), ==, 60);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 0.1), ==, 60);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 1.0), ==, 1);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 29.97), ==, 30);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(-1, 5000.0), ==,
                    XGRID_FRAME_LIMIT_MAX);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(0, 144.0), ==, 0);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(60, 144.0), ==, 60);
    g_assert_cmpint(xgrid_present_resolve_frame_limit(1001, 60.0), ==, 0);

    xgrid_setting_reset();
    g_assert_cmpint(xgrid_present_set_frame_limit(-2), ==, -1);
    g_assert_cmpint(xgrid_present_set_frame_limit(1001), ==, -1);
    g_assert_cmpint(xgrid_present_set_frame_limit(-1), ==, 0);
    g_assert_cmpint(xgrid_present_frame_limit(), ==, XGRID_FRAME_LIMIT_AUTO);
    g_assert_cmpint(xgrid_present_set_frame_limit(0), ==, 0);
    g_assert_cmpint(xgrid_present_frame_limit(), ==, 0);
    g_assert_cmpint(xgrid_present_set_frame_limit(60), ==, 0);
    g_assert_cmpint(xgrid_present_frame_limit(), ==, 60);
    xgrid_setting_reset();
}

static void test_settings_revision(void)
{
    uint64_t before = xgrid_settings_revision();

    xgrid_setting_reset();
    g_assert_cmpuint(xgrid_settings_revision(), >, before);

    before = xgrid_settings_revision();
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                                    XGRID_FILTER_NEAREST,
                                    XGRID_SETTING_COMMAND));
    g_assert_cmpuint(xgrid_settings_revision(), >, before);

    before = xgrid_settings_revision();
    g_assert_true(xgrid_setting_clear(XGRID_SETTING_PRESENT_FILTER,
                                      XGRID_SETTING_COMMAND));
    g_assert_cmpuint(xgrid_settings_revision(), >, before);

    xgrid_setting_reset();
}

static void test_presentation_snapshot(void)
{
    int brightness, contrast, saturation, gamma;
    int integer_scale, overscan;
    int crop_left, crop_right, crop_top, crop_bottom;
    XGridPresentOverlayOptions options;
    char preset[XGRID_PRESET_PATH_MAX];
    char params[XGRID_PRESET_PARAMS_MAX];
    char oversized[XGRID_PRESET_PATH_MAX + 1];

    xgrid_setting_reset();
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
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_LEFT, 8,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_RIGHT, 12,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_TOP, 4,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_BOTTOM, 6,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_ANISOTROPY, 16,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_FXAA, 1,
                                    XGRID_SETTING_COMMAND));
    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_DOWNSAMPLE, 2,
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

    xgrid_present_color(&brightness, &contrast, &saturation, &gamma);
    g_assert_cmpint(brightness, ==, 20);
    g_assert_cmpint(contrast, ==, -15);
    g_assert_cmpint(saturation, ==, 35);
    g_assert_cmpint(gamma, ==, 150);

    xgrid_present_geometry(&integer_scale, &overscan);
    g_assert_cmpint(integer_scale, ==, 1);
    g_assert_cmpint(overscan, ==, 10);

    xgrid_present_crop(&crop_left, &crop_right, &crop_top, &crop_bottom);
    g_assert_cmpint(crop_left, ==, 8);
    g_assert_cmpint(crop_right, ==, 12);
    g_assert_cmpint(crop_top, ==, 4);
    g_assert_cmpint(crop_bottom, ==, 6);
    g_assert_cmpint(xgrid_present_anisotropy(), ==, 16);
    g_assert_true(xgrid_present_fxaa());
    g_assert_cmpint(xgrid_present_downsample(), ==, 2);
    g_assert_cmpint(xgrid_present_set_anisotropy(3), ==, -1);
    g_assert_cmpint(xgrid_present_set_downsample(3), ==, -1);
    g_assert_cmpint(xgrid_present_set_geometry(0, -20), ==, 0);
    g_assert_cmpint(xgrid_present_set_geometry(0, -21), ==, -1);
    g_assert_cmpint(xgrid_present_set_crop(96, 96, 72, 72), ==, 0);
    g_assert_cmpint(xgrid_present_set_crop(97, 0, 0, 0), ==, -1);

    g_assert_cmpint(
        xgrid_present_set_preset("crt/crt-guest-advanced.slangp"), ==, 0);
    g_assert_cmpint(
        xgrid_present_set_preset_params("shadowMask=1.5;maskDark=0.5"), ==, 0);
    g_assert_true(xgrid_present_preset(preset, sizeof(preset)));
    g_assert_cmpstr(preset, ==, "crt/crt-guest-advanced.slangp");
    g_assert_true(xgrid_present_preset_params(params, sizeof(params)));
    g_assert_cmpstr(params, ==, "shadowMask=1.5;maskDark=0.5");
    memset(oversized, 'a', XGRID_PRESET_PATH_MAX);
    oversized[XGRID_PRESET_PATH_MAX] = '\0';
    g_assert_cmpint(xgrid_present_set_preset(oversized), ==, -1);
    g_assert_cmpint(xgrid_present_set_preset(NULL), ==, 0);
    g_assert_true(xgrid_present_preset(preset, sizeof(preset)));
    g_assert_cmpstr(preset, ==, "");
    g_assert_cmpint(xgrid_present_set_preset_params(NULL), ==, 0);
    g_assert_true(xgrid_present_preset_params(params, sizeof(params)));
    g_assert_cmpstr(params, ==, "");

    xgrid_present_overlay_options(&options);
    g_assert_cmpint(options.position, ==, 3);
    g_assert_cmpint(options.scale, ==, 4);
    g_assert_cmpint(options.opacity, ==, 90);
    g_assert_cmpint(options.detail, ==, 0);
    g_assert_cmpint(options.interval_ms, ==, 1000);
    g_assert_cmpint(options.margin, ==, 0);

    g_assert_true(xgrid_setting_set(XGRID_SETTING_PRESENT_GAMMA, 220,
                                    XGRID_SETTING_COMMAND));
    xgrid_present_color(&brightness, &contrast, &saturation, &gamma);
    g_assert_cmpint(gamma, ==, 220);
    g_assert_cmpint(brightness, ==, 20);
    xgrid_setting_reset();
}

static void test_stats_counter_saturation(void)
{
    g_assert_cmpuint(xgrid_stats_saturate_u32(0), ==, 0);
    g_assert_cmpuint(xgrid_stats_saturate_u32(42), ==, 42);
    g_assert_cmpuint(xgrid_stats_saturate_u32(UINT32_MAX), ==, UINT32_MAX);
    g_assert_cmpuint(xgrid_stats_saturate_u32((uint64_t)UINT32_MAX + 1),
                     ==, UINT32_MAX);
    g_assert_cmpuint(xgrid_stats_saturate_u32(UINT64_MAX), ==, UINT32_MAX);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    xgrid_command_init();
    xgrid_command_set_main_thread();
    g_assert_true(xgrid_command_register_on_thread(
        TEST_COMMAND_ID, "TEST", 1, 1, XGRID_THREAD_MAIN, test_handler));
    /* A duplicate id is refused instead of replacing the handler. */
    g_assert_false(xgrid_command_register(TEST_COMMAND_ID, "TEST", 0, 0,
                                          test_handler));
    g_assert_true(xgrid_command_on_main_thread());

    g_test_add_func("/xgrid/command/ping", test_ping);
    g_test_add_func("/xgrid/command/unknown", test_unknown_command);
    g_test_add_func("/xgrid/command/version", test_bad_version);
    g_test_add_func("/xgrid/command/argc", test_argument_count);
    g_test_add_func("/xgrid/command/run", test_runs_the_handler);
    g_test_add_func("/xgrid/command/null", test_rejects_null_input);
    g_test_add_func("/xgrid/command/registries",
                    test_registries_are_independent);
    g_test_add_func("/xgrid/command/frame-limit",
                    test_frame_limit_resolution);
    g_test_add_func("/xgrid/command/stats-saturation",
                    test_stats_counter_saturation);
    g_test_add_func("/xgrid/command/settings-revision",
                    test_settings_revision);
    g_test_add_func("/xgrid/command/presentation-snapshot",
                    test_presentation_snapshot);

    return g_test_run();
}
