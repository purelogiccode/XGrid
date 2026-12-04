/*
 * XGrid host audio device.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The APU monitor's guest mix uses this interface instead of calling the QEMU
 * audio backend directly. The QEMU mixer and its WASAPI/DirectSound/SDL/WAV
 * drivers stay behind it.
 */

#ifndef XGRID_HOST_AUDIO_DEVICE_H
#define XGRID_HOST_AUDIO_DEVICE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/** Opaque host audio output device. */
typedef struct XGridHostAudioDevice XGridHostAudioDevice;

/** Called when the backend has room for more samples. */
typedef void (*XGridHostAudioDeviceCallback)(void *opaque, int available);

/**
 * Opens the default host output device through the QEMU audio backend.
 *
 * @param name Voice name for logs.
 * @param sample_rate Sample rate in Hz.
 * @param channels Channel count.
 * @param callback Drain callback, or NULL.
 * @param opaque Callback opaque.
 * @param error Receives a failure message.
 * @param error_size Size of @p error.
 * @return The device, or NULL when no backend/device is available.
 */
XGridHostAudioDevice *xgrid_host_audio_device_open(
    const char *name, int sample_rate, int channels,
    XGridHostAudioDeviceCallback callback, void *opaque, char *error,
    size_t error_size);

/** Closes the device. Safe with NULL. */
void xgrid_host_audio_device_close(XGridHostAudioDevice *device);

/** Writes samples to the backend; returns bytes accepted. */
size_t xgrid_host_audio_device_write(XGridHostAudioDevice *device,
                                     const void *data, size_t size);

/** Sets the backend voice volume (0..255). */
void xgrid_host_audio_device_set_volume(XGridHostAudioDevice *device,
                                        uint8_t left, uint8_t right);

/** Enables or disables the backend voice. */
void xgrid_host_audio_device_set_active(XGridHostAudioDevice *device,
                                        bool active);

/** Returns the selected backend driver name, or an empty string. */
const char *xgrid_host_audio_device_driver_name(void);

#endif /* XGRID_HOST_AUDIO_DEVICE_H */
