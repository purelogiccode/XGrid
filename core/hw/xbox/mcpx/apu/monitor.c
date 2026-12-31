/*
 * QEMU MCPX Audio Processing Unit implementation
 *
 * Copyright (c) 2019-2025 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include "apu_int.h"
#include "qemu/error-report.h"
#include "system/cpu-timers.h"

#include "../../../../xgrid-core/record/xgrid-record.h"

#define MONITOR_AUDIO_SAMPLES 256
#define MONITOR_AUDIO_RING 32
#define MONITOR_MAX_CHANNELS 6

static double monitor_volume_limit(void)
{
    float limit = 0.0f;

    __atomic_load(&g_config.audio.volume_limit, &limit, __ATOMIC_RELAXED);
    return (double)limit;
}

static uint8_t monitor_audio_volume(void)
{
    double limit = fmax(0.0, fmin(monitor_volume_limit(), 1.0));
    double scaled = pow(limit, M_E) * 255.0;

    if (scaled <= 0.0) {
        return 0;
    }
    if (scaled >= 255.0) {
        return 255;
    }
    return (uint8_t)(scaled + 0.5);
}

/*
 * QEMU audio calls this on the main loop when the backend has room for more
 * samples. The APU thread only fills the ring; the voice itself stays owned by
 * the main loop.
 */
static void monitor_audio_callback(void *opaque, int avail)
{
    MCPXAPUState *d = opaque;
    int16_t frame[MONITOR_AUDIO_SAMPLES * MONITOR_MAX_CHANNELS];
    int channels = d->monitor.channels > 0 ? d->monitor.channels : 2;
    size_t frame_bytes =
        (size_t)MONITOR_AUDIO_SAMPLES * channels * sizeof(int16_t);
    uint8_t volume = monitor_audio_volume();

    if (d->monitor.audio_device == NULL) {
        return;
    }

    xgrid_host_audio_device_set_volume(d->monitor.audio_device, volume,
                                       volume);

    while (avail >= (int)frame_bytes) {
        qemu_mutex_lock(&d->monitor.audio_lock);
        if (d->monitor.audio_head == d->monitor.audio_tail) {
            qemu_mutex_unlock(&d->monitor.audio_lock);
            break;
        }
        memcpy(frame, d->monitor.audio_ring[d->monitor.audio_tail],
               frame_bytes);
        d->monitor.audio_tail =
            (d->monitor.audio_tail + 1) % MONITOR_AUDIO_RING;
        qemu_mutex_unlock(&d->monitor.audio_lock);

        size_t written = xgrid_host_audio_device_write(d->monitor.audio_device,
                                                       frame, frame_bytes);
        if (written < frame_bytes) {
            d->monitor.audio_dropped +=
                (frame_bytes - written) / (sizeof(int16_t) * channels);
            break;
        }
        avail -= (int)written;
    }

    /*
     * An empty ring is silence, not a reason to leave the endpoint dry. The
     * APU thread only queues frames it produced; without this fill a quiet
     * guest drains the host buffer and every resume looks like an underrun.
     */
    if (avail >= (int)frame_bytes) {
        memset(frame, 0, frame_bytes);
        while (avail >= (int)frame_bytes) {
            size_t written = xgrid_host_audio_device_write(
                d->monitor.audio_device, frame, frame_bytes);
            if (written < frame_bytes) {
                break;
            }
            avail -= (int)written;
        }
    }
}

void mcpx_apu_monitor_init(MCPXAPUState *d, Error **errp)
{
    d->monitor.channels = 2;
    d->monitor.stream = NULL;
    d->monitor.audio_device = NULL;
    d->monitor.audio_head = 0;
    d->monitor.audio_tail = 0;
    d->monitor.audio_dropped = 0;
    qemu_mutex_init(&d->monitor.audio_lock);

    /*
     * Feed the selected QEMU backend from the APU mix. The host stream below
     * stays as a pacing clock and, if the host device cannot open, as the
     * audio fallback. 5.1 asks for six channels and folds the APU's own mix
     * back to stereo if the selected backend or endpoint cannot take them.
     */
    int channels = g_config.audio.surround ? 6 : 2;
    char error[256] = "";

    if (channels == 6) {
        d->monitor.audio_device = xgrid_host_audio_device_open(
            "mcpx-apu", 48000, 6, monitor_audio_callback, d, error,
            sizeof(error));
        if (d->monitor.audio_device == NULL) {
            warn_report("APU monitor 5.1 host audio device unavailable (%s); "
                        "using stereo", error);
            channels = 2;
        }
    }
    if (channels == 2 && d->monitor.audio_device == NULL) {
        d->monitor.audio_device = xgrid_host_audio_device_open(
            "mcpx-apu", 48000, 2, monitor_audio_callback, d, error,
            sizeof(error));
        if (d->monitor.audio_device == NULL) {
            warn_report("APU monitor host audio device unavailable: %s",
                        error);
        }
    }

    d->monitor.stream = xgrid_host_audio_open(XGRID_HOST_AUDIO_PLAYBACK,
                                              channels, 48000, error,
                                              sizeof(error));
    if (d->monitor.stream == NULL && channels == 6) {
        /*
         * A host endpoint may accept only stereo even though the selected QEMU
         * backend can carry 5.1. Only fold to stereo when a stereo host stream
         * actually opens; a headless host with no SDL endpoint keeps 5.1 on the
         * QEMU backend (for example WAV capture).
         */
        XGridHostAudioStream *stereo_stream = xgrid_host_audio_open(
            XGRID_HOST_AUDIO_PLAYBACK, 2, 48000, error, sizeof(error));
        if (stereo_stream != NULL) {
            warn_report("APU monitor 5.1 host audio stream unavailable; "
                        "using stereo");
            if (d->monitor.audio_device != NULL) {
                xgrid_host_audio_device_set_active(d->monitor.audio_device,
                                                   false);
                xgrid_host_audio_device_close(d->monitor.audio_device);
                d->monitor.audio_device = NULL;
            }
            channels = 2;
            d->monitor.audio_device = xgrid_host_audio_device_open(
                "mcpx-apu", 48000, 2, monitor_audio_callback, d, error,
                sizeof(error));
            if (d->monitor.audio_device == NULL) {
                warn_report("APU monitor host audio device unavailable: %s",
                            error);
            }
            d->monitor.stream = stereo_stream;
        }
    }
    if (d->monitor.stream == NULL && d->monitor.audio_device == NULL) {
        error_setg(errp, "%s", error);
        return;
    }
    d->monitor.channels = channels;

    int dev_buf_frames =
        xgrid_host_audio_device_buffer_frames(d->monitor.stream);
    int dev_drain_bytes = dev_buf_frames * channels * sizeof(int16_t);
    int frame_bytes = MONITOR_AUDIO_SAMPLES * channels * sizeof(int16_t);
    int drain = MAX(dev_drain_bytes, frame_bytes);
    d->monitor.queued_bytes_low = drain;
    d->monitor.queued_bytes_high = 3 * drain;

    /*
     * When the QEMU voice carries the mix, the host stream is only a clock.
     * If the voice could not open, keep the old null/WAV silence rule.
     */
    const char *driver = xgrid_host_audio_device_driver_name();
    bool sink_is_silent = driver[0] != '\0' &&
        (strcmp(driver, "none") == 0 || strcmp(driver, "wav") == 0);
    d->monitor.muted = d->monitor.audio_device != NULL || sink_is_silent;
    if (d->monitor.audio_device != NULL) {
        uint8_t volume = monitor_audio_volume();
        xgrid_host_audio_device_set_volume(d->monitor.audio_device, volume,
                                           volume);
        xgrid_host_audio_device_set_active(d->monitor.audio_device, true);
    }

    if (d->monitor.stream != NULL) {
        xgrid_host_audio_resume(d->monitor.stream);
    }
}

void mcpx_apu_monitor_finalize(MCPXAPUState *d)
{
    if (d->monitor.audio_device != NULL) {
        xgrid_host_audio_device_set_active(d->monitor.audio_device, false);
        xgrid_host_audio_device_close(d->monitor.audio_device);
        d->monitor.audio_device = NULL;
    }
    qemu_mutex_destroy(&d->monitor.audio_lock);

    if (d->monitor.stream) {
        xgrid_host_audio_close(d->monitor.stream);
        d->monitor.stream = NULL;
    }
}

void mcpx_apu_monitor_frame(MCPXAPUState *d)
{
    if ((d->ep_frame_div + 1) % 8) {
        return;
    }

    int channels = d->monitor.channels > 0 ? d->monitor.channels : 2;
    const int16_t *out = channels == 6 ? &d->monitor.frame6_buf[0][0]
                                       : &d->monitor.frame_buf[0][0];
    size_t out_bytes =
        (size_t)MONITOR_AUDIO_SAMPLES * channels * sizeof(int16_t);

    /*
     * Fast-forward drives the APU at guest-virtual pace, which is faster than
     * the real-time host endpoint can play. Mute the host paths while scaled
     * instead of blocking the APU on their queue; the guest still observes the
     * accelerated frame counter, voices and notifiers.
     */
    if (cpus_get_virtual_clock_scale() > 1) {
        memset(d->monitor.frame_buf, 0, sizeof(d->monitor.frame_buf));
        if (channels == 6) {
            memset(d->monitor.frame6_buf, 0, sizeof(d->monitor.frame6_buf));
        }
        xgrid_record_audio_write(&d->monitor.frame_buf[0][0],
                                 MONITOR_AUDIO_SAMPLES);
        return;
    }

    /*
     * The same mixed buffer feeds the recorder's audio track. It is captured
     * even when no host audio device opened, so headless recordings keep
     * their sound.
     */
    xgrid_record_audio_write(&d->monitor.frame_buf[0][0],
                             MONITOR_AUDIO_SAMPLES);

    if (d->monitor.audio_device != NULL) {
        qemu_mutex_lock(&d->monitor.audio_lock);
        unsigned int next =
            (d->monitor.audio_head + 1) % MONITOR_AUDIO_RING;
        if (next == d->monitor.audio_tail) {
            d->monitor.audio_dropped += MONITOR_AUDIO_SAMPLES;
        } else {
            memcpy(d->monitor.audio_ring[d->monitor.audio_head], out,
                   out_bytes);
            d->monitor.audio_head = next;
        }
        qemu_mutex_unlock(&d->monitor.audio_lock);
    }

    if (d->monitor.stream) {
        double limit = monitor_volume_limit();
        float vu = d->monitor.muted ? 0.0f :
            pow(fmax(0.0, fmin(limit, 1.0)), M_E);
        xgrid_host_audio_set_gain(d->monitor.stream, vu);
        xgrid_host_audio_write(d->monitor.stream, out, out_bytes);
    }

    memset(d->monitor.frame_buf, 0, sizeof(d->monitor.frame_buf));
    if (channels == 6) {
        memset(d->monitor.frame6_buf, 0, sizeof(d->monitor.frame6_buf));
    }
}
