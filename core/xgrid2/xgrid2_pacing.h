/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - presentation pacing
 * helpers shared by the host loop and its unit tests.
 */
#ifndef XGRID2_PACING_H
#define XGRID2_PACING_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_FRAME_LIMIT_AUTO (-1)
#define XGRID2_FRAME_LIMIT_MAX 1000u
#define XGRID2_FRAME_LIMIT_FALLBACK 60u

/** Resolves a configured limit (-1 Auto, 0 unlimited, 1..1000) to fps. */
uint32_t xgrid2_frame_limit_resolve(int configured, uint32_t display_hz);

/** Returns the presentation interval in ns, scaled by the speed multiplier. */
uint64_t xgrid2_present_interval_ns(int configured, uint32_t display_hz,
                                    unsigned speed);

/** Accumulated presentation lateness for one core run. */
typedef struct Xgrid2PresentStats {
    uint64_t late_count;
    uint32_t late_max_us;
} Xgrid2PresentStats;

/** Converts a presentation lateness in nanoseconds to the wire microseconds. */
uint32_t xgrid2_present_late_us(uint64_t late_ns);

/** Clears the accumulated presentation lateness. */
void xgrid2_present_stats_reset(Xgrid2PresentStats *stats);

/** Records one late presentation; zero or sub-microsecond lateness is ignored. */
void xgrid2_present_stats_note(Xgrid2PresentStats *stats, uint64_t late_ns);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_PACING_H */
