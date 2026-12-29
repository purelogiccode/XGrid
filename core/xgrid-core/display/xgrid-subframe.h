/*
 * XGrid subframe presentation scheduling.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The CRT beam simulator preset draws one console frame over several display
 * refreshes. librashader passes the frame's subframe index and count to the
 * shader, so the presenter must step subframes one display refresh at a time
 * and repeat a still frame's scan at the console's next vblank.
 */

#ifndef XGRID_SUBFRAME_H
#define XGRID_SUBFRAME_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Lowest refresh multiple a subframe preset can use. */
#define XGRID_SUBFRAME_MIN 2
/** Highest refresh multiple a subframe preset can use. */
#define XGRID_SUBFRAME_MAX 8

/** Action chosen for the next display refresh. */
typedef enum XGridSubframeAction {
    /** No subframe is due this refresh; keep the last picture. */
    XGRID_SUBFRAME_HOLD = 0,
    /** Present the new guest frame as subframe 1. */
    XGRID_SUBFRAME_NEW_FRAME,
    /** Present the next subframe from the cached preset input. */
    XGRID_SUBFRAME_NEXT,
    /** Restart the scan of the cached frame at subframe 1. */
    XGRID_SUBFRAME_RESCAN,
} XGridSubframeAction;

/** Scheduler state for one presenter. Zero-initialized is idle. */
typedef struct XGridSubframeState {
    /** Active refreshes per frame, or 0 when subframes are inactive. */
    int total_subframes;
    /** Console vblank interval in nanoseconds. */
    uint64_t guest_interval_ns;
    /** Last presented subframe, 1..total_subframes, 0 before a frame. */
    int current_subframe;
    /** Console scan start instant in nanoseconds. */
    int64_t scan_at_ns;
    /** Cached preset input holds a frame that can be rescanned. */
    bool has_frame;
} XGridSubframeState;

/**
 * Returns true when a preset path names the bundled CRT beam simulator.
 * Relative names, absolute paths and either slash direction are accepted.
 */
bool xgrid_present_preset_is_beam(const char *path);

/**
 * Returns the number of display refreshes one console frame spans when the
 * beam simulator can run on a display at @p display_hz, or 0 when it cannot.
 *
 * A fit is a whole multiple of the console's 50 or 60 Hz refresh from 2 to 8
 * within one percent. Fast-forward does not schedule subframes.
 */
int xgrid_present_subframe_count(double display_hz, uint64_t guest_interval_ns,
                                 int speed_multiplier);

/** Returns one display refresh interval in nanoseconds, or 0 if unknown. */
uint64_t xgrid_present_refresh_interval_ns(double display_hz);

/** Clears the schedule while keeping its configured totals. */
void xgrid_subframe_reset(XGridSubframeState *state);

/**
 * Configures the scheduler for @p total_subframes refreshes per frame.
 * Values outside 2..8 disable subframes. Changing either setting resets the
 * current frame state.
 */
void xgrid_subframe_configure(XGridSubframeState *state, int total_subframes,
                              uint64_t guest_interval_ns);

/** Returns true while subframe scheduling is configured and active. */
bool xgrid_subframe_active(const XGridSubframeState *state);

/**
 * Decides what the current display refresh should present.
 *
 * @p new_frame is true when a new guest frame is available. @p now_ns is the
 * monotonic time of this refresh. When the result is not HOLD, @p subframe
 * and @p total receive the values to pass to the presenter.
 */
XGridSubframeAction xgrid_subframe_next(const XGridSubframeState *state,
                                        bool new_frame, int64_t now_ns,
                                        int *subframe, int *total);

/** Commits a successful presentation chosen by xgrid_subframe_next(). */
void xgrid_subframe_advance(XGridSubframeState *state,
                            XGridSubframeAction action, int64_t now_ns);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_SUBFRAME_H */
