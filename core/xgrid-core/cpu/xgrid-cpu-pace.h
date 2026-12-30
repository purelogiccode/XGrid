/*
 * XGrid CPU clock pacing.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Optional launch-time cap on guest instruction issue. The timing model caps
 * instruction throughput at the selected console clock (733 MHz stock or 1.4
 * GHz modded) using a fixed average of 1.45 Pentium III cycles per guest
 * instruction (1977 ps at 733 MHz). Guest timers, the TSC and the rest of the
 * console keep their real-time pace.
 */
#ifndef XGRID_CPU_PACE_H
#define XGRID_CPU_PACE_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_CPU_PACE_BUDGET 4096u
#define XGRID_CPU_PACE_MAX_LAG_NS 2000000ull

typedef struct XGridCpuPace {
    unsigned mhz;       /* 0 off, 733 stock, 1400 boost */
    bool started;
    uint64_t due_ns;
    uint32_t frac_ps;
} XGridCpuPace;

/* Picoseconds per guest instruction for a cap, or 0 when disabled. */
unsigned xgrid_cpu_pace_ps_per_insn(unsigned mhz);

/* Resets one pacing state for a run. */
void xgrid_cpu_pace_reset(XGridCpuPace *pace, unsigned mhz);

/* Accounts instructions executed since the previous call. Returns the
 * absolute monotonic nanosecond deadline to wait for, or 0 when the host may
 * continue immediately. */
uint64_t xgrid_cpu_pace_refill(XGridCpuPace *pace, uint32_t insns,
                               uint64_t now_ns);

/* TCG integration: configured once from the launch configuration before the
 * vCPU starts (0 off, 733 stock, 1400 boost). */
extern bool xgrid_cpu_pace_on;
void xgrid_cpu_pace_configure(unsigned mhz);
uint64_t xgrid_cpu_pace_tcg_refill(uint32_t insns, uint64_t now_ns);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CPU_PACE_H */
