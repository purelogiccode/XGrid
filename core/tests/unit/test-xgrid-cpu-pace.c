/*
 * XGrid CPU clock pacing tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/cpu/xgrid-cpu-pace.h"

static void test_rates(void)
{
    g_assert_cmpuint(xgrid_cpu_pace_ps_per_insn(0), ==, 0u);
    g_assert_cmpuint(xgrid_cpu_pace_ps_per_insn(1234), ==, 0u);
    g_assert_cmpuint(xgrid_cpu_pace_ps_per_insn(733), ==, 1977u);
    g_assert_cmpuint(xgrid_cpu_pace_ps_per_insn(1400), ==, 1035u);
}

static void test_refill_schedule(void)
{
    XGridCpuPace pace;

    xgrid_cpu_pace_reset(&pace, 733);
    /* The first refill starts the schedule without waiting. */
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 1000000), ==, 0);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 1000000), ==,
                     1008097);
    g_assert_cmpuint(pace.frac_ps, ==, 792);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 1008097), ==,
                     1016195);
    g_assert_cmpuint(pace.frac_ps, ==, 584);

    /* Zero instructions keeps the deadline without advancing it. */
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 0, 1009000), ==, 1016195);

    xgrid_cpu_pace_reset(&pace, 1400);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 0), ==, 0);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 0), ==, 4239);
    g_assert_cmpuint(pace.frac_ps, ==, 360);
}

static void test_lag_and_catchup(void)
{
    XGridCpuPace pace;

    xgrid_cpu_pace_reset(&pace, 733);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 0), ==, 0);
    /* A deadline in the future waits; a small lag is allowed to catch up. */
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 0), ==, 8097);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 8097), ==, 16195);

    /* A long stall drops the excessive debt instead of accumulating it. */
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 10000000), ==, 0);
    g_assert_cmpuint(pace.due_ns, ==, 10000000);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 10000000), ==,
                     10008098);

    xgrid_cpu_pace_reset(&pace, 0);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 4096, 10000000), ==, 0);
}

static void test_configure_updates_global_state(void)
{
    XGridCpuPace pace;

    xgrid_cpu_pace_configure(0);
    g_assert_false(xgrid_cpu_pace_on);
    g_assert_cmpuint(xgrid_cpu_pace_tcg_refill(4096, 0), ==, 0);

    xgrid_cpu_pace_configure(733);
    g_assert_true(xgrid_cpu_pace_on);
    g_assert_cmpuint(xgrid_cpu_pace_tcg_refill(4096, 0), ==, 0);
    g_assert_cmpuint(xgrid_cpu_pace_tcg_refill(4096, 0), ==, 8097);

    xgrid_cpu_pace_configure(1400);
    g_assert_true(xgrid_cpu_pace_on);
    g_assert_cmpuint(xgrid_cpu_pace_tcg_refill(4096, 0), ==, 0);
    g_assert_cmpuint(xgrid_cpu_pace_tcg_refill(4096, 0), ==, 4239);

    xgrid_cpu_pace_configure(1234);
    g_assert_false(xgrid_cpu_pace_on);
    g_assert_cmpuint(xgrid_cpu_pace_tcg_refill(4096, 0), ==, 0);

    /* The pure state is independent of the process-wide TCG state. */
    xgrid_cpu_pace_reset(&pace, 733);
    g_assert_cmpuint(xgrid_cpu_pace_refill(&pace, 1, 0), ==, 0);
    xgrid_cpu_pace_configure(0);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/cpu-pace/rates", test_rates);
    g_test_add_func("/xgrid/cpu-pace/schedule", test_refill_schedule);
    g_test_add_func("/xgrid/cpu-pace/lag", test_lag_and_catchup);
    g_test_add_func("/xgrid/cpu-pace/configure", test_configure_updates_global_state);
    return g_test_run();
}
