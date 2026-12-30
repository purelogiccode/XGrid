/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - input recording
 * and frame-aligned replay.
 *
 * The host samples the four-pad input stream it sends to the guest and writes
 * the same .xgin version 2 container as the primary core: a 128-byte header,
 * 144-byte changed-input samples keyed by guest frame and a virtual-time
 * offset kept for the timeline. Replay applies samples at the same guest
 * frames relative to its start frame; the shell only chooses the file.
 */
#ifndef XGRID2_INPUT_H
#define XGRID2_INPUT_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "xgrid-core/abi/xgrid-core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_INPUT_PADS 4u

/* Playback states, matching XGRID_CORE_INPUT_PLAY_*. */
#define XGRID2_INPUT_PLAY_IDLE 0
#define XGRID2_INPUT_PLAY_ACTIVE 1
#define XGRID2_INPUT_PLAY_FINISHED 2

typedef struct Xgrid2InputPad {
    uint32_t buttons;
    int32_t lx, ly, rx, ry, lt, rt;
} Xgrid2InputPad;

/** Sets the core version and commit strings stored in new recording headers. */
void xgrid2_input_configure(const char *core_version, const char *core_commit);

/** Closes any active recording/replay, finalizing the file header at exit. */
void xgrid2_input_shutdown(uint64_t frame, uint64_t now_ns);

bool xgrid2_input_record_start(const char *path, uint32_t title_id,
                               uint32_t state_hash, uint64_t frame,
                               uint64_t now_ns,
                               const Xgrid2InputPad pads[XGRID2_INPUT_PADS]);
void xgrid2_input_record_stop(uint64_t frame, uint64_t now_ns);
bool xgrid2_input_record_active(void);
uint64_t xgrid2_input_record_entries(void);
void xgrid2_input_observe_pad(unsigned pad, const Xgrid2InputPad *state,
                              uint64_t frame, uint64_t now_ns);

bool xgrid2_input_play_start(const char *path, uint32_t title_id,
                             uint32_t state_hash, uint64_t frame,
                             uint64_t now_ns);
bool xgrid2_input_play_until(const char *path, uint32_t title_id,
                             uint32_t state_hash, uint64_t frame,
                             uint64_t now_ns, uint64_t stop_frame);
bool xgrid2_input_rerecord_start(const char *old_path, const char *new_path,
                                 uint64_t target_frame, uint32_t title_id,
                                 uint32_t state_hash, uint64_t frame,
                                 uint64_t now_ns);
void xgrid2_input_play_stop(void);
int xgrid2_input_play_state(void);
uint64_t xgrid2_input_play_frame(void);
uint64_t xgrid2_input_play_offset(void);
uint64_t xgrid2_input_play_elapsed(uint64_t now_ns);

/** Reads the pads of the active replay; false when no replay is active. */
bool xgrid2_input_play_read(uint64_t frame,
                            Xgrid2InputPad pads[XGRID2_INPUT_PADS]);

/**
 * Advances bounded replay and rerecord requests. Returns true when the host
 * should pause the machine at this frame.
 */
bool xgrid2_input_tick(uint64_t frame, bool running, uint64_t now_ns);

/** Fills the 40-byte INPUT INFO payload. */
void xgrid2_input_info(XGridCoreInputInfo *info, uint64_t now_ns);

/** Copies the last recording/replay error, or an empty string. */
void xgrid2_input_error_copy(char *out, size_t size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_INPUT_H */
