/*
 * XGrid CPU clock pacing.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */
#include "xgrid-core/cpu/xgrid-cpu-pace.h"

#include <string.h>

#define XGRID_CPU_PACE_PS_733 1977u

bool xgrid_cpu_pace_on;

static XGridCpuPace g_tcg_pace;

unsigned xgrid_cpu_pace_ps_per_insn(unsigned mhz)
{
    if (mhz != 733u && mhz != 1400u) {
        return 0u;
    }
    return (unsigned)(((uint64_t)XGRID_CPU_PACE_PS_733 * 733u) / mhz);
}

void xgrid_cpu_pace_reset(XGridCpuPace *pace, unsigned mhz)
{
    if (pace == NULL) {
        return;
    }
    memset(pace, 0, sizeof(*pace));
    pace->mhz = (mhz == 733u || mhz == 1400u) ? mhz : 0u;
}

uint64_t xgrid_cpu_pace_refill(XGridCpuPace *pace, uint32_t insns,
                               uint64_t now_ns)
{
    if (pace == NULL || pace->mhz == 0u) {
        return 0;
    }
    if (!pace->started) {
        pace->started = true;
        pace->due_ns = now_ns;
        return 0;
    }
    if (insns == 0) {
        return now_ns < pace->due_ns ? pace->due_ns : 0;
    }
    const uint64_t ps =
        (uint64_t)xgrid_cpu_pace_ps_per_insn(pace->mhz) * insns + pace->frac_ps;
    pace->frac_ps = (uint32_t)(ps % 1000u);
    pace->due_ns += ps / 1000u;
    if (now_ns < pace->due_ns) {
        return pace->due_ns;
    }
    if (now_ns - pace->due_ns > XGRID_CPU_PACE_MAX_LAG_NS) {
        pace->due_ns = now_ns;
    }
    return 0;
}

void xgrid_cpu_pace_configure(unsigned mhz)
{
    if (mhz != 733u && mhz != 1400u) {
        mhz = 0u;
    }
    xgrid_cpu_pace_on = mhz != 0u;
    xgrid_cpu_pace_reset(&g_tcg_pace, mhz);
}

uint64_t xgrid_cpu_pace_tcg_refill(uint32_t insns, uint64_t now_ns)
{
    return xgrid_cpu_pace_refill(&g_tcg_pace, insns, now_ns);
}
