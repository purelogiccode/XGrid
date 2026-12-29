/*
 * XGrid host input source.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * When XGRID_INPUT_SHM is set, each bound controller reads its state from a
 * shared section that the shell writes, instead of SDL: a named section on
 * Windows or a shared-memory file on POSIX hosts. The shell owns the window
 * (and with the display sink there is no SDL window at all), so this is the
 * only path that works in both presentation modes. The core writes rumble
 * output back into the same records.
 *
 * Layout (little endian, 240 bytes):
 *   uint32 magic   'XGDI'
 *   uint32 version 4
 *   uint32 pads    XGRID_INPUT_PADS
 *   uint32 speed   core speed multiplier (1..8; written by the core)
 *   per pad, 48 bytes:
 *     uint32 buttons xemu's XID mask (A=0, B=1, X=2, Y=3, dleft=4, dup=5,
 *                    dright=6, ddown=7, back=8, start=9, white=10, black=11,
 *                    lstick=12, rstick=13, guide=14)
 *     int32  lx, ly, rx, ry   sticks, -32768..32767
 *     int32  lt, rt           triggers, 0..32767
 *     uint32 sequence         increments once per shell update
 *     uint16 rumble_l         core output, 0..65535
 *     uint16 rumble_r         core output, 0..65535
 *     uint32 rumble_sequence  increments once per core rumble update
 *     uint32 reserved
 *     uint32 reserved
 *   core-to-shell mouse record at offset 208, 16 bytes:
 *     int32  dx_total         accumulated relative horizontal pixels
 *     int32  dy_total         accumulated relative vertical pixels, down +
 *     uint32 buttons          bit0 left, bit1 middle, bit2 right, bit3 X1,
 *                             bit4 X2
 *     uint32 sequence         odd while updating, even when stable; written by
 *                             the core
 *   uint32 mouse_capture      offset 224: 1 asks the core window to capture the
 *                             mouse on click (written by the shell)
 *   zero padding to 240 bytes
 */

#ifndef XGRID_INPUT_H
#define XGRID_INPUT_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Number of pads the shell publishes, one per Xbox port. */
#define XGRID_INPUT_PADS 4

/** Layout version; a shell and core of different versions do not mix. */
#define XGRID_INPUT_VERSION 4u

/** Size of the section header before the first pad record. */
#define XGRID_INPUT_HEADER 16u

/** Size of the shell-to-core input part of one pad record. */
#define XGRID_INPUT_INPUT 32u

/** Size of the core-to-shell rumble part of one pad record. */
#define XGRID_INPUT_OUTPUT 16u

/** Size of one complete pad record. */
#define XGRID_INPUT_STRIDE (XGRID_INPUT_INPUT + XGRID_INPUT_OUTPUT)

/** Offset of the core-to-shell mouse record after the four pad records. */
#define XGRID_INPUT_MOUSE_OFFSET (XGRID_INPUT_HEADER + XGRID_INPUT_STRIDE * XGRID_INPUT_PADS)

/** Size of the mouse record (X delta, Y delta, buttons and sequence). */
#define XGRID_INPUT_MOUSE_SIZE 16u

/** Offset of the shell-to-core mouse capture request flag. */
#define XGRID_INPUT_MOUSE_FLAGS_OFFSET (XGRID_INPUT_MOUSE_OFFSET + XGRID_INPUT_MOUSE_SIZE)

/** Flag in the mouse request word: capture the mouse on a game-window click. */
#define XGRID_INPUT_MOUSE_CAPTURE 1u

/** Total section size in bytes. */
#define XGRID_INPUT_SIZE 240u

/** Returns true when a shared-section input source was requested. */
bool xgrid_input_enabled(void);

/**
 * Selects the shared-section source by name instead of the environment. Used
 * by tests and tools that do not set XGRID_INPUT_SHM.
 */
void xgrid_input_set_sink(const char *name);

/**
 * Reads the latest state of pad @p pad (0 to XGRID_INPUT_PADS - 1). The
 * pointer arguments may be NULL. Returns false while the shell has not
 * published a state yet.
 */
bool xgrid_input_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                      int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt);

/** One pad snapshot for the core-drawn input display overlay. */
typedef struct XGridInputDisplayPad {
    bool valid;
    uint32_t buttons;
    int32_t lx;
    int32_t ly;
    int32_t rx;
    int32_t ry;
    int32_t lt;
    int32_t rt;
} XGridInputDisplayPad;

/** Reads the last pad state returned to the guest for the input display. */
void xgrid_input_display_pad(int pad, XGridInputDisplayPad *out);

/** Returns 1 while the input display is showing replay samples, 0 for live. */
int xgrid_input_display_source(void);

/**
 * Publishes the core's current speed multiplier to the shell.
 *
 * @param multiplier Speed multiplier (1 is real time; clamped to 1..8).
 */
void xgrid_input_set_speed(int multiplier);

/**
 * Publishes one pad's rumble output to the shell.
 *
 * @param pad   Xbox port index, 0 to XGRID_INPUT_PADS - 1.
 * @param left  Left motor strength, 0..65535.
 * @param right Right motor strength, 0..65535.
 * @return True when the shell's section accepted the update.
 */
bool xgrid_input_write_rumble(int pad, uint16_t left, uint16_t right);

/**
 * Returns true when the shell asks the core game window to capture the mouse
 * on click for the mouse stick or mouse button bindings.
 */
bool xgrid_input_mouse_capture_requested(void);

/**
 * Adds relative mouse motion to the core's shared record. Fractions of a pixel
 * are carried to the next call; the shell reads accumulated deltas.
 */
void xgrid_input_mouse_move(float dx, float dy);

/** Publishes the held mouse button mask (bit 0 left through bit 4 X2). */
void xgrid_input_mouse_buttons(uint32_t buttons);

/** Clears held mouse buttons and pending fractional motion. */
void xgrid_input_mouse_clear(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_INPUT_H */
