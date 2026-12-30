/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - video recording.
 *
 * Core2 records its own game picture as MJPEG AVI 1.0 with 48 kHz stereo PCM
 * audio. Frames come from xbased's game-only JPEG capture path (through the
 * host callbacks below) and audio comes from the APU's raw recording spool;
 * the shell only chooses the path, rate, quality and encoder preference.
 */
#ifndef XGRID2_RECORD_H
#define XGRID2_RECORD_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_RECORD_MAX_FPS 120u
#define XGRID2_RECORD_AUDIO_RATE 48000u

/* Host hooks for presenter capture and APU audio capture. */
typedef struct Xgrid2RecordCaptureOps {
    /* Requests a JPEG game-picture capture at path. Returns true when the
     * presenter accepted it; the caller polls for completion. */
    bool (*request)(const char *path, int quality, void *context);
    /* Returns 1 when written, -1 on failure (why filled), 0 while pending. */
    int (*poll)(const char *path, char *why, size_t why_size, void *context);
    /* Called when an outstanding request has been collected or abandoned. */
    void (*release)(void *context);
    /* Starts raw 48 kHz stereo PCM capture at path. */
    void (*audio_start)(const char *path, void *context);
    /* Stops and closes the PCM capture started above. */
    void (*audio_stop)(void *context);
} Xgrid2RecordCaptureOps;

/** Installs the host hooks. Call once before the control channel starts. */
void xgrid2_record_configure(const Xgrid2RecordCaptureOps *ops,
                             void *context);

/** Finalizes any active recording at shutdown and releases resources. */
void xgrid2_record_shutdown(void);

/** Starts a recording. Returns false and sets the error on bad arguments. */
bool xgrid2_record_start(const char *path, int fps, int quality,
                         int encoder_preference);

/** Requests a stop. The main loop finalizes the file on its next ticks. */
void xgrid2_record_stop(void);

/** Returns true while a recording is active (status 1). */
bool xgrid2_record_active(void);

/** Copies the last recording error, or an empty string. */
void xgrid2_record_error_copy(char *out, size_t size);

/** Returns the recording file extension ("avi"). */
const char *xgrid2_record_extension(void);

/** Returns the active recording encoder ("mjpeg"). */
const char *xgrid2_record_encoder(void);

/**
 * Advances the recording state machine on the main loop. Requests/collects
 * captures, appends frames, and finalizes a stopped or failed recording.
 */
void xgrid2_record_tick(uint64_t now_ns);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_RECORD_H */
