/*
 * XGrid guest video timing helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-video-timing.h"

uint32_t xgrid_video_timing_vertical_total(uint8_t v_total, uint8_t overflow)
{
    uint32_t high =
        (uint32_t)(overflow & 0x01) | (((uint32_t)overflow >> 4) & 0x02);
    return ((uint32_t)v_total | (high << 8)) + 2;
}

uint64_t xgrid_video_timing_refresh_interval_ns(uint32_t vertical_total_lines)
{
    if (vertical_total_lines >= 600 && vertical_total_lines <= 700) {
        return XGRID_VIDEO_TIMING_50HZ_NS;
    }
    return XGRID_VIDEO_TIMING_60HZ_NS;
}
