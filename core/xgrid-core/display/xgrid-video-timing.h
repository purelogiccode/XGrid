/*
 * XGrid guest video timing helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_VIDEO_TIMING_H
#define XGRID_VIDEO_TIMING_H

#include <stdint.h>

#define XGRID_VIDEO_TIMING_60HZ_NS 16666666LL
#define XGRID_VIDEO_TIMING_50HZ_NS 20000000LL

/*
 * Converts the VGA CRTC vertical total and overflow registers to the number
 * of lines per frame, using the same formula as QEMU's VGA retrace logic.
 */
uint32_t xgrid_video_timing_vertical_total(uint8_t v_total, uint8_t overflow);

/*
 * Returns the vblank interval for a frame with @p vertical_total_lines.
 * Xbox PAL50 modes use 625-line frames; NTSC, PAL-60, 480p, 720p and 1080i
 * frames are paced at 60 Hz.
 */
uint64_t xgrid_video_timing_refresh_interval_ns(uint32_t vertical_total_lines);

#endif
