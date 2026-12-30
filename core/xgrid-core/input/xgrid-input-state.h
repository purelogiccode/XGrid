/*
 * XGrid shared-section input state.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The shell publishes pad records into a named section or shared-memory file.
 * This module owns the process-side mapping and rumble sequence state; the
 * public input API and the recorder sit on top of it.
 */

#ifndef XGRID_INPUT_STATE_H
#define XGRID_INPUT_STATE_H

#include <stdbool.h>
#include <stdint.h>

#include "xgrid-input.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct XGridInput XGridInput;

/** Creates the input sink state owned by one core context. */
XGridInput *xgrid_input_create(void);

/** Releases the mapping and frees the input state. */
void xgrid_input_destroy(XGridInput *input);

/** Selects the shared-section source by name instead of the environment. */
void xgrid_input_state_set_sink(const char *name);

/** Returns true when a shared-section source was requested. */
bool xgrid_input_state_enabled(void);

/**
 * Reads the latest shell state for @p pad into the XID words.
 *
 * @p publish_ns receives the shell's host monotonic timestamp for this update,
 * or zero when the publisher left it unset. It may be NULL.
 * @return false when the source is absent, the layout does not match or the
 *         shell has not published a state yet.
 */
bool xgrid_input_state_read(int pad, uint32_t values[8], uint64_t *publish_ns);

/** Publishes the current speed multiplier into the section header. */
void xgrid_input_state_set_speed(int multiplier);

/** Publishes one pad's rumble output into the section. */
bool xgrid_input_state_write_rumble(int pad, uint16_t left, uint16_t right);

/** Returns true when the shell's mouse capture request flag is set. */
bool xgrid_input_state_mouse_wanted(void);

/** Adds relative mouse motion and publishes the updated deltas. */
void xgrid_input_state_mouse_move(float dx, float dy);

/** Publishes the held mouse button mask. */
void xgrid_input_state_mouse_buttons(uint32_t buttons);

/** Clears held mouse buttons and pending fractional motion. */
void xgrid_input_state_mouse_clear(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_INPUT_STATE_H */
