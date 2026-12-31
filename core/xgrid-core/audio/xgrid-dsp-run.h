/*
 * Bounded per-frame execution of an MCPX APU DSP core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_DSP_RUN_H
#define XGRID_DSP_RUN_H

#include <stdbool.h>
#include <stdint.h>

/** DSP execution hooks for one frame run. */
typedef struct XGridDspRunOps {
    /** Runs one chunk of instructions. */
    void (*run_chunk)(void *opaque);
    /** Reports whether the core wrote the frame-complete halt. */
    bool (*is_halted)(void *opaque);
    /** Returns the cycles retired since the frame started. */
    uint32_t (*cycles_run)(void *opaque);
} XGridDspRunOps;

/**
 * Runs a DSP core until it halts or exhausts its per-frame cycle budget.
 *
 * When @p realtime is false, runs exactly one chunk, matching the historical
 * sub-realtime path. In realtime mode, a core that never signals the
 * frame-complete halt stops at @p budget (or when a chunk makes no cycle
 * progress) rather than holding the APU lock indefinitely.
 *
 * @return true when the core halted, false when the caller stopped it.
 */
bool xgrid_dsp_run_budgeted(const XGridDspRunOps *ops, void *opaque,
                            uint32_t budget, bool realtime);

#endif /* XGRID_DSP_RUN_H */
