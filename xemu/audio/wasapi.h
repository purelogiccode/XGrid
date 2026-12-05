/*
 * XGrid WASAPI audio statistics.
 *
 * SPDX-License-Identifier: MIT
 *
 * The shell reads these counters through the core ABI. They describe the
 * selected WASAPI voice; no audio samples cross this interface.
 */

#ifndef XGRID_AUDIO_WASAPI_H
#define XGRID_AUDIO_WASAPI_H

#include <stdbool.h>
#include <stdint.h>

typedef enum WasapiAudioMode {
    WASAPI_AUDIO_NONE = 0,
    WASAPI_AUDIO_SHARED = 1,
    WASAPI_AUDIO_EXCLUSIVE = 2,
    WASAPI_AUDIO_SILENT = 3,
} WasapiAudioMode;

typedef struct WasapiAudioStats {
    bool active;
    WasapiAudioMode mode;
    uint32_t buffer_frames;
    uint32_t frequency;
    uint32_t padding_frames;
    uint32_t period_frames;
    uint64_t underruns;
} WasapiAudioStats;

/** Fills @p stats from the running WASAPI voice. */
bool wasapi_audio_get_stats(WasapiAudioStats *stats);

/**
 * Re-resolves the WASAPI output endpoint without restarting the console.
 *
 * Used by the AUDIO command after the host default device changes. Returns
 * false when no WASAPI voice is active or the endpoint could not be reopened.
 */
bool wasapi_audio_reopen(void);

#endif /* XGRID_AUDIO_WASAPI_H */
