/*
 * XGrid host input source.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See input/xgrid-input.h. The shell publishes the pad; the core publishes
 * rumble output in the same shared section. The context owns the mapping state
 * in xgrid-input-state.c; this file adds the recorder/replayer layer.
 */

#include "xgrid-input.h"
#include "xgrid-input-record.h"
#include "xgrid-input-state.h"

void xgrid_input_set_sink(const char *name)
{
    xgrid_input_state_set_sink(name);
}

bool xgrid_input_enabled(void)
{
    return xgrid_input_state_enabled();
}

bool xgrid_input_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                      int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt)
{
    uint32_t values[8];

    if (pad < 0 || pad >= XGRID_INPUT_PADS) {
        return false;
    }

    if (xgrid_input_play_read(pad, buttons, lx, ly, rx, ry, lt, rt)) {
        return true;
    }

    if (!xgrid_input_state_read(pad, values)) {
        return false;
    }

    if (buttons != NULL) {
        *buttons = values[0];
    }

    if (lx != NULL) {
        *lx = (int32_t)values[1];
    }

    if (ly != NULL) {
        *ly = (int32_t)values[2];
    }

    if (rx != NULL) {
        *rx = (int32_t)values[3];
    }

    if (ry != NULL) {
        *ry = (int32_t)values[4];
    }

    if (lt != NULL) {
        *lt = (int32_t)values[5];
    }

    if (rt != NULL) {
        *rt = (int32_t)values[6];
    }

    xgrid_input_record_observe(pad, values[0], (int32_t)values[1],
                               (int32_t)values[2], (int32_t)values[3],
                               (int32_t)values[4], (int32_t)values[5],
                               (int32_t)values[6]);
    return true;
}

void xgrid_input_set_speed(int multiplier)
{
    xgrid_input_state_set_speed(multiplier);
}

bool xgrid_input_write_rumble(int pad, uint16_t left, uint16_t right)
{
    return xgrid_input_state_write_rumble(pad, left, right);
}
