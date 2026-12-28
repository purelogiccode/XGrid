/*
 * XGrid stats overlay data and formatting tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <string.h>

#include "../../xgrid-core/diagnostics/xgrid-stats-overlay.h"

static void test_cadence_percentiles(void)
{
    XGridStatsCadence cadence = { 0 };
    XGridStatsCadenceSnapshot snapshot;
    int64_t now = 1000000;
    const uint32_t intervals_us[] = { 16000, 16000, 16000, 40000 };

    g_assert_false(xgrid_stats_cadence_add(&cadence, now));
    for (size_t i = 0; i < G_N_ELEMENTS(intervals_us); i++) {
        now += intervals_us[i];
        g_assert_true(xgrid_stats_cadence_add(&cadence, now));
    }

    g_assert_true(
        xgrid_stats_cadence_snapshot(&cadence, 1000.0 / 60.0, &snapshot));
    g_assert_cmpuint(snapshot.samples, ==, 4);
    g_assert_cmpfloat_with_epsilon(snapshot.mean_ms, 22.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(snapshot.p50_ms, 16.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(snapshot.p95_ms, 16.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(snapshot.p99_ms, 16.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(snapshot.max_ms, 40.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(snapshot.hertz, 1000.0 / 22.0, 0.0001);
    g_assert_cmpuint(snapshot.dropped, ==, 1);

    /* A pause or debugger stop discards the rolling cadence window. */
    g_assert_false(xgrid_stats_cadence_add(&cadence, now + 2000000));
    g_assert_false(
        xgrid_stats_cadence_snapshot(&cadence, 1000.0 / 60.0, &snapshot));
    g_assert_cmpuint(snapshot.samples, ==, 0);
}

static void test_cadence_accepts_zero_baseline(void)
{
    XGridStatsCadence cadence = { 0 };
    XGridStatsCadenceSnapshot snapshot;

    g_assert_false(xgrid_stats_cadence_add(&cadence, 0));
    g_assert_true(xgrid_stats_cadence_add(&cadence, 16000));
    g_assert_true(xgrid_stats_cadence_add(&cadence, 32000));
    g_assert_true(xgrid_stats_cadence_snapshot(&cadence, 0.0, &snapshot));
    g_assert_cmpuint(snapshot.samples, ==, 2);
    g_assert_cmpfloat_with_epsilon(snapshot.mean_ms, 16.0, 0.0001);
}

static void test_cadence_ring_and_copy(void)
{
    XGridStatsCadence cadence = { 0 };
    double samples[XGRID_STATS_CADENCE_CAPACITY];
    double newest[5];
    int64_t now = 1000000;
    uint32_t count;

    g_assert_false(xgrid_stats_cadence_add(&cadence, now));
    for (uint32_t i = 0; i < 350; i++) {
        now += (int64_t)(i + 1) * 100;
        g_assert_true(xgrid_stats_cadence_add(&cadence, now));
    }

    count = xgrid_stats_cadence_copy(&cadence, samples,
                                     XGRID_STATS_CADENCE_CAPACITY);
    g_assert_cmpuint(count, ==, XGRID_STATS_CADENCE_CAPACITY);
    /* The ring keeps the newest 300 intervals: 5.1 ms through 35.0 ms. */
    g_assert_cmpfloat_with_epsilon(samples[0], 5.1, 0.0001);
    g_assert_cmpfloat_with_epsilon(samples[count - 1], 35.0, 0.0001);
    g_assert_cmpfloat(samples[0], <, samples[count - 1]);

    count = xgrid_stats_cadence_copy(&cadence, newest, 5);
    g_assert_cmpuint(count, ==, 5);
    g_assert_cmpfloat_with_epsilon(newest[0], 34.6, 0.0001);
    g_assert_cmpfloat_with_epsilon(newest[4], 35.0, 0.0001);
}

static void test_target_fps(void)
{
    XGridCoreStatsEx stats;

    memset(&stats, 0, sizeof(stats));
    stats.display_hz = 60;
    g_assert_cmpfloat_with_epsilon(xgrid_stats_overlay_target_fps(&stats, 1),
                                   60.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(xgrid_stats_overlay_target_fps(&stats, 4),
                                   240.0, 0.0001);

    stats.effective_frame_rate_limit = 30;
    g_assert_cmpfloat_with_epsilon(xgrid_stats_overlay_target_fps(&stats, 4),
                                   120.0, 0.0001);

    memset(&stats, 0, sizeof(stats));
    stats.frame_rate = 50;
    g_assert_cmpfloat_with_epsilon(xgrid_stats_overlay_target_fps(&stats, 1),
                                   50.0, 0.0001);

    g_assert_cmpfloat_with_epsilon(xgrid_stats_overlay_target_fps(NULL, 1),
                                   60.0, 0.0001);
    g_assert_cmpfloat_with_epsilon(xgrid_stats_overlay_target_fps(NULL, 8),
                                   480.0, 0.0001);
}

static void test_format(void)
{
    XGridCoreStatsEx stats;
    XGridStatsCadenceSnapshot cadence;
    XGridStatsOverlayView view;
    char text[XGRID_STATS_OVERLAY_TEXT_MAX];

    memset(&stats, 0, sizeof(stats));
    stats.frame_rate = 60;
    stats.display_hz = 60;
    stats.present_mode = 4;
    stats.hdr_mode = 1;
    stats.present_late_count = 3;
    stats.frame_time_us = 16700;
    stats.audio_mode = 1;
    stats.audio_underruns = 2;
    stats.effective_frame_rate_limit = 60;

    memset(&cadence, 0, sizeof(cadence));
    cadence.samples = 4;
    cadence.p50_ms = 16.0;
    cadence.p95_ms = 16.5;
    cadence.p99_ms = 17.0;
    cadence.max_ms = 40.0;
    cadence.hertz = 60.0;
    cadence.dropped = 1;

    memset(&view, 0, sizeof(view));
    view.stats = &stats;
    view.stats_valid = true;
    view.cadence = &cadence;
    view.cadence_valid = true;
    view.presented_fps = 59.9;
    view.presented_ms = 16.7;
    view.target_fps = 60.0;
    view.host_cpu_percent = 12;
    view.host_valid = true;

    xgrid_stats_overlay_format(text, sizeof(text), &view);
    g_assert_nonnull(strstr(text, "59.9/60.00 fps"));
    g_assert_nonnull(strstr(text, "guest 60"));
    g_assert_nonnull(strstr(text, "display 60Hz vrr+hdr10"));
    g_assert_nonnull(strstr(text, "late 3"));
    g_assert_nonnull(strstr(text, "p50 16.00"));
    g_assert_nonnull(strstr(text, "p95 16.50"));
    g_assert_nonnull(strstr(text, "p99 17.00"));
    g_assert_nonnull(strstr(text, "max 40.00 ms"));
    g_assert_nonnull(strstr(text, "drop  1"));
    g_assert_nonnull(strstr(text, "60.0 Hz"));
    g_assert_nonnull(strstr(text, "guest  16.7 ms"));
    g_assert_nonnull(strstr(text, "present 16.70 ms"));
    g_assert_nonnull(strstr(text, "audio shared"));
    g_assert_nonnull(strstr(text, "2 under"));
    g_assert_nonnull(strstr(text, "host 12%"));

    view.cadence_valid = false;
    xgrid_stats_overlay_format(text, sizeof(text), &view);
    g_assert_nonnull(strstr(text, "collecting frame times..."));

    view.stats_valid = false;
    xgrid_stats_overlay_format(text, sizeof(text), &view);
    g_assert_nonnull(strstr(text, "collecting core statistics..."));
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/stats-overlay/percentiles",
                    test_cadence_percentiles);
    g_test_add_func("/xgrid/stats-overlay/zero-baseline",
                    test_cadence_accepts_zero_baseline);
    g_test_add_func("/xgrid/stats-overlay/ring", test_cadence_ring_and_copy);
    g_test_add_func("/xgrid/stats-overlay/target", test_target_fps);
    g_test_add_func("/xgrid/stats-overlay/format", test_format);

    return g_test_run();
}
