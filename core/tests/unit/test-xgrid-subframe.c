/*
 * XGrid subframe scheduling tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-subframe.h"
#include "../../xgrid-core/display/xgrid-video-timing.h"

static void test_preset_detection(void)
{
    g_assert_false(xgrid_present_preset_is_beam(NULL));
    g_assert_false(xgrid_present_preset_is_beam(""));
    g_assert_false(xgrid_present_preset_is_beam("crt/crt-lottes.slangp"));
    g_assert_false(
        xgrid_present_preset_is_beam("crt-beam-simulator.slangp.bak"));
    g_assert_false(
        xgrid_present_preset_is_beam("my-crt-beam-simulator.slangp"));
    g_assert_true(
        xgrid_present_preset_is_beam("subframe-bfi/crt-beam-simulator.slangp"));
    g_assert_true(xgrid_present_preset_is_beam(
        "C:\\shaders\\subframe-bfi\\CRT-Beam-Simulator.slangp"));
    g_assert_true(xgrid_present_preset_is_beam(
        "/home/user/shaders/crt-beam-simulator.slangp"));
}

static void test_subframe_count(void)
{
    g_assert_cmpint(
        xgrid_present_subframe_count(120.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        2);
    g_assert_cmpint(
        xgrid_present_subframe_count(180.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        3);
    g_assert_cmpint(
        xgrid_present_subframe_count(240.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        4);
    g_assert_cmpint(
        xgrid_present_subframe_count(480.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        8);
    g_assert_cmpint(
        xgrid_present_subframe_count(100.0, XGRID_VIDEO_TIMING_50HZ_NS, 1), ==,
        2);
    g_assert_cmpint(
        xgrid_present_subframe_count(200.0, XGRID_VIDEO_TIMING_50HZ_NS, 1), ==,
        4);

    /* Not a whole refresh multiple, no display, or fast-forward. */
    g_assert_cmpint(
        xgrid_present_subframe_count(60.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        0);
    g_assert_cmpint(
        xgrid_present_subframe_count(144.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        0);
    g_assert_cmpint(
        xgrid_present_subframe_count(120.0, XGRID_VIDEO_TIMING_50HZ_NS, 1), ==,
        0);
    g_assert_cmpint(
        xgrid_present_subframe_count(0.0, XGRID_VIDEO_TIMING_60HZ_NS, 1), ==,
        0);
    g_assert_cmpint(xgrid_present_subframe_count(240.0, 0, 1), ==, 0);
    g_assert_cmpint(
        xgrid_present_subframe_count(240.0, XGRID_VIDEO_TIMING_60HZ_NS, 4), ==,
        0);

    g_assert_cmpuint(xgrid_present_refresh_interval_ns(240.0), ==, 4166667u);
    g_assert_cmpuint(xgrid_present_refresh_interval_ns(0.0), ==, 0u);
}

static void test_scheduler_cycle_and_rescan(void)
{
    XGridSubframeState state = { 0 };
    const int64_t interval = 100000000LL;
    const int64_t refresh = interval / 4;
    int subframe = 0;
    int total = 0;

    xgrid_subframe_configure(&state, 4, (uint64_t)interval);
    g_assert_true(xgrid_subframe_active(&state));

    g_assert_cmpint(xgrid_subframe_next(&state, false, 0, &subframe, &total),
                    ==, XGRID_SUBFRAME_HOLD);
    g_assert_cmpint(total, ==, 4);

    g_assert_cmpint(xgrid_subframe_next(&state, true, 0, &subframe, &total), ==,
                    XGRID_SUBFRAME_NEW_FRAME);
    g_assert_cmpint(subframe, ==, 1);
    xgrid_subframe_advance(&state, XGRID_SUBFRAME_NEW_FRAME, 0);

    for (int i = 2; i <= 4; i++) {
        int64_t now = refresh * (i - 1);
        g_assert_cmpint(
            xgrid_subframe_next(&state, false, now, &subframe, &total), ==,
            XGRID_SUBFRAME_NEXT);
        g_assert_cmpint(subframe, ==, i);
        xgrid_subframe_advance(&state, XGRID_SUBFRAME_NEXT, now);
    }

    /* The cycle holds until the console's next vblank rescans it. */
    g_assert_cmpint(
        xgrid_subframe_next(&state, false, interval - 1, &subframe, &total), ==,
        XGRID_SUBFRAME_HOLD);
    g_assert_cmpint(
        xgrid_subframe_next(&state, false, interval, &subframe, &total), ==,
        XGRID_SUBFRAME_RESCAN);
    g_assert_cmpint(subframe, ==, 1);
    xgrid_subframe_advance(&state, XGRID_SUBFRAME_RESCAN, interval);
    g_assert_cmpint(state.current_subframe, ==, 1);
    g_assert_cmpint(state.scan_at_ns, ==, interval);

    int64_t next_refresh = interval + refresh;
    g_assert_cmpint(
        xgrid_subframe_next(&state, false, next_refresh, &subframe, &total), ==,
        XGRID_SUBFRAME_NEXT);
    g_assert_cmpint(subframe, ==, 2);
}

static void test_scheduler_new_frame_and_configure(void)
{
    XGridSubframeState state = { 0 };
    const int64_t interval = 100000000LL;
    int subframe = 0;
    int total = 0;

    xgrid_subframe_configure(&state, 3, (uint64_t)interval);
    xgrid_subframe_advance(&state, XGRID_SUBFRAME_NEW_FRAME, 0);
    xgrid_subframe_advance(&state, XGRID_SUBFRAME_NEXT, 10000000);
    g_assert_cmpint(state.current_subframe, ==, 2);

    /* A new guest frame restarts subframe 1 and its scan clock. */
    g_assert_cmpint(
        xgrid_subframe_next(&state, true, 30000000, &subframe, &total), ==,
        XGRID_SUBFRAME_NEW_FRAME);
    g_assert_cmpint(subframe, ==, 1);
    g_assert_cmpint(total, ==, 3);
    xgrid_subframe_advance(&state, XGRID_SUBFRAME_NEW_FRAME, 30000000);
    g_assert_cmpint(state.current_subframe, ==, 1);
    g_assert_cmpint(state.scan_at_ns, ==, 30000000);

    /* Disabling subframes holds and clears state only on re-enable. */
    xgrid_subframe_configure(&state, 1, (uint64_t)interval);
    g_assert_false(xgrid_subframe_active(&state));
    g_assert_cmpint(
        xgrid_subframe_next(&state, true, 40000000, &subframe, &total), ==,
        XGRID_SUBFRAME_HOLD);

    xgrid_subframe_configure(&state, 2, (uint64_t)interval);
    g_assert_true(xgrid_subframe_active(&state));
    g_assert_false(state.has_frame);
    g_assert_cmpint(
        xgrid_subframe_next(&state, false, 50000000, &subframe, &total), ==,
        XGRID_SUBFRAME_HOLD);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/subframe/preset-detection", test_preset_detection);
    g_test_add_func("/xgrid/subframe/count", test_subframe_count);
    g_test_add_func("/xgrid/subframe/scheduler-cycle-rescan",
                    test_scheduler_cycle_and_rescan);
    g_test_add_func("/xgrid/subframe/scheduler-new-frame",
                    test_scheduler_new_frame_and_configure);
    return g_test_run();
}
