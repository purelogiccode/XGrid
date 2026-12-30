/*
 * XGrid input delivery latency window tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/input/xgrid-input-latency.h"

static void test_latency_window_percentiles(void)
{
    XGridInputLatencyWindow window = { 0 };
    XGridInputLatencyStats stats;

    g_assert_false(xgrid_input_latency_add(&window, 0, 1000000));
    g_assert_false(xgrid_input_latency_add(&window, 2000, 1000));
    g_assert_false(xgrid_input_latency_add(
        &window, 1000,
        1000 + (uint64_t)XGRID_INPUT_LATENCY_MAX_US * 1000ull + 1));
    xgrid_input_latency_snapshot(&window, &stats);
    g_assert_cmpuint(stats.samples, ==, 0);

    /* Samples 1..100 ms: p50 is 50 ms, p95 is 95 ms, p99 is 99 ms. */
    for (uint32_t index = 1; index <= 100; index++) {
        g_assert_true(xgrid_input_latency_add(
            &window, 1000000000ull,
            1000000000ull + (uint64_t)index * 1000000ull));
    }

    xgrid_input_latency_snapshot(&window, &stats);
    g_assert_cmpuint(stats.samples, ==, 100);
    g_assert_cmpuint(stats.p50_us, ==, 50000);
    g_assert_cmpuint(stats.p95_us, ==, 95000);
    g_assert_cmpuint(stats.p99_us, ==, 99000);
    g_assert_cmpuint(stats.max_us, ==, 100000);
    g_assert_cmpuint(stats.last_us, ==, 100000);

    /* The window keeps the latest capacity samples when it wraps. */
    XGridInputLatencyWindow wrapped = { 0 };
    for (uint32_t index = 0; index < XGRID_INPUT_LATENCY_CAPACITY + 50u;
         index++) {
        uint64_t publish = 1000000000ull;
        uint64_t now = publish + (uint64_t)index * 1000ull;
        g_assert_true(xgrid_input_latency_add(&wrapped, publish, now));
    }
    xgrid_input_latency_snapshot(&wrapped, &stats);
    g_assert_cmpuint(stats.samples, ==, XGRID_INPUT_LATENCY_CAPACITY);
    g_assert_cmpuint(stats.max_us, ==, XGRID_INPUT_LATENCY_CAPACITY + 49u);
}

static void test_host_clock_advances(void)
{
    uint64_t first = xgrid_input_host_ns();
    uint64_t second = xgrid_input_host_ns();

    g_assert_cmpuint(second, >=, first);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/input-latency/window",
                    test_latency_window_percentiles);
    g_test_add_func("/xgrid/input-latency/clock", test_host_clock_advances);
    return g_test_run();
}
