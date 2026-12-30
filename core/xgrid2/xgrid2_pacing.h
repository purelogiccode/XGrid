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

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_PACING_H */
