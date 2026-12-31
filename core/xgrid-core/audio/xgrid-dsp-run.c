/*
 * Bounded per-frame execution of an MCPX APU DSP core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-dsp-run.h"

bool xgrid_dsp_run_budgeted(const XGridDspRunOps *ops, void *opaque,
                            uint32_t budget, bool realtime)
{
    if (!realtime) {
        ops->run_chunk(opaque);
        return ops->is_halted(opaque);
    }

    while (!ops->is_halted(opaque)) {
        uint32_t before = ops->cycles_run(opaque);
        if (before >= budget) {
            return false;
        }

        ops->run_chunk(opaque);
        if (ops->cycles_run(opaque) <= before) {
            /* The backend made no cycle progress; do not spin on it. */
            return ops->is_halted(opaque);
        }
    }

    return true;
}
