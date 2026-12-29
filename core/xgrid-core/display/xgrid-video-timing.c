/*
 * XGrid guest video timing helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include <stdatomic.h>

#include "xgrid-video-timing.h"

static _Atomic uint32_t g_refresh_hint_hz;

uint32_t xgrid_video_timing_vertical_total(uint8_t v_total, uint8_t overflow)
{
    uint32_t high =
        (uint32_t)(overflow & 0x01) | (((uint32_t)overflow >> 4) & 0x02);
    return ((uint32_t)v_total | (high << 8)) + 2;
}

void xgrid_video_timing_set_refresh_hint_hz(uint32_t hz)
{
    if (hz < XGRID_VIDEO_TIMING_HINT_MIN_HZ ||
        hz > XGRID_VIDEO_TIMING_HINT_MAX_HZ) {
        hz = 0;
    }
    atomic_store_explicit(&g_refresh_hint_hz, hz, memory_order_relaxed);
}

uint32_t xgrid_video_timing_refresh_hint_hz(void)
{
    return atomic_load_explicit(&g_refresh_hint_hz, memory_order_relaxed);
}

uint64_t xgrid_video_timing_refresh_interval_ns(uint32_t vertical_total_lines)
{
    uint64_t base;
    uint32_t hint = xgrid_video_timing_refresh_hint_hz();

    if (vertical_total_lines >= 600 && vertical_total_lines <= 700) {
        base = XGRID_VIDEO_TIMING_50HZ_NS;
    } else {
        base = XGRID_VIDEO_TIMING_60HZ_NS;
    }

    if (hint >= XGRID_VIDEO_TIMING_HINT_MIN_HZ &&
        hint <= XGRID_VIDEO_TIMING_HINT_MAX_HZ) {
        return base * 60u / hint;
    }
    return base;
}
