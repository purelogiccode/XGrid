/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - host audio device
 * selection and stream reopen state. See xgrid2_audio.h.
 */
#ifndef XGRID2_AUDIO_H
#define XGRID2_AUDIO_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_AUDIO_DEVICE_MAX 255

/** The selected SDL playback device name, or empty for the system default. */
typedef struct Xgrid2Audio {
    char device[XGRID2_AUDIO_DEVICE_MAX + 1];
} Xgrid2Audio;

/** Callbacks from the audio state to the running xbased output. */
typedef struct Xgrid2AudioHost {
    /** Applies a device name to subsequent output opens (empty = default). */
    void (*set_device)(const char *name, void *context);
    /** Rebuilds the running output stream on the selected device. */
    bool (*reopen)(void *context);
    /** Applies the output gain (0-1) to the running stream. */
    void (*set_volume)(float volume, void *context);
    void *context;
} Xgrid2AudioHost;

/** Seeds the state from a --audio-device value (invalid values are ignored). */
void xgrid2_audio_init(Xgrid2Audio *audio, const char *device);

/** Returns whether a device name is valid for SDL device selection. */
bool xgrid2_audio_device_valid(const char *device);

/** Returns the selected device name, or an empty string for the default. */
const char *xgrid2_audio_device(const Xgrid2Audio *audio);

/**
 * Stores a validated device name and tells the host to use it for subsequent
 * output opens. Returns false for an invalid name without changing state.
 */
bool xgrid2_audio_set_device(Xgrid2Audio *audio, const char *name,
                             const Xgrid2AudioHost *host);

/** Clears the selected device back to the system default. */
bool xgrid2_audio_clear_device(Xgrid2Audio *audio,
                               const Xgrid2AudioHost *host);

/** Rebuilds the running output stream through the host callback. */
bool xgrid2_audio_reopen(const Xgrid2AudioHost *host);

/** Applies a validated 0-1 output gain through the host callback. */
bool xgrid2_audio_set_volume(const Xgrid2AudioHost *host, float volume);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_AUDIO_H */
