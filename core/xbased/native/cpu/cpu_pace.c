/*
 * xbased native core - guest CPU clock pacing.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#include "native/cpu/cpu_pace.h"

#include <string.h>

#define NC_PACE_PS_733 1977u

static int g_pace_mhz;

void nc_cpu_pace_set_mhz(unsigned mhz)
{
    if (mhz != 733u && mhz != 1400u) {
        mhz = 0u;
    }
    __atomic_store_n(&g_pace_mhz, (int)mhz, __ATOMIC_RELEASE);
}

unsigned nc_cpu_pace_mhz(void)
{
    return (unsigned)__atomic_load_n(&g_pace_mhz, __ATOMIC_ACQUIRE);
}

unsigned nc_cpu_pace_ps_per_insn(unsigned mhz)
{
    if (mhz != 733u && mhz != 1400u) {
        return 0u;
    }
    return (unsigned)(((uint64_t)NC_PACE_PS_733 * 733u) / mhz);
}

void nc_cpu_pace_reset(NcCpuPace *pace, unsigned mhz)
{
    if (pace == NULL) {
        return;
    }
    memset(pace, 0, sizeof(*pace));
    pace->mhz = (mhz == 733u || mhz == 1400u) ? mhz : 0u;
}

uint64_t nc_cpu_pace_refill(NcCpuPace *pace, uint32_t insns, uint64_t now_ns)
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
    const uint64_t ps = (uint64_t)nc_cpu_pace_ps_per_insn(pace->mhz) * insns + pace->frac_ps;
    pace->frac_ps = (uint32_t)(ps % 1000u);
    pace->due_ns += ps / 1000u;
    if (now_ns < pace->due_ns) {
        return pace->due_ns;
    }
    if (now_ns - pace->due_ns > NC_CPU_PACE_MAX_LAG_NS) {
        pace->due_ns = now_ns;
    }
    return 0;
}
