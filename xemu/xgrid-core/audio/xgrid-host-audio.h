/*
 * XGrid host audio streams.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The QEMU mixer and its device backends stay the emulated audio path. This
 * module is the host-side stream interface used by pieces that are not QEMU
 * audio devices: the APU monitor pacing clock and the Xbox Live Communicator
 * headset. Keeping the host API here means hw/ does not include SDL.
 */

#ifndef XGRID_HOST_AUDIO_H
#define XGRID_HOST_AUDIO_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/** Opaque host audio stream. */
typedef struct XGridHostAudioStream XGridHostAudioStream;

/** Stream direction. */
typedef enum XGridHostAudioDirection {
    XGRID_HOST_AUDIO_PLAYBACK = 0,
    XGRID_HOST_AUDIO_CAPTURE = 1,
} XGridHostAudioDirection;

/**
 * Opens a host playback or capture stream.
 *
 * @param direction Playback or capture.
 * @param channels Channel count.
 * @param sample_rate Sample rate in Hz.
 * @param error Receives a human-readable failure message.
 * @param error_size Size of @p error.
 * @return The stream, or NULL on failure.
 */
XGridHostAudioStream *xgrid_host_audio_open(XGridHostAudioDirection direction,
                                            int channels, int sample_rate,
                                            char *error, size_t error_size);

/** Closes a host stream. Safe with NULL. */
void xgrid_host_audio_close(XGridHostAudioStream *stream);

/** Changes the stream format. */
bool xgrid_host_audio_set_format(XGridHostAudioStream *stream, int channels,
                                 int sample_rate);

/** Resumes or pauses the host device. */
bool xgrid_host_audio_resume(XGridHostAudioStream *stream);
bool xgrid_host_audio_pause(XGridHostAudioStream *stream);

/** Queues playback samples. */
bool xgrid_host_audio_write(XGridHostAudioStream *stream, const void *data,
                            size_t size);

/** Returns the number of playback samples queued, or -1 when unavailable. */
int xgrid_host_audio_queued(XGridHostAudioStream *stream);

/** Returns the number of capture samples available. */
int xgrid_host_audio_available(XGridHostAudioStream *stream);

/** Reads capture samples. */
int xgrid_host_audio_read(XGridHostAudioStream *stream, void *data,
                          size_t size);

/** Discards queued samples. */
bool xgrid_host_audio_clear(XGridHostAudioStream *stream);

/** Sets the playback gain. */
bool xgrid_host_audio_set_gain(XGridHostAudioStream *stream, float gain);

/** Returns the device buffer size in frames, or 0 when unavailable. */
int xgrid_host_audio_device_buffer_frames(XGridHostAudioStream *stream);

#endif /* XGRID_HOST_AUDIO_H */
