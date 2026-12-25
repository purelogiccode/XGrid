/*
 * XGrid core-side video recording and instant replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core captures its final composed picture and writes a video file. Builds
 * with x264 write H.264 in MP4; builds without it fall back to MJPEG AVI. A
 * second mode keeps the most recent encoded frames and audio in memory; saving
 * that ring writes the same container. The shell never receives the pixels or
 * audio samples.
 */

#ifndef XGRID_RECORD_H
#define XGRID_RECORD_H

#include <stdbool.h>
#include <stdint.h>

#include "../display/xgrid-frame-capture.h"
#include "xgrid-record-encoder.h"

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_RECORD_DEFAULT_FPS 60
#define XGRID_RECORD_DEFAULT_QUALITY 80
#define XGRID_REPLAY_DEFAULT_SECONDS 30
#define XGRID_REPLAY_MAX_SECONDS 120
#define XGRID_RECORD_MAX_FPS 120
#define XGRID_REPLAY_MAX_FRAMES 7200
#define XGRID_RECORD_AUDIO_RATE 48000
#define XGRID_RECORD_AUDIO_CHANNELS 2

/* Returns the container extension this build writes: "mp4" or "avi". */
const char *xgrid_record_file_extension(void);

/* Starts a live recording. The first frame fixes the dimensions. */
bool xgrid_record_start(const char *path, int fps, int quality);

/*
 * Starts a live recording with an encoder preference. AUTO probes hardware
 * encoders and falls back to x264; SOFTWARE forces x264; AV1 prefers hardware
 * AV1 and falls back to x264.
 */
bool xgrid_record_start_with_encoder(const char *path, int fps, int quality,
                                     XGridRecordEncoderPreference preference);

/* Returns the active encoder name ("x264", "nvenc", ...), or "none". */
const char *xgrid_record_encoder_name(void);

/* Stops and finalizes the live recording, if any. */
void xgrid_record_stop(void);

/* Returns true while a live recording is waiting for or writing frames. */
bool xgrid_record_is_active(void);

/*
 * Returns true when either live recording or the replay ring wants a frame
 * now. The rate limit is applied here so the caller only reads the picture
 * back when the sample will actually be encoded.
 */
bool xgrid_record_wants_frame(void);

/*
 * Adds one top-down RGB frame. Frames are rate-limited to the configured fps.
 * The replay ring, when active, keeps its own encoded copy.
 */
bool xgrid_record_add_frame(const uint8_t *rgb, int width, int height,
                            int64_t pts_us);

/*
 * Adds one asynchronous capture lease. Takes ownership of the lease in every
 * case: the worker acquires and releases it after encoding, or this call
 * releases it immediately when the frame is refused or dropped.
 */
bool xgrid_record_add_capture(const XGridFrameCapture *capture, int width,
                              int height, int64_t pts_us);

/*
 * Drops one frame sample that is due for live recording and/or replay and
 * advances its schedule to the next interval. The render loop calls this when
 * xgrid_record_wants_frame() is true but no capture could be started (for
 * example every readback slot is still in use); without it the caller would
 * keep forcing duplicate presentations until a slot frees.
 */
void xgrid_record_skip_frame(void);

/*
 * Feeds mixed APU audio to the active live recording and/or replay ring.
 * The format is always 48 kHz, stereo, signed 16-bit little-endian. The APU
 * thread calls this; it is safe when neither mode is active.
 */
void xgrid_record_audio_write(const int16_t *samples, int frames);

/* Starts or replaces the in-memory replay ring. */
bool xgrid_replay_start(int seconds, int fps, int quality);

/* Drops the replay ring and its buffered frames. */
void xgrid_replay_stop(void);

/* Returns true while the replay ring is collecting frames. */
bool xgrid_replay_is_active(void);

/* Returns the number of encoded frames currently in the replay ring. */
int xgrid_replay_frame_count(void);

/* Writes the replay ring using this build's container. The ring is kept. */
bool xgrid_replay_save(const char *path);

/* Returns the last recording/replay error, or an empty string. */
const char *xgrid_record_last_error(void);

/* Returns the encode queue depth and the dropped-frame count. */
void xgrid_record_queue_info(uint32_t *depth, uint64_t *dropped);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_RECORD_H */
