/*
 * XGrid core-side input recording and replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The recorder samples the four XGDI pad records that the core actually reads.
 * A sample is written only when a pad changes, together with the QEMU virtual
 * time and the guest frame number. Replay feeds those samples back at the same
 * virtual times, so pause, frame step and fast-forward keep the recorded
 * timeline. The shell only chooses the file and asks the core to start or
 * stop; the recorded stream and the picture stay in the core.
 */

#ifndef XGRID_INPUT_RECORD_H
#define XGRID_INPUT_RECORD_H

#include <stdbool.h>
#include <stdint.h>

#include "xgrid-input.h"

#ifdef __cplusplus
extern "C" {
#endif

/** File magic, "XGIR" in little-endian order. */
#define XGRID_INPUT_RECORD_MAGIC 0x52494758u

/** Current input-recording file version. */
#define XGRID_INPUT_RECORD_VERSION 1u

/** Header size in bytes. */
#define XGRID_INPUT_RECORD_HEADER_SIZE 64u

/** One sample's size in bytes: virtual offset, frame number and four pads. */
#define XGRID_INPUT_RECORD_ENTRY_SIZE \
    (8u + 8u + XGRID_INPUT_INPUT * XGRID_INPUT_PADS)

/** Number of pads stored in every sample. */
#define XGRID_INPUT_RECORD_PADS XGRID_INPUT_PADS

/** Playback state: not running. */
#define XGRID_INPUT_PLAY_IDLE 0

/** Playback state: samples are being applied. */
#define XGRID_INPUT_PLAY_ACTIVE 1

/** Playback state: the last sample is held until the shell stops replay. */
#define XGRID_INPUT_PLAY_FINISHED 2

/**
 * Starts a recording to @p path.
 *
 * @param path      Destination file.
 * @param title_id  Running title ID, stored in the header for diagnostics.
 * @return True when the header and first sample were written.
 */
bool xgrid_input_record_start(const char *path, uint32_t title_id);

/** Stops and finalizes the recording, if any. */
void xgrid_input_record_stop(void);

/** Returns true while a recording is active. */
bool xgrid_input_record_active(void);

/** Returns the number of samples written by the active or last recording. */
uint64_t xgrid_input_record_entries(void);

/**
 * Observes one pad state returned to the guest. The recorder writes a sample
 * when any pad changed. Called from the core's input read path.
 */
void xgrid_input_record_observe(int pad, uint32_t buttons, int32_t lx,
                                int32_t ly, int32_t rx, int32_t ry, int32_t lt,
                                int32_t rt);

/**
 * Starts a replay from @p path.
 *
 * @return True when the header and first sample are valid.
 */
bool xgrid_input_play_start(const char *path);

/** Stops the replay and releases its file. */
void xgrid_input_play_stop(void);

/** Returns the replay state (XGRID_INPUT_PLAY_*). */
int xgrid_input_play_state(void);

/** Returns the guest frame number of the last applied sample. */
uint64_t xgrid_input_play_frame(void);

/**
 * Reads one pad from the active replay. Returns false when no replay is
 * active, so the caller falls back to the shell's live input section.
 */
bool xgrid_input_play_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                           int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt);

/** Returns the last recording or replay error, or an empty string. */
const char *xgrid_input_record_error(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_INPUT_RECORD_H */
