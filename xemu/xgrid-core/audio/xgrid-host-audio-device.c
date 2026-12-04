/*
 * XGrid host audio device.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qemu/audio.h"

#include "xgrid-core/audio/xgrid-host-audio-device.h"

struct XGridHostAudioDevice {
    AudioBackend *be;
    SWVoiceOut *voice;
};

static void set_error(char *error, size_t error_size, const char *message)
{
    if (error != NULL && error_size != 0) {
        snprintf(error, error_size, "%s", message);
    }
}

XGridHostAudioDevice *xgrid_host_audio_device_open(
    const char *name, int sample_rate, int channels,
    XGridHostAudioDeviceCallback callback, void *opaque, char *error,
    size_t error_size)
{
    Error *err = NULL;

    if (sample_rate <= 0 || channels <= 0) {
        set_error(error, error_size, "invalid host audio format");
        return NULL;
    }

    AudioBackend *be = audio_get_default_audio_be(&err);
    if (be == NULL) {
        set_error(error, error_size,
                  err != NULL ? error_get_pretty(err)
                              : "no default audio backend");
        error_free(err);
        return NULL;
    }

    struct audsettings settings = {
        .freq = sample_rate,
        .nchannels = channels,
        .fmt = AUDIO_FORMAT_S16,
        .endianness = 0,
    };

    SWVoiceOut *voice =
        AUD_open_out(be, NULL, name, opaque, callback, &settings);
    if (voice == NULL) {
        set_error(error, error_size, "the host audio backend rejected the voice");
        return NULL;
    }

    XGridHostAudioDevice *device = g_new0(XGridHostAudioDevice, 1);
    device->be = be;
    device->voice = voice;
    return device;
}

void xgrid_host_audio_device_close(XGridHostAudioDevice *device)
{
    if (device == NULL) {
        return;
    }

    AUD_close_out(device->be, device->voice);
    g_free(device);
}

size_t xgrid_host_audio_device_write(XGridHostAudioDevice *device,
                                     const void *data, size_t size)
{
    if (device == NULL || data == NULL || size == 0) {
        return 0;
    }

    return AUD_write(device->voice, (void *)data, size);
}

void xgrid_host_audio_device_set_volume(XGridHostAudioDevice *device,
                                        uint8_t left, uint8_t right)
{
    if (device != NULL) {
        AUD_set_volume_out_lr(device->voice, false, left, right);
    }
}

void xgrid_host_audio_device_set_active(XGridHostAudioDevice *device,
                                        bool active)
{
    if (device != NULL) {
        AUD_set_active_out(device->voice, active);
    }
}

const char *xgrid_host_audio_device_driver_name(void)
{
    const char *name = audio_get_default_driver_name();
    return name != NULL ? name : "";
}
