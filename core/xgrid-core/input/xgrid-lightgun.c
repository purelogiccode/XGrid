/*
 * XGrid light-gun aim and reload state.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-lightgun.h"

#include <math.h>

#define XGRID_LIGHTGUN_MOVE_SPEED 4.0f /* full deflection crosses in 0.5 s */
#define XGRID_LIGHTGUN_RELOAD_OFF_MS 150
#define XGRID_LIGHTGUN_RELOAD_FIRE_MS 30
#define XGRID_LIGHTGUN_MAX_STEP_MS 100

static float clamp_unit(float value)
{
    if (!(value == value)) {
        return 0.0f;
    }
    if (value < -1.0f) {
        return -1.0f;
    }
    if (value > 1.0f) {
        return 1.0f;
    }
    return value;
}

void xgrid_lightgun_update(XGridLightgunState *state, int64_t now_ms,
                           const XGridLightgunSample *sample,
                           XGridLightgunOutput *out)
{
    float x = state->x;
    float y = state->y;
    bool aim_on = false;

    if (sample->pointer_over_picture) {
        x = clamp_unit(sample->pointer_x);
        y = clamp_unit(sample->pointer_y);
        state->controller_active = false;
        aim_on = true;
    } else {
        if (fabsf(sample->move_x) > 0.1f || fabsf(sample->move_y) > 0.1f) {
            state->controller_active = true;
        }
        if (state->controller_active) {
            int64_t dt_ms = 0;

            if (state->last_ms != 0 && now_ms > state->last_ms) {
                dt_ms = now_ms - state->last_ms;
                if (dt_ms > XGRID_LIGHTGUN_MAX_STEP_MS) {
                    dt_ms = XGRID_LIGHTGUN_MAX_STEP_MS;
                }
            }
            x = clamp_unit(x + sample->move_x * XGRID_LIGHTGUN_MOVE_SPEED *
                                   ((float)dt_ms / 1000.0f));
            y = clamp_unit(y + sample->move_y * XGRID_LIGHTGUN_MOVE_SPEED *
                                   ((float)dt_ms / 1000.0f));
            aim_on = true;
        }
    }

    state->x = x;
    state->y = y;
    state->last_ms = now_ms;

    bool reload = sample->pointer_reload || sample->pad_reload;
    if (reload && !state->reload_was_down) {
        state->off_from_ms = now_ms;
        state->off_until_ms = now_ms + XGRID_LIGHTGUN_RELOAD_OFF_MS;
    }
    state->reload_was_down = reload;

    bool off = reload || now_ms < state->off_until_ms;
    bool fire =
        sample->pointer_trigger || sample->pad_trigger ||
        (off && now_ms - state->off_from_ms >= XGRID_LIGHTGUN_RELOAD_FIRE_MS);
    bool on = aim_on && !off;
    int16_t lx = 0;
    int16_t ly = 0;

    if (on) {
        lx = (int16_t)lroundf(x * 32767.0f);
        ly = (int16_t)lroundf(-y * 32767.0f);
        if (lx == 0 && ly == 0) {
            /* (0, 0) also means off-screen; keep a centered gun distinct. */
            lx = 1;
        }
    }

    out->lx = lx;
    out->ly = ly;
    out->on_screen = on;
    out->trigger = fire;
}
