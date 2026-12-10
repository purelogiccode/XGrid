/*
 * XGrid host audio streams.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <limits.h>
#include <SDL3/SDL.h>

#include "xgrid-host-audio.h"

struct XGridHostAudioStream {
    SDL_AudioStream *stream;
    SDL_AudioDeviceID device;
    SDL_AudioSpec spec;
};

static void set_error(char *error, size_t error_size, const char *what,
                      const char *detail)
{
    if (error == NULL || error_size == 0) {
        return;
    }

    if (detail != NULL && detail[0] != '\0') {
        snprintf(error, error_size, "%s: %s", what, detail);
    } else {
        snprintf(error, error_size, "%s", what);
    }
}

XGridHostAudioStream *xgrid_host_audio_open(XGridHostAudioDirection direction,
                                            int channels, int sample_rate,
                                            char *error, size_t error_size)
{
    if (channels <= 0 || sample_rate <= 0) {
        set_error(error, error_size, "invalid host audio format", NULL);
        return NULL;
    }

    if (!SDL_InitSubSystem(SDL_INIT_AUDIO)) {
        set_error(error, error_size, "SDL_Init failed", SDL_GetError());
        return NULL;
    }

    SDL_AudioSpec spec = {
        .format = SDL_AUDIO_S16LE,
        .channels = channels,
        .freq = sample_rate,
    };

    SDL_AudioDeviceID device =
        direction == XGRID_HOST_AUDIO_CAPTURE
            ? SDL_AUDIO_DEVICE_DEFAULT_RECORDING
            : SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK;
    SDL_AudioStream *stream =
        SDL_OpenAudioDeviceStream(device, &spec, NULL, NULL);
    if (stream == NULL) {
        set_error(error, error_size,
                  direction == XGRID_HOST_AUDIO_CAPTURE
                      ? "SDL capture stream failed"
                      : "SDL playback stream failed",
                  SDL_GetError());
        return NULL;
    }

    XGridHostAudioStream *result = g_new0(XGridHostAudioStream, 1);
    result->stream = stream;
    result->device = SDL_GetAudioStreamDevice(stream);
    result->spec = spec;
    return result;
}

void xgrid_host_audio_close(XGridHostAudioStream *stream)
{
    if (stream == NULL) {
        return;
    }

    if (stream->stream != NULL) {
        SDL_DestroyAudioStream(stream->stream);
    }
    g_free(stream);
}

bool xgrid_host_audio_set_format(XGridHostAudioStream *stream, int channels,
                                 int sample_rate)
{
    if (stream == NULL || channels <= 0 || sample_rate <= 0) {
        return false;
    }

    stream->spec.channels = channels;
    stream->spec.freq = sample_rate;
    return SDL_SetAudioStreamFormat(stream->stream, &stream->spec,
                                    &stream->spec);
}

bool xgrid_host_audio_resume(XGridHostAudioStream *stream)
{
    return stream != NULL && SDL_ResumeAudioStreamDevice(stream->stream);
}

bool xgrid_host_audio_pause(XGridHostAudioStream *stream)
{
    return stream != NULL && SDL_PauseAudioStreamDevice(stream->stream);
}

bool xgrid_host_audio_write(XGridHostAudioStream *stream, const void *data,
                            size_t size)
{
    if (stream == NULL || data == NULL || size == 0 || size > INT_MAX) {
        return false;
    }

    return SDL_PutAudioStreamData(stream->stream, data, (int)size);
}

int xgrid_host_audio_queued(XGridHostAudioStream *stream)
{
    return stream != NULL ? SDL_GetAudioStreamQueued(stream->stream) : -1;
}

int xgrid_host_audio_available(XGridHostAudioStream *stream)
{
    return stream != NULL ? SDL_GetAudioStreamAvailable(stream->stream) : 0;
}

int xgrid_host_audio_read(XGridHostAudioStream *stream, void *data,
                          size_t size)
{
    if (stream == NULL || data == NULL || size == 0 || size > INT_MAX) {
        return -1;
    }

    return SDL_GetAudioStreamData(stream->stream, data, (int)size);
}

bool xgrid_host_audio_clear(XGridHostAudioStream *stream)
{
    return stream != NULL && SDL_ClearAudioStream(stream->stream);
}

bool xgrid_host_audio_set_gain(XGridHostAudioStream *stream, float gain)
{
    return stream != NULL && SDL_SetAudioStreamGain(stream->stream, gain);
}

int xgrid_host_audio_device_buffer_frames(XGridHostAudioStream *stream)
{
    if (stream == NULL || stream->device == 0) {
        return 0;
    }

    SDL_AudioSpec device_spec;
    int frames = 0;
    if (!SDL_GetAudioDeviceFormat(stream->device, &device_spec, &frames)) {
        return 0;
    }

    return frames;
}
