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

static uint8_t monitor_audio_volume(void)
{
    double limit = fmax(0.0, fmin(g_config.audio.volume_limit, 1.0));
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
    int16_t frame[MONITOR_AUDIO_SAMPLES][2];
    uint8_t volume = monitor_audio_volume();

    if (d->monitor.audio_device == NULL) {
        return;
    }

    xgrid_host_audio_device_set_volume(d->monitor.audio_device, volume, volume);

    while (avail >= (int)sizeof(frame)) {
        qemu_mutex_lock(&d->monitor.audio_lock);
        if (d->monitor.audio_head == d->monitor.audio_tail) {
            qemu_mutex_unlock(&d->monitor.audio_lock);
            break;
        }
        memcpy(frame, d->monitor.audio_ring[d->monitor.audio_tail],
               sizeof(frame));
        d->monitor.audio_tail =
            (d->monitor.audio_tail + 1) % MONITOR_AUDIO_RING;
        qemu_mutex_unlock(&d->monitor.audio_lock);

        size_t written = xgrid_host_audio_device_write(d->monitor.audio_device,
                                                       frame, sizeof(frame));
        if (written < sizeof(frame)) {
            d->monitor.audio_dropped +=
                (sizeof(frame) - written) / (sizeof(int16_t) * 2);
            break;
        }
        avail -= (int)written;
    }

    /*
     * An empty ring is silence, not a reason to leave the endpoint dry. The
     * APU thread only queues frames it produced; without this fill a quiet
     * guest drains the host buffer and every resume looks like an underrun.
     */
    if (avail >= (int)sizeof(frame)) {
        memset(frame, 0, sizeof(frame));
        while (avail >= (int)sizeof(frame)) {
            size_t written = xgrid_host_audio_device_write(
                d->monitor.audio_device, frame, sizeof(frame));
            if (written < sizeof(frame)) {
                break;
            }
            avail -= (int)written;
        }
    }
}

void mcpx_apu_monitor_init(MCPXAPUState *d, Error **errp)
{
    d->monitor.stream = NULL;
    d->monitor.audio_device = NULL;
    d->monitor.audio_head = 0;
    d->monitor.audio_tail = 0;
    d->monitor.audio_dropped = 0;
    qemu_mutex_init(&d->monitor.audio_lock);

    /*
     * Feed the selected QEMU backend from the APU mix. The host stream below
     * stays as a pacing clock and, if the host device cannot open, as the
     * audio fallback.
     */
    char error[256];
    d->monitor.audio_device = xgrid_host_audio_device_open(
        "mcpx-apu", 48000, 2, monitor_audio_callback, d, error, sizeof(error));
    if (d->monitor.audio_device == NULL) {
        warn_report("APU monitor host audio device unavailable: %s", error);
    }

    d->monitor.stream = xgrid_host_audio_open(
        XGRID_HOST_AUDIO_PLAYBACK, 2, 48000, error, sizeof(error));
    if (d->monitor.stream == NULL) {
        error_setg(errp, "%s", error);
        return;
    }

    int dev_buf_frames =
        xgrid_host_audio_device_buffer_frames(d->monitor.stream);
    int dev_drain_bytes = dev_buf_frames * 2 * sizeof(int16_t);
    int frame_bytes = sizeof(d->monitor.frame_buf);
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

    xgrid_host_audio_resume(d->monitor.stream);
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

    /*
     * Fast-forward drives the APU at guest-virtual pace, which is faster than
     * the real-time host endpoint can play. Mute the host paths while scaled
     * instead of blocking the APU on their queue; the guest still observes the
     * accelerated frame counter, voices and notifiers.
     */
    if (cpus_get_virtual_clock_scale() > 1) {
        memset(d->monitor.frame_buf, 0, sizeof(d->monitor.frame_buf));
        xgrid_record_audio_write(&d->monitor.frame_buf[0][0],
                                 sizeof(d->monitor.frame_buf) /
                                     (sizeof(int16_t) * 2));
        return;
    }

    /*
     * The same mixed buffer feeds the recorder's audio track. It is captured
     * even when no host audio device opened, so headless recordings keep
     * their sound.
     */
    xgrid_record_audio_write(&d->monitor.frame_buf[0][0],
                             sizeof(d->monitor.frame_buf) /
                                 (sizeof(int16_t) * 2));

    if (d->monitor.audio_device != NULL) {
        qemu_mutex_lock(&d->monitor.audio_lock);
        unsigned int next =
            (d->monitor.audio_head + 1) % MONITOR_AUDIO_RING;
        if (next == d->monitor.audio_tail) {
            d->monitor.audio_dropped += MONITOR_AUDIO_SAMPLES;
        } else {
            memcpy(d->monitor.audio_ring[d->monitor.audio_head],
                   d->monitor.frame_buf, sizeof(d->monitor.frame_buf));
            d->monitor.audio_head = next;
        }
        qemu_mutex_unlock(&d->monitor.audio_lock);
    }

    if (d->monitor.stream) {
        float vu = d->monitor.muted ? 0.0f :
            pow(fmax(0.0, fmin(g_config.audio.volume_limit, 1.0)), M_E);
        xgrid_host_audio_set_gain(d->monitor.stream, vu);
        xgrid_host_audio_write(d->monitor.stream, d->monitor.frame_buf,
                               sizeof(d->monitor.frame_buf));
    }

    memset(d->monitor.frame_buf, 0, sizeof(d->monitor.frame_buf));
}
