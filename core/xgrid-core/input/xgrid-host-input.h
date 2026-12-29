/*
 * XGrid host input contract.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One pad record is shared by the XGD shared-memory sink and the SDL fallback.
 * The source branch lives here; controller code only reads a pad and sends
 * rumble.
 */

#ifndef XGRID_HOST_INPUT_H
#define XGRID_HOST_INPUT_H

#include <stdbool.h>
#include <stdint.h>

/** One host pad in Xbox port order. */
typedef struct XGridHostPad {
    uint32_t buttons;
    int32_t lstick_x;
    int32_t lstick_y;
    int32_t rstick_x;
    int32_t rstick_y;
    int32_t left_trigger;
    int32_t right_trigger;
} XGridHostPad;

/** A pad provider. The shared-memory sink is built in; SDL registers one. */
typedef struct XGridHostInputSource {
    const char *name;
    /** Reads @p pad into @p out. @p opaque is the caller's controller state. */
    bool (*read)(void *opaque, int pad, XGridHostPad *out);
    /** Sends rumble to @p pad. */
    void (*rumble)(void *opaque, int pad, uint16_t left, uint16_t right);
} XGridHostInputSource;

/** Registers the fallback source, or clears it with NULL. */
void xgrid_host_input_set_source(const XGridHostInputSource *source);

/** Reads one pad from the fallback source only, bypassing the shared sink. */
bool xgrid_host_input_read_fallback(void *opaque, int pad, XGridHostPad *out);

/** Reads one pad. Uses the shared sink when enabled, then the fallback. */
bool xgrid_host_input_read(void *opaque, int pad, XGridHostPad *out);

/** Sends rumble through the active source. */
void xgrid_host_input_rumble(void *opaque, int pad, uint16_t left,
                             uint16_t right);

/** Returns "shared", the fallback source name, or "none". */
const char *xgrid_host_input_source_name(void);

#endif /* XGRID_HOST_INPUT_H */
