/*
 * XGrid input delivery latency window.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The shell stamps each XGDI pad update with its host monotonic clock when it
 * publishes the record. When the core consumes a changed sequence it compares
 * that publish time with its own monotonic clock and records the delta in a
 * rolling window: the time from the shell publishing an input change to the
 * emulated controller polling it. Values older than a second are ignored
 * because a paused or stalled core is not an input latency measurement.
 */

#ifndef XGRID_INPUT_LATENCY_H
#define XGRID_INPUT_LATENCY_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Number of samples in the rolling latency window. */
#define XGRID_INPUT_LATENCY_CAPACITY 300u

/** Samples above this latency (microseconds) are treated as pauses. */
#define XGRID_INPUT_LATENCY_MAX_US 1000000u

typedef struct XGridInputLatencyWindow {
    uint32_t samples[XGRID_INPUT_LATENCY_CAPACITY];
    uint32_t next;
    uint32_t count;
    uint32_t last_us;
} XGridInputLatencyWindow;

typedef struct XGridInputLatencyStats {
    uint32_t samples;
    uint32_t p50_us;
    uint32_t p95_us;
    uint32_t p99_us;
    uint32_t max_us;
    uint32_t last_us;
} XGridInputLatencyStats;

/**
 * Returns the host monotonic clock in nanoseconds, using the same clock the
 * shell publishes: QueryPerformanceCounter on Windows and CLOCK_MONOTONIC on
 * POSIX hosts.
 */
uint64_t xgrid_input_host_ns(void);

/**
 * Records one delivery latency sample.
 *
 * @return true when the sample was valid and added to the window.
 */
bool xgrid_input_latency_add(XGridInputLatencyWindow *window,
                             uint64_t publish_ns, uint64_t now_ns);

/**
 * Computes the current window's percentiles into @p out. Callers serialize
 * add/snapshot access when another thread can sample concurrently.
 */
void xgrid_input_latency_snapshot(const XGridInputLatencyWindow *window,
                                  XGridInputLatencyStats *out);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_INPUT_LATENCY_H */
