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

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/video-timing/vertical-total", test_vertical_total);
    g_test_add_func("/xgrid/video-timing/refresh-interval",
                    test_refresh_interval);
    return g_test_run();
}
