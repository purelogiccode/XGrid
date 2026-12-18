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
 * Layout (little endian, 208 bytes):
 *   uint32 magic   'XGDI'
 *   uint32 version 3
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
#define XGRID_INPUT_VERSION 3u

/** Size of the section header before the first pad record. */
#define XGRID_INPUT_HEADER 16u

/** Size of the shell-to-core input part of one pad record. */
#define XGRID_INPUT_INPUT 32u

/** Size of the core-to-shell rumble part of one pad record. */
#define XGRID_INPUT_OUTPUT 16u

/** Size of one complete pad record. */
#define XGRID_INPUT_STRIDE (XGRID_INPUT_INPUT + XGRID_INPUT_OUTPUT)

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

#ifdef __cplusplus
}
#endif

#endif /* XGRID_INPUT_H */
