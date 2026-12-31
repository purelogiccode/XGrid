/*
 * XGrid bounded DSP frame-run tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/audio/xgrid-dsp-run.h"

typedef struct FakeDsp {
    unsigned int chunks;
    uint32_t cycles;
    uint32_t cycles_per_chunk;
    uint32_t halt_at_cycle;
    bool initially_halted;
    bool stuck;
} FakeDsp;

static void fake_run_chunk(void *opaque)
{
    FakeDsp *dsp = opaque;

    dsp->chunks++;
    if (!dsp->stuck) {
        dsp->cycles += dsp->cycles_per_chunk;
    }
}

static bool fake_is_halted(void *opaque)
{
    FakeDsp *dsp = opaque;

    return dsp->initially_halted ||
           (dsp->halt_at_cycle != 0 && dsp->cycles >= dsp->halt_at_cycle);
}

static uint32_t fake_cycles_run(void *opaque)
{
    return ((FakeDsp *)opaque)->cycles;
}

static const XGridDspRunOps fake_ops = {
    .run_chunk = fake_run_chunk,
    .is_halted = fake_is_halted,
    .cycles_run = fake_cycles_run,
};

static void test_runs_until_halted(void)
{
    FakeDsp dsp = {
        .cycles_per_chunk = 100,
        .halt_at_cycle = 350,
    };

    g_assert_true(xgrid_dsp_run_budgeted(&fake_ops, &dsp, 1000, true));
    g_assert_cmpuint(dsp.chunks, ==, 4);
    g_assert_cmpuint(dsp.cycles, ==, 400);
}

static void test_stops_at_budget(void)
{
    FakeDsp dsp = {
        .cycles_per_chunk = 300,
    };

    g_assert_false(xgrid_dsp_run_budgeted(&fake_ops, &dsp, 1000, true));
    g_assert_cmpuint(dsp.chunks, ==, 4);
    g_assert_cmpuint(dsp.cycles, ==, 1200);
}

static void test_already_halted_runs_nothing(void)
{
    FakeDsp dsp = {
        .cycles_per_chunk = 100,
        .initially_halted = true,
    };

    g_assert_true(xgrid_dsp_run_budgeted(&fake_ops, &dsp, 1000, true));
    g_assert_cmpuint(dsp.chunks, ==, 0);
}

static void test_non_realtime_runs_one_chunk(void)
{
    FakeDsp dsp = {
        .cycles_per_chunk = 100,
    };

    g_assert_false(xgrid_dsp_run_budgeted(&fake_ops, &dsp, 1000, false));
    g_assert_cmpuint(dsp.chunks, ==, 1);
    g_assert_cmpuint(dsp.cycles, ==, 100);
}

static void test_stuck_core_stops_after_one_chunk(void)
{
    FakeDsp dsp = {
        .cycles_per_chunk = 100,
        .stuck = true,
    };

    g_assert_false(xgrid_dsp_run_budgeted(&fake_ops, &dsp, 1000, true));
    g_assert_cmpuint(dsp.chunks, ==, 1);
    g_assert_cmpuint(dsp.cycles, ==, 0);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/dsp-run/halt", test_runs_until_halted);
    g_test_add_func("/xgrid/dsp-run/budget", test_stops_at_budget);
    g_test_add_func("/xgrid/dsp-run/already-halted",
                    test_already_halted_runs_nothing);
    g_test_add_func("/xgrid/dsp-run/non-realtime",
                    test_non_realtime_runs_one_chunk);
    g_test_add_func("/xgrid/dsp-run/stuck",
                    test_stuck_core_stops_after_one_chunk);
    return g_test_run();
}
