/*
 * XGrid core-side input recording and replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The recorder samples the four XGDI pad records that the core actually reads.
 * A sample is written only when a pad changes, together with the QEMU virtual
 * time and the guest frame number. Replay feeds those samples back at the same
 * guest frames, so pause, frame step and fast-forward keep the recorded
 * timeline. The shell only chooses the file and asks the core to start or
 * stop; the recorded stream and the picture stay in the core.
 */

#ifndef XGRID_INPUT_RECORD_H
#define XGRID_INPUT_RECORD_H

#include <stdbool.h>
#include <stdint.h>

#include "xgrid-input.h"

/*
 * Replay applies samples by guest frame number (relative to the session's
 * starting frame), not by wall-clock or virtual-clock time. That keeps input
 * alignment identical at 1x, fast-forward and after host scheduling jitter.
 */

#ifdef __cplusplus
extern "C" {
#endif

/** File magic, "XGIR" in little-endian order. */
#define XGRID_INPUT_RECORD_MAGIC 0x52494758u

/** Current input-recording file version. */
#define XGRID_INPUT_RECORD_VERSION 2u

/** Header size in bytes for version 2. */
#define XGRID_INPUT_RECORD_HEADER_SIZE 128u

/** Legacy version 1 files remain readable. */
#define XGRID_INPUT_RECORD_LEGACY_VERSION 1u
#define XGRID_INPUT_RECORD_LEGACY_HEADER_SIZE 64u

/** Metadata capacity in a version 2 header. */
#define XGRID_INPUT_RECORD_CORE_VERSION_SIZE 16u
#define XGRID_INPUT_RECORD_CORE_COMMIT_SIZE 48u

/** Shell-to-core pad words stored per pad in a recording sample. */
#define XGRID_INPUT_RECORD_PAD_BYTES 32u

/** One sample's size in bytes: virtual offset, frame number and four pads. */
#define XGRID_INPUT_RECORD_ENTRY_SIZE \
    (8u + 8u + XGRID_INPUT_RECORD_PAD_BYTES * XGRID_INPUT_PADS)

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
 * A version 2 recording stores the core build and the guest RAM hash at
 * recording start. Playback refuses a recording from another core build, a
 * different title or a machine whose RAM does not match the recorded state.
 *
 * @param path      Recording path.
 * @param title_id  Current title ID, or 0 when unknown.
 * @return True when the header, metadata and first sample are valid.
 */
bool xgrid_input_play_start(const char *path, uint32_t title_id);

/**
 * Starts a rerecord session from @p old_path.
 *
 * The old recording is replayed for @p target_frame guest frames from the
 * current state. At that point live input replaces the replay and is recorded
 * to @p new_path, starting a new tail recording at frame zero.
 */
bool xgrid_input_rerecord_start(const char *old_path, const char *new_path,
                                uint64_t target_frame, uint32_t title_id);

/**
 * Starts a replay that pauses the machine once @p stop_frame guest frames
 * have elapsed. Used for timeline scrubbing and deterministic checks.
 */
bool xgrid_input_play_until(const char *path, uint32_t title_id,
                            uint64_t stop_frame);

/**
 * Advances the rerecord/seek replay. Called from the input read path and
 * periodically from the render loop so it does not depend on guest pad polls.
 */
void xgrid_input_rerecord_tick(void);

/** Stops the replay and releases its file. */
void xgrid_input_play_stop(void);

/** Returns the replay state (XGRID_INPUT_PLAY_*). */
int xgrid_input_play_state(void);

/** Returns the guest frame number of the last applied sample. */
uint64_t xgrid_input_play_frame(void);

/** Returns the recorded virtual-time offset of the last applied sample. */
uint64_t xgrid_input_play_offset(void);

/** Returns the virtual time elapsed since replay started. */
uint64_t xgrid_input_play_elapsed(void);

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
