/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - XGDI mouse record.
 *
 * The shell publishes what the game window should do with a click in the
 * XGDI section's mouse_capture word (bit 0: capture the mouse for the shell's
 * mouse stick and mouse-button bindings). While captured, the host accumulates
 * relative pointer motion and the held buttons into the section's core-to-shell
 * mouse record, using the same odd/even sequence protocol as the primary core.
 */
#ifndef XGRID2_MOUSE_H
#define XGRID2_MOUSE_H

#include <stdbool.h>
#include <stdint.h>

#include "xgrid-core/input/xgrid-input.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct Xgrid2Mouse {
    uint8_t *section;
    bool held;
    uint32_t buttons;
    uint32_t sequence;
    uint32_t total_x;
    uint32_t total_y;
    float frac_x;
    float frac_y;
} Xgrid2Mouse;

/* Binds the mouse writer to the mapped XGDI section (or NULL without one). */
void xgrid2_mouse_init(Xgrid2Mouse *mouse, void *section);

/* Returns true while the shell asks the core window to capture the mouse. */
bool xgrid2_mouse_capture_requested(const Xgrid2Mouse *mouse);

/* Starts and ends one capture: fractions and held buttons are cleared. */
void xgrid2_mouse_begin(Xgrid2Mouse *mouse);
void xgrid2_mouse_end(Xgrid2Mouse *mouse);

/* Updates the held button mask; 1..5 are left, middle, right, X1 and X2. */
void xgrid2_mouse_button(Xgrid2Mouse *mouse, unsigned button, bool down);

/* Accumulates relative motion; fractions carry to the next call. */
void xgrid2_mouse_move(Xgrid2Mouse *mouse, float dx, float dy);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_MOUSE_H */
