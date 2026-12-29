/*
 * XGrid guest video timing tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-video-timing.h"

static void test_vertical_total(void)
{
    /* NTSC 525-line frame: CR6=0x0B, CR7=0x3E. */
    g_assert_cmpuint(xgrid_video_timing_vertical_total(0x0b, 0x3e), ==, 525);
    /* PAL50 625-line frame: CR6=0x6F, CR7=0xF0. */
    g_assert_cmpuint(xgrid_video_timing_vertical_total(0x6f, 0xf0), ==, 625);
    /* Reset state: CR6=0, CR7=0 -> two lines. */
    g_assert_cmpuint(xgrid_video_timing_vertical_total(0, 0), ==, 2);
}

static void test_refresh_interval(void)
{
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(525), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(625), ==,
                     XGRID_VIDEO_TIMING_50HZ_NS);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(750), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(1125), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(2), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS);
}

static void test_refresh_hint(void)
{
    g_assert_cmpuint(xgrid_video_timing_refresh_hint_hz(), ==, 0);

    /* A 120 Hz hint doubles the vblank pace, and a 50 Hz mode scales too. */
    xgrid_video_timing_set_refresh_hint_hz(120);
    g_assert_cmpuint(xgrid_video_timing_refresh_hint_hz(), ==, 120);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(525), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS * 60u / 120u);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(625), ==,
                     XGRID_VIDEO_TIMING_50HZ_NS * 60u / 120u);

    /* Any rate in range is honoured rather than rounded to 60 Hz steps. */
    xgrid_video_timing_set_refresh_hint_hz(144);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(525), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS * 60u / 144u);

    /* The boundaries are accepted. */
    xgrid_video_timing_set_refresh_hint_hz(XGRID_VIDEO_TIMING_HINT_MIN_HZ);
    g_assert_cmpuint(xgrid_video_timing_refresh_hint_hz(), ==,
                     XGRID_VIDEO_TIMING_HINT_MIN_HZ);
    xgrid_video_timing_set_refresh_hint_hz(XGRID_VIDEO_TIMING_HINT_MAX_HZ);
    g_assert_cmpuint(xgrid_video_timing_refresh_hint_hz(), ==,
                     XGRID_VIDEO_TIMING_HINT_MAX_HZ);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(525), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS * 60u /
                         XGRID_VIDEO_TIMING_HINT_MAX_HZ);

    /* Out-of-range values clear the hint and leave the base interval. */
    xgrid_video_timing_set_refresh_hint_hz(10);
    g_assert_cmpuint(xgrid_video_timing_refresh_hint_hz(), ==, 0);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(525), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS);
    xgrid_video_timing_set_refresh_hint_hz(500);
    g_assert_cmpuint(xgrid_video_timing_refresh_hint_hz(), ==, 0);

    xgrid_video_timing_set_refresh_hint_hz(120);
    xgrid_video_timing_set_refresh_hint_hz(0);
    g_assert_cmpuint(xgrid_video_timing_refresh_interval_ns(525), ==,
                     XGRID_VIDEO_TIMING_60HZ_NS);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/video-timing/vertical-total", test_vertical_total);
    g_test_add_func("/xgrid/video-timing/refresh-interval",
                    test_refresh_interval);
    g_test_add_func("/xgrid/video-timing/refresh-hint", test_refresh_hint);
    return g_test_run();
}
