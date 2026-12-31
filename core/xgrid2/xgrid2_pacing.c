/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - presentation pacing
 * helpers.
 */
#include "xgrid2_pacing.h"

#include <stddef.h>

uint32_t xgrid2_frame_limit_resolve(int configured, uint32_t display_hz)
{
    if (configured > 0) {
        return (uint32_t)configured <= XGRID2_FRAME_LIMIT_MAX
                   ? (uint32_t)configured
                   : 0u;
    }
    if (configured != XGRID2_FRAME_LIMIT_AUTO) {
        return 0u;
    }
    if (display_hz == 0u) {
        return XGRID2_FRAME_LIMIT_FALLBACK;
    }
    return display_hz >= XGRID2_FRAME_LIMIT_MAX
               ? XGRID2_FRAME_LIMIT_MAX
               : display_hz;
}

uint64_t xgrid2_present_interval_ns(int configured, uint32_t display_hz,
                                    unsigned speed)
{
    const uint32_t resolved = xgrid2_frame_limit_resolve(configured, display_hz);
    if (resolved == 0u) {
        return 0;
    }
    uint64_t effective = (uint64_t)resolved * (speed > 0u ? speed : 1u);
    if (effective > XGRID2_FRAME_LIMIT_MAX) {
        effective = XGRID2_FRAME_LIMIT_MAX;
    }
    return 1000000000ull / effective;
}

uint32_t xgrid2_present_late_us(uint64_t late_ns)
{
    const uint64_t late_us = late_ns / 1000ull;
    return late_us > UINT32_MAX ? UINT32_MAX : (uint32_t)late_us;
}

void xgrid2_present_stats_reset(Xgrid2PresentStats *stats)
{
    if (stats == NULL) {
        return;
    }
    stats->late_count = 0;
    stats->late_max_us = 0;
}

void xgrid2_present_stats_note(Xgrid2PresentStats *stats, uint64_t late_ns)
{
    if (stats == NULL) {
        return;
    }
    const uint32_t late_us = xgrid2_present_late_us(late_ns);
    if (late_us == 0) {
        return;
    }
    if (stats->late_count < UINT64_MAX) {
        stats->late_count++;
    }
    if (late_us > stats->late_max_us) {
        stats->late_max_us = late_us;
    }
}
