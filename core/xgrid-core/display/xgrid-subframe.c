/*
 * XGrid subframe presentation scheduling.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-subframe.h"

#include <math.h>
#include <string.h>

static const char kBeamPresetName[] = "crt-beam-simulator.slangp";

bool xgrid_present_preset_is_beam(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return false;
    }

    const char *base = path;
    for (const char *p = path; *p != '\0'; p++) {
        if (*p == '/' || *p == '\\') {
            base = p + 1;
        }
    }
    return g_ascii_strcasecmp(base, kBeamPresetName) == 0;
}

int xgrid_present_subframe_count(double display_hz, uint64_t guest_interval_ns,
                                 int speed_multiplier)
{
    if (speed_multiplier != 1 || !(display_hz > 0.0) ||
        guest_interval_ns == 0) {
        return 0;
    }

    double console_hz = 1000000000.0 / (double)guest_interval_ns;
    double ratio = display_hz / console_hz;
    int refreshes = (int)floor(ratio + 0.5);
    if (refreshes < XGRID_SUBFRAME_MIN || refreshes > XGRID_SUBFRAME_MAX) {
        return 0;
    }

    double target = console_hz * (double)refreshes;
    if (fabs(display_hz - target) > 0.01 * target) {
        return 0;
    }
    return refreshes;
}

uint64_t xgrid_present_refresh_interval_ns(double display_hz)
{
    if (!(display_hz > 0.0)) {
        return 0;
    }
    return (uint64_t)floor(1000000000.0 / display_hz + 0.5);
}

void xgrid_subframe_reset(XGridSubframeState *state)
{
    if (state == NULL) {
        return;
    }
    state->current_subframe = 0;
    state->scan_at_ns = 0;
    state->has_frame = false;
}

void xgrid_subframe_configure(XGridSubframeState *state, int total_subframes,
                              uint64_t guest_interval_ns)
{
    if (state == NULL) {
        return;
    }

    int total = total_subframes;
    if (total < XGRID_SUBFRAME_MIN || total > XGRID_SUBFRAME_MAX ||
        guest_interval_ns == 0) {
        total = 0;
    }
    if (state->total_subframes == total &&
        state->guest_interval_ns == (total ? guest_interval_ns : 0)) {
        return;
    }

    state->total_subframes = total;
    state->guest_interval_ns = total ? guest_interval_ns : 0;
    xgrid_subframe_reset(state);
}

bool xgrid_subframe_active(const XGridSubframeState *state)
{
    return state != NULL && state->total_subframes >= XGRID_SUBFRAME_MIN;
}

XGridSubframeAction xgrid_subframe_next(const XGridSubframeState *state,
                                        bool new_frame, int64_t now_ns,
                                        int *subframe, int *total)
{
    if (!xgrid_subframe_active(state)) {
        return XGRID_SUBFRAME_HOLD;
    }

    int count = state->total_subframes;
    if (total != NULL) {
        *total = count;
    }

    if (new_frame || !state->has_frame) {
        if (subframe != NULL) {
            *subframe = 1;
        }
        return new_frame ? XGRID_SUBFRAME_NEW_FRAME : XGRID_SUBFRAME_HOLD;
    }

    if (state->current_subframe < count) {
        if (subframe != NULL) {
            *subframe = state->current_subframe + 1;
        }
        return XGRID_SUBFRAME_NEXT;
    }

    int64_t rescan_at = state->scan_at_ns + (int64_t)state->guest_interval_ns;
    if (now_ns >= rescan_at) {
        if (subframe != NULL) {
            *subframe = 1;
        }
        return XGRID_SUBFRAME_RESCAN;
    }

    return XGRID_SUBFRAME_HOLD;
}

void xgrid_subframe_advance(XGridSubframeState *state,
                            XGridSubframeAction action, int64_t now_ns)
{
    if (!xgrid_subframe_active(state)) {
        return;
    }

    switch (action) {
    case XGRID_SUBFRAME_NEW_FRAME:
        state->has_frame = true;
        state->current_subframe = 1;
        state->scan_at_ns = now_ns;
        break;
    case XGRID_SUBFRAME_NEXT:
        if (!state->has_frame) {
            return;
        }
        if (state->current_subframe < state->total_subframes) {
            state->current_subframe++;
        }
        break;
    case XGRID_SUBFRAME_RESCAN:
        if (!state->has_frame) {
            return;
        }
        {
            int64_t interval = (int64_t)state->guest_interval_ns;
            int64_t elapsed = now_ns - state->scan_at_ns;
            int64_t steps = elapsed > 0 ? elapsed / interval : 0;
            if (steps < 1) {
                steps = 1;
            }
            state->scan_at_ns += steps * interval;
            state->current_subframe = 1;
        }
        break;
    case XGRID_SUBFRAME_HOLD:
    default:
        break;
    }
}
