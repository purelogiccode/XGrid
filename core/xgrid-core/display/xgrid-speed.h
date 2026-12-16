/*
 * XGrid fast-forward speed helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core's speed multiplier drives the guest's QEMU_CLOCK_VIRTUAL scale,
 * the presentation/vblank pace and the overlay label. Keeping the clamping,
 * clock continuity and host-timeout conversion here lets the timer and UI
 * paths share one implementation and keeps the arithmetic unit-testable.
 */

#ifndef XGRID_SPEED_H
#define XGRID_SPEED_H

#include <stddef.h>
#include <stdint.h>
#include <stdio.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_SPEED_MIN 1
#define XGRID_SPEED_MAX 8

/** Clamps a speed multiplier to the supported 1..8 range. */
static inline int xgrid_speed_clamp(int multiplier)
{
    if (multiplier < XGRID_SPEED_MIN) {
        return XGRID_SPEED_MIN;
    }
    if (multiplier > XGRID_SPEED_MAX) {
        return XGRID_SPEED_MAX;
    }
    return multiplier;
}

/**
 * Returns the next multiplier in the Space fast-forward cycle:
 * normal (1x) -> 4x -> 8x -> normal (1x). A control-channel multiplier
 * between steps advances to the next step in the same cycle.
 */
static inline int xgrid_speed_next_cycle(int multiplier)
{
    multiplier = xgrid_speed_clamp(multiplier);
    if (multiplier < 4) {
        return 4;
    }
    if (multiplier < XGRID_SPEED_MAX) {
        return XGRID_SPEED_MAX;
    }
    return XGRID_SPEED_MIN;
}

/**
 * Maps a monotonic raw clock (ns) to the scaled guest virtual clock (ns).
 *
 * The mapping is affine around the anchor sampled when the scale changed, so
 * switching back to 1x keeps the virtual clock continuous instead of jumping
 * backwards onto the raw host timeline. A backwards jump leaves timers that
 * were scheduled in the old virtual timeline far in the future (notably the
 * QEMU audio timer, which then stops draining until the jump is repaid).
 */
static inline int64_t xgrid_speed_apply_virtual_scale(int64_t raw, int scale,
                                                      int64_t base,
                                                      int64_t anchor)
{
    scale = xgrid_speed_clamp(scale);
    return base + (raw - anchor) * (int64_t)scale;
}

/**
 * Converts a virtual-clock delay (ns) into the host poll timeout (ns).
 *
 * QEMU timer deadlines are expressed in clock nanoseconds. QEMU_CLOCK_VIRTUAL
 * advances `scale` times faster than host time while fast-forward runs, so a
 * poll wait of that many host nanoseconds would only wake after the virtual
 * deadline has already passed by `scale` times. Round up for positive delays
 * so sub-nanosecond divisions keep making progress.
 */
static inline int64_t xgrid_speed_virtual_delay_to_host_ns(int64_t delay_ns,
                                                           int scale)
{
    scale = xgrid_speed_clamp(scale);
    if (delay_ns <= 0) {
        return 0;
    }
    if (scale == 1) {
        return delay_ns;
    }
    return delay_ns / scale + (delay_ns % scale != 0);
}

/**
 * Formats the overlay's speed line: "Normal speed (1x)" at real time or
 * "Fast-forward xN" while fast-forward runs.
 */
static inline void xgrid_speed_format_label(char *text, size_t size,
                                            int multiplier)
{
    if (text == NULL || size == 0) {
        return;
    }

    multiplier = xgrid_speed_clamp(multiplier);
    if (multiplier == XGRID_SPEED_MIN) {
        snprintf(text, size, "Normal speed (1x)");
    } else {
        snprintf(text, size, "Fast-forward x%d", multiplier);
    }
}

#ifdef __cplusplus
}
#endif

#endif /* XGRID_SPEED_H */
