/*
 * XGrid 5DO-style statistics overlay data and formatting.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core-drawn statistics overlay mirrors the performance panel from the
 * 5DO emulator: a frame-rate status line, rolling presented-frame percentiles
 * with a dropped-frame count, a compact stage/timing line, and a frame-time
 * graph. This module owns the fixed-size cadence history, nearest-rank
 * snapshot and text formatting so the presenter only rasterises the result.
 * The ring never allocates, so the presenter can push one interval on every
 * presented frame.
 */

#ifndef XGRID_STATS_OVERLAY_H
#define XGRID_STATS_OVERLAY_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "../abi/xgrid-core.h"

#ifdef __cplusplus
extern "C" {
#endif

/** Number of presented-frame intervals retained by the cadence window. */
#define XGRID_STATS_CADENCE_CAPACITY 300u

/** Intervals longer than this are pauses or debugger stops and reset the
 * window. */
#define XGRID_STATS_CADENCE_MAX_INTERVAL_US 1000000

/** An interval longer than this multiple of the target counts as dropped. */
#define XGRID_STATS_CADENCE_DROP_RATIO 1.5

/** One fixed-size history of presented-frame intervals. Zero-initialise it. */
typedef struct XGridStatsCadence {
    /** Interval in microseconds, oldest overwritten once the ring fills. */
    uint32_t intervals_us[XGRID_STATS_CADENCE_CAPACITY];
    uint32_t next;
    uint32_t count;
    bool has_last;
    int64_t last_us;
} XGridStatsCadence;

/** One rolling summary of the presented-frame cadence window. */
typedef struct XGridStatsCadenceSnapshot {
    uint32_t samples;
    double mean_ms;
    double p50_ms;
    double p95_ms;
    double p99_ms;
    double max_ms;
    double hertz;
    uint32_t dropped;
} XGridStatsCadenceSnapshot;

/** Inputs for one statistics overlay text panel. */
typedef struct XGridStatsOverlayView {
    /** Current core statistics, ignored when @c stats_valid is false. */
    const XGridCoreStatsEx *stats;
    bool stats_valid;
    /** Current cadence snapshot, ignored when @c cadence_valid is false. */
    const XGridStatsCadenceSnapshot *cadence;
    bool cadence_valid;
    /** Measured presented frame rate over the last overlay window. */
    double presented_fps;
    /** Smoothed interval between presented frames in milliseconds. */
    double presented_ms;
    /** Target presented frame rate, including fast-forward scaling. */
    double target_fps;
    /** Process CPU share of the whole host, 0..100. */
    uint32_t host_cpu_percent;
    bool host_valid;
} XGridStatsOverlayView;

/** Clears the cadence history and its previous timestamp. */
void xgrid_stats_cadence_reset(XGridStatsCadence *cadence);

/**
 * Records one presented-frame timestamp in microseconds.
 *
 * The first sample only establishes the baseline. A gap longer than one
 * second clears the rolling window, because a pause, state load or debugger
 * stop is not a display cadence. Returns true when an interval was added.
 */
bool xgrid_stats_cadence_add(XGridStatsCadence *cadence, int64_t now_us);

/**
 * Summarises the cadence window with nearest-rank percentiles.
 *
 * Returns false until at least two intervals have been recorded. @p target_ms
 * is the expected frame period used to count dropped frames; values <= 0 skip
 * dropped-frame counting.
 */
bool xgrid_stats_cadence_snapshot(const XGridStatsCadence *cadence,
                                  double target_ms,
                                  XGridStatsCadenceSnapshot *snapshot);

/**
 * Copies the retained intervals in chronological order, newest last.
 *
 * When @p capacity is smaller than the window, the newest samples are copied.
 * Returns the number of intervals written.
 */
uint32_t xgrid_stats_cadence_copy(const XGridStatsCadence *cadence,
                                  double *samples_ms, uint32_t capacity);

/**
 * Computes the presented-frame target used by the stats overlay.
 *
 * A fixed or resolved frame-rate limit wins; otherwise the display refresh is
 * used, then the guest frame rate, with 60 Hz as the fallback. The multiplier
 * scales the target while fast-forward runs.
 */
double xgrid_stats_overlay_target_fps(const XGridCoreStatsEx *stats,
                                      int speed_multiplier);

/**
 * Formats the three-line statistics panel into @p text.
 *
 * @p size must be large enough for the complete panel;
 * XGRID_STATS_OVERLAY_TEXT_MAX is a safe upper bound.
 */
void xgrid_stats_overlay_format(char *text, size_t size,
                                const XGridStatsOverlayView *view);

/** Suggested text buffer size for one formatted statistics panel. */
#define XGRID_STATS_OVERLAY_TEXT_MAX 512u

#ifdef __cplusplus
}
#endif

#endif /* XGRID_STATS_OVERLAY_H */
