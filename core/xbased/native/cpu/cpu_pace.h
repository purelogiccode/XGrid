/*
 * xbased native core - guest CPU clock pacing.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 *
 * Optional launch-time cap on guest instruction issue. The timing model caps
 * instruction throughput at the selected console clock (733 MHz stock or 1.4
 * GHz modded) using a fixed average of 1.45 Pentium III cycles per guest
 * instruction (1977 ps at 733 MHz). Timers, the guest TSC and the rest of the
 * console keep their real-time pace.
 */
#ifndef NATIVE_CPU_CPU_PACE_H
#define NATIVE_CPU_CPU_PACE_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define NC_CPU_PACE_BUDGET 4096u
#define NC_CPU_PACE_MAX_LAG_NS 2000000ull

typedef struct NcCpuPace {
    unsigned mhz;       /* 0 off, 733 stock, 1400 modded */
    bool started;
    uint64_t due_ns;
    uint32_t frac_ps;
} NcCpuPace;

/* Selects the launch-time cap: 0 off, 733 stock, 1400 boost; other values are
 * treated as off. */
void nc_cpu_pace_set_mhz(unsigned mhz);
unsigned nc_cpu_pace_mhz(void);

/* Picoseconds per guest instruction for a cap, or 0 when disabled. */
unsigned nc_cpu_pace_ps_per_insn(unsigned mhz);

/* Resets one backend's pacing state for a run. */
void nc_cpu_pace_reset(NcCpuPace *pace, unsigned mhz);

/* Accounts instructions executed since the previous call. Returns the
 * absolute monotonic nanosecond deadline to wait for, or 0 when the host is
 * allowed to continue immediately. */
uint64_t nc_cpu_pace_refill(NcCpuPace *pace, uint32_t insns, uint64_t now_ns);

#ifdef __cplusplus
}
#endif

#endif /* NATIVE_CPU_CPU_PACE_H */
