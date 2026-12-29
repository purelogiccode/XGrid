/*
 * XGrid light-gun aim and reload state.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core maps the host pointer over the console picture, or a controller's
 * right stick, into the XID light-gun report's absolute stick coordinates.
 * A reload input reports the gun off-screen for 150 ms and pulls the trigger
 * 30 ms after the reload starts, matching a hand turning the gun away.
 */

#ifndef XGRID_LIGHTGUN_H
#define XGRID_LIGHTGUN_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct XGridLightgunState {
    float x; /* -1..1, left to right */
    float y; /* -1..1, top to bottom */
    bool controller_active;
    bool reload_was_down;
    int64_t last_ms;
    int64_t off_from_ms;
    int64_t off_until_ms;
} XGridLightgunState;

typedef struct XGridLightgunSample {
    bool pointer_over_picture;
    float pointer_x; /* -1..1 */
    float pointer_y; /* -1..1, top to bottom */
    bool pointer_trigger;
    bool pointer_reload;
    float move_x; /* right stick, -1..1, positive right */
    float move_y; /* right stick, -1..1, positive down */
    bool pad_trigger;
    bool pad_reload;
} XGridLightgunSample;

typedef struct XGridLightgunOutput {
    int16_t lx;
    int16_t ly;
    bool on_screen;
    bool trigger;
} XGridLightgunOutput;

/* Advances one light gun's aim and reload state. */
void xgrid_lightgun_update(XGridLightgunState *state, int64_t now_ms,
                           const XGridLightgunSample *sample,
                           XGridLightgunOutput *out);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_LIGHTGUN_H */
