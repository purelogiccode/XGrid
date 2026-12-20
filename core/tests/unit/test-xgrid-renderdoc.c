/*
 * XGrid RenderDoc frame-capture policy tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/diagnostics/xgrid-renderdoc.h"

static void test_defaults_and_environment(void)
{
    XGridRenderDocConfig config;
    XGridRenderDocState state;

    g_unsetenv(XGRID_RENDERDOC_FRAMES_ENV);
    g_unsetenv(XGRID_RENDERDOC_DELAY_ENV);

    g_assert_true(xgrid_renderdoc_config_load(&config));
    g_assert_cmpint(config.frames, ==, 0);
    g_assert_cmpint(config.delay_frames, ==, 0);
    g_assert_false(xgrid_renderdoc_config_enabled(&config));
    xgrid_renderdoc_state_reset(&state, &config);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);

    g_setenv(XGRID_RENDERDOC_FRAMES_ENV, "3", TRUE);
    g_setenv(XGRID_RENDERDOC_DELAY_ENV, "5", TRUE);
    g_assert_true(xgrid_renderdoc_config_load(&config));
    g_assert_cmpint(config.frames, ==, 3);
    g_assert_cmpint(config.delay_frames, ==, 5);
    g_assert_true(xgrid_renderdoc_config_enabled(&config));

    /* Out-of-range and malformed values leave the field off. */
    g_assert_false(xgrid_renderdoc_config_parse("301", "0", &config));
    g_assert_cmpint(config.frames, ==, 0);
    g_assert_false(xgrid_renderdoc_config_parse("1", "-1", &config));
    g_assert_cmpint(config.frames, ==, 1);
    g_assert_cmpint(config.delay_frames, ==, 0);
    g_assert_false(xgrid_renderdoc_config_parse("nope", "x", &config));
    g_assert_cmpint(config.frames, ==, 0);
    g_assert_cmpint(config.delay_frames, ==, 0);
    g_assert_true(xgrid_renderdoc_config_parse("300", "1000000", &config));
    g_assert_cmpint(config.frames, ==, XGRID_RENDERDOC_MAX_FRAMES);
    g_assert_cmpint(config.delay_frames, ==, XGRID_RENDERDOC_MAX_DELAY_FRAMES);

    g_unsetenv(XGRID_RENDERDOC_FRAMES_ENV);
    g_unsetenv(XGRID_RENDERDOC_DELAY_ENV);
}

static void test_capture_schedule(void)
{
    XGridRenderDocConfig config = {
        .frames = 2,
        .delay_frames = 2,
    };
    XGridRenderDocState state;

    xgrid_renderdoc_state_reset(&state, &config);

    /* RenderDoc not attached: nothing runs and the delay does not advance. */
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, false, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    g_assert_cmpint(state.delay_remaining, ==, 2);

    /* Two guest-frame boundaries pass before the request starts. */
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_START);
    g_assert_true(state.capturing);

    /* First boundary inside the capture counts down; second ends it. */
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, true), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    g_assert_true(state.capturing);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, true), ==,
                    XGRID_RENDERDOC_ACTION_END);
    g_assert_false(state.capturing);
    g_assert_true(state.finished);

    /* One request per opt-in: later boundaries do nothing. */
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
}

static void test_single_frame_and_external_capture(void)
{
    XGridRenderDocState state;

    xgrid_renderdoc_state_arm(&state, 1, 0);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_START);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, true), ==,
                    XGRID_RENDERDOC_ACTION_END);

    /* An external RenderDoc capture is never ended or restarted over. */
    xgrid_renderdoc_state_arm(&state, 1, 0);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, true), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    g_assert_false(state.capturing);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_START);

    /* If RenderDoc ends our capture, the schedule finishes quietly. */
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    g_assert_true(state.finished);

    /* Disabled and clamped programmatic requests. */
    xgrid_renderdoc_state_arm(&state, 0, 0);
    g_assert_cmpint(xgrid_renderdoc_frame_boundary(&state, true, false), ==,
                    XGRID_RENDERDOC_ACTION_NONE);
    xgrid_renderdoc_state_arm(&state, 1000, 0);
    g_assert_cmpint(state.capture_remaining, ==, XGRID_RENDERDOC_MAX_FRAMES);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/renderdoc/defaults-and-environment",
                    test_defaults_and_environment);
    g_test_add_func("/xgrid/renderdoc/capture-schedule", test_capture_schedule);
    g_test_add_func("/xgrid/renderdoc/single-frame-and-external",
                    test_single_frame_and_external_capture);
    return g_test_run();
}
