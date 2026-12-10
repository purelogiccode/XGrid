/*
 * QEMU Geforce NV2A profiling helpers
 *
 * Copyright (c) 2020-2024 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include "hw/xbox/nv2a/nv2a_int.h"
#include "qemu/error-report.h"

#define NV2A_COMPILE_BUDGET_US 16000

NV2AStats g_nv2a_stats;

void nv2a_profile_increment(void)
{
    int64_t now = qemu_clock_get_us(QEMU_CLOCK_REALTIME);
    const int64_t fps_update_interval = 250000;
    g_nv2a_stats.last_flip_time = now;

    static int64_t frame_count = 0;
    frame_count++;

    static int64_t ts = 0;
    int64_t delta = now - ts;
    if (delta >= fps_update_interval) {
        g_nv2a_stats.increment_fps = frame_count * 1000000 / delta;
        ts = now;
        frame_count = 0;
    }
}

void nv2a_profile_flip_stall(void)
{
    int64_t now = qemu_clock_get_us(QEMU_CLOCK_REALTIME);
    int64_t render_time_us = now - g_nv2a_stats.last_flip_time;
    int64_t frame_time_us = g_nv2a_stats.last_stall_time > 0
                                ? now - g_nv2a_stats.last_stall_time
                                : 0;

    g_nv2a_stats.last_stall_time = now;
    g_nv2a_stats.frame_working.mspf = (int)(render_time_us / 1000);
    g_nv2a_stats.frame_working.mspf_us = (int)render_time_us;
    g_nv2a_stats.frame_working.frame_us = (int)MAX(0, frame_time_us);
    g_nv2a_stats.frame_history[g_nv2a_stats.frame_ptr] =
        g_nv2a_stats.frame_working;
    g_nv2a_stats.frame_ptr =
        (g_nv2a_stats.frame_ptr + 1) % NV2A_PROF_NUM_FRAMES;
    g_nv2a_stats.frame_count++;
    memset(&g_nv2a_stats.frame_working, 0, sizeof(g_nv2a_stats.frame_working));
}

int64_t nv2a_profile_compile_begin(void)
{
    return qemu_clock_get_us(QEMU_CLOCK_REALTIME);
}

static void nv2a_profile_compile_end(uint32_t *field, int64_t start_us,
                                     const char *kind)
{
    int64_t elapsed = qemu_clock_get_us(QEMU_CLOCK_REALTIME) - start_us;
    uint32_t value = elapsed > 0 ? (uint32_t)MIN(elapsed, UINT32_MAX) : 0;

    qatomic_set(field, value);
    if (value > NV2A_COMPILE_BUDGET_US) {
        warn_report("NV2A: %s compile took %u us", kind, value);
    }
}

void nv2a_profile_shader_compile_end(int64_t start_us)
{
    nv2a_profile_compile_end(&g_nv2a_stats.shader_compile_us, start_us,
                             "shader");
}

void nv2a_profile_pipeline_compile_end(int64_t start_us)
{
    nv2a_profile_compile_end(&g_nv2a_stats.pipeline_compile_us, start_us,
                             "pipeline");
}

const char *nv2a_profile_get_counter_name(unsigned int cnt)
{
    const char *default_names[NV2A_PROF__COUNT] = {
        #define _X(x) stringify(x),
        NV2A_PROF_COUNTERS_XMAC
        #undef _X
    };

    assert(cnt < NV2A_PROF__COUNT);
    return default_names[cnt] + 10; /* 'NV2A_PROF_' */
}

int nv2a_profile_get_counter_value(unsigned int cnt)
{
    assert(cnt < NV2A_PROF__COUNT);
    unsigned int idx = (g_nv2a_stats.frame_ptr + NV2A_PROF_NUM_FRAMES - 1) %
                       NV2A_PROF_NUM_FRAMES;
    return g_nv2a_stats.frame_history[idx].counters[cnt];
}
