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

    if (d->monitor.audio_voice == NULL) {
        return;
    }

    AUD_set_volume_out_lr(d->monitor.audio_voice, false, volume, volume);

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

        size_t written = AUD_write(d->monitor.audio_voice, frame,
                                   sizeof(frame));
        if (written < sizeof(frame)) {
            d->monitor.audio_dropped +=
                (sizeof(frame) - written) / (sizeof(int16_t) * 2);
            break;
        }
        avail -= (int)written;
    }
}

void mcpx_apu_monitor_init(MCPXAPUState *d, Error **errp)
{
    struct audsettings settings = {
        .freq = 48000,
        .nchannels = 2,
        .fmt = AUDIO_FORMAT_S16,
        .endianness = 0,
    };

    d->monitor.stream = NULL;
    d->monitor.audio_be = NULL;
    d->monitor.audio_voice = NULL;
    d->monitor.audio_head = 0;
    d->monitor.audio_tail = 0;
    d->monitor.audio_dropped = 0;
    qemu_mutex_init(&d->monitor.audio_lock);

    /*
     * Feed the selected QEMU backend from the APU mix. The host stream below
     * stays as a pacing clock and, if the QEMU voice cannot open, as the
     * audio fallback.
     */
    Error *audio_err = NULL;
    d->monitor.audio_be = audio_get_default_audio_be(&audio_err);
    if (d->monitor.audio_be != NULL) {
        d->monitor.audio_voice = AUD_open_out(
            d->monitor.audio_be, NULL, "mcpx-apu", d,
            monitor_audio_callback, &settings);
        if (d->monitor.audio_voice != NULL) {
            uint8_t volume = monitor_audio_volume();
            AUD_set_volume_out_lr(d->monitor.audio_voice, false, volume,
                                  volume);
            AUD_set_active_out(d->monitor.audio_voice, true);
        } else {
            warn_report("APU monitor could not open the QEMU audio voice");
        }
    } else if (audio_err != NULL) {
        warn_report_err(audio_err);
    }

    char error[256];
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
    const char *driver = audio_get_default_driver_name();
    bool sink_is_silent = driver != NULL &&
        (strcmp(driver, "none") == 0 || strcmp(driver, "wav") == 0);
    d->monitor.muted = d->monitor.audio_voice != NULL || sink_is_silent;

    xgrid_host_audio_resume(d->monitor.stream);
}

void mcpx_apu_monitor_finalize(MCPXAPUState *d)
{
    if (d->monitor.audio_voice != NULL) {
        AUD_set_active_out(d->monitor.audio_voice, false);
        AUD_close_out(d->monitor.audio_be, d->monitor.audio_voice);
        d->monitor.audio_voice = NULL;
    }
    d->monitor.audio_be = NULL;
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
     * The same mixed buffer feeds the recorder's audio track. It is captured
     * even when no host audio device opened, so headless recordings keep
     * their sound.
     */
    xgrid_record_audio_write(&d->monitor.frame_buf[0][0],
                             sizeof(d->monitor.frame_buf) /
                                 (sizeof(int16_t) * 2));

    if (d->monitor.audio_voice != NULL) {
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
