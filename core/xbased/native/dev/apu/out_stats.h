/*
 * xbased native core - snapshot of the APU output ring for the front end.
 * XGrid addition (GPL-3.0-or-later); see core/xbased-patches/0036-audio-stats-snapshot.md.
 */
#ifndef NATIVE_DEV_APU_OUT_STATS_H
#define NATIVE_DEV_APU_OUT_STATS_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct NcAudioStats {
    bool active;            /* the run's output ring is live */
    int channels;           /* 2 or 6 */
    uint32_t buffer_frames; /* ring capacity, in sample frames */
    uint32_t queued_frames; /* frames queued for the device */
    uint32_t period_frames; /* frames handed to one device callback */
    uint64_t underruns;     /* callbacks that came up short since the run started */
} NcAudioStats;

/* Fills out with the live output ring's counters, or zeros when idle. */
void nc_audio_get_stats(NcAudioStats *out);

#ifdef __cplusplus
}
#endif

#endif /* NATIVE_DEV_APU_OUT_STATS_H */
