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

/* Smallest and largest vblank rate a mod refresh hint may request. */
#define XGRID_VIDEO_TIMING_HINT_MIN_HZ 20u
#define XGRID_VIDEO_TIMING_HINT_MAX_HZ 480u

/*
 * Converts the VGA CRTC vertical total and overflow registers to the number
 * of lines per frame, using the same formula as QEMU's VGA retrace logic.
 */
uint32_t xgrid_video_timing_vertical_total(uint8_t v_total, uint8_t overflow);

/*
 * Sets the active mod.txt refresh: hint, or 0 to clear it. The hint names the
 * vblank rate of a 60 Hz mode (20 to 480 Hz); any other value clears the hint.
 */
void xgrid_video_timing_set_refresh_hint_hz(uint32_t hz);

/* Returns the active refresh hint, or 0 for none. */
uint32_t xgrid_video_timing_refresh_hint_hz(void);

/*
 * Returns the vblank interval for a frame with @p vertical_total_lines.
 * Xbox PAL50 modes use 625-line frames; NTSC, PAL-60, 480p, 720p and 1080i
 * frames are paced at 60 Hz. A hint scales the interval to the hinted rate
 * for 60 Hz modes, and a 50 Hz mode scales by the same factor.
 */
uint64_t xgrid_video_timing_refresh_interval_ns(uint32_t vertical_total_lines);

#endif
