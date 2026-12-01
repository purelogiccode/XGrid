/*
 * QEMU Windows Audio Session API (WASAPI) audio driver
 *
 * Copyright (c) 2026 XGrid contributors
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in
 * all copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
 * THE SOFTWARE.
 */

#define INITGUID
#include "qemu/osdep.h"
#include "qemu/audio.h"
#include "qemu/module.h"
#include "qapi/error.h"
#include "qemu/error-report.h"

#define AUDIO_CAP "wasapi"
#include "audio_int.h"

#define COBJMACROS
#include <windows.h>
#include <mmreg.h>
#include <mmsystem.h>
#include <ksmedia.h>
#include <objbase.h>
#include <audioclient.h>
#include <mmdeviceapi.h>

/* 20 ms; shared mode also accepts the device period. */
#define WASAPI_BUFFER_DURATION (20 * 10000)

typedef struct Wasapi {
    IMMDeviceEnumerator *enumerator;
    IMMDevice *device;
    IAudioClient *client;
    bool exclusive;
    bool com_initialized;
    AudioFormat format;
    int freq;
    int channels;
} Wasapi;

typedef struct WasapiVoiceOut {
    HWVoiceOut hw;
    IAudioRenderClient *render;
    UINT32 buffer_frames;
    bool started;
    uint64_t underruns;
    Wasapi *s;
} WasapiVoiceOut;

static void wasapi_logerr(HRESULT hr, const char *fmt, ...)
{
    va_list ap;
    char *message;

    va_start(ap, fmt);
    message = g_strdup_vprintf(fmt, ap);
    va_end(ap);

    dolog("%s (0x%08lx)\n", message, (unsigned long)hr);
    g_free(message);
}

static WAVEFORMATEXTENSIBLE *wasapi_create_format(Wasapi *s,
                                                  struct audsettings *as,
                                                  Error **errp)
{
    WAVEFORMATEXTENSIBLE *wfx;

    if (as->fmt != AUDIO_FORMAT_S16) {
        error_setg(errp, "WASAPI supports 16-bit signed PCM, not format %d",
                   as->fmt);
        return NULL;
    }

    wfx = g_new0(WAVEFORMATEXTENSIBLE, 1);
    wfx->Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    wfx->Format.nChannels = as->nchannels;
    wfx->Format.nSamplesPerSec = as->freq;
    wfx->Format.wBitsPerSample = 16;
    wfx->Format.nBlockAlign = wfx->Format.nChannels * 2;
    wfx->Format.nAvgBytesPerSec =
        wfx->Format.nSamplesPerSec * wfx->Format.nBlockAlign;
    wfx->Format.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
    wfx->Samples.wValidBitsPerSample = 16;
    wfx->dwChannelMask = as->nchannels == 2
        ? SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT
        : 0;
    wfx->SubFormat = KSDATAFORMAT_SUBTYPE_PCM;

    s->format = as->fmt;
    s->freq = as->freq;
    s->channels = as->nchannels;
    return wfx;
}

static int wasapi_initialize_client(Wasapi *s, struct audsettings *as,
                                    bool exclusive, Error **errp)
{
    WAVEFORMATEXTENSIBLE *wfx;
    AUDCLNT_SHAREMODE share_mode;
    DWORD flags;
    REFERENCE_TIME period;
    HRESULT hr;

    wfx = wasapi_create_format(s, as, errp);
    if (wfx == NULL) {
        return -1;
    }

    share_mode = exclusive ? AUDCLNT_SHAREMODE_EXCLUSIVE
                           : AUDCLNT_SHAREMODE_SHARED;
    flags = exclusive ? 0
        : AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
          | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    period = exclusive ? WASAPI_BUFFER_DURATION : 0;

    hr = IAudioClient_Initialize(s->client, share_mode, flags,
                                 WASAPI_BUFFER_DURATION, period,
                                 &wfx->Format, NULL);
    g_free(wfx);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not initialize the %s stream",
                      exclusive ? "exclusive" : "shared");
        if (exclusive && (hr == AUDCLNT_E_UNSUPPORTED_FORMAT ||
                          hr == AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED ||
                          hr == AUDCLNT_E_DEVICE_INVALIDATED)) {
            warn_report("WASAPI exclusive mode unavailable; using shared mode");
            return wasapi_initialize_client(s, as, false, errp);
        }
        error_setg(errp, "WASAPI could not initialize the audio client");
        return -1;
    }

    s->exclusive = exclusive;
    return 0;
}

static void wasapi_audio_fini(void *opaque);

static void *wasapi_audio_init(Audiodev *dev, Error **errp)
{
    AudiodevWasapiOptions *wo;
    Wasapi *s = g_new0(Wasapi, 1);
    HRESULT hr;
    const char *device_id = NULL;

    assert(dev->driver == AUDIODEV_DRIVER_WASAPI);
    wo = &dev->u.wasapi;

    hr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    if (FAILED(hr)) {
        if (hr != RPC_E_CHANGED_MODE) {
            wasapi_logerr(hr, "could not initialize COM");
            error_setg(errp, "WASAPI could not initialize COM");
            g_free(s);
            return NULL;
        }
        warn_report("WASAPI runs on a thread with a different COM apartment");
    } else {
        s->com_initialized = true;
    }

    hr = CoCreateInstance(&CLSID_MMDeviceEnumerator, NULL, CLSCTX_ALL,
                          &IID_IMMDeviceEnumerator, (void **)&s->enumerator);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not create the audio device enumerator");
        error_setg(errp, "WASAPI could not create the device enumerator");
        goto fail;
    }

    device_id = wo->device;
    if (device_id != NULL && device_id[0] != '\0') {
        gunichar2 *wide = g_utf8_to_utf16(device_id, -1, NULL, NULL, NULL);
        if (wide != NULL) {
            hr = IMMDeviceEnumerator_GetDevice(s->enumerator,
                                               (LPCWSTR)wide, &s->device);
            g_free(wide);
            if (FAILED(hr)) {
                warn_report("WASAPI endpoint unavailable; using the default device");
                s->device = NULL;
            }
        }
    }

    if (s->device == NULL) {
        hr = IMMDeviceEnumerator_GetDefaultAudioEndpoint(
            s->enumerator, eRender, eConsole, &s->device);
        if (FAILED(hr)) {
            hr = IMMDeviceEnumerator_GetDefaultAudioEndpoint(
                s->enumerator, eRender, eMultimedia, &s->device);
        }
        if (FAILED(hr)) {
            /*
             * A headless host or a machine with no speakers still needs to
             * run the guest. Keep the driver alive without a client so the
             * mixer discards its output instead of aborting the launch.
             */
            wasapi_logerr(hr, "no audio output endpoint is available");
            warn_report("WASAPI found no audio output endpoint; audio will be discarded");
            return s;
        }
    }

    hr = IMMDevice_Activate(s->device, &IID_IAudioClient, CLSCTX_ALL, NULL,
                            (void **)&s->client);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not activate the audio client");
        error_setg(errp, "WASAPI could not activate the audio client");
        goto fail;
    }

    return s;

fail:
    wasapi_audio_fini(s);
    return NULL;
}

static void wasapi_audio_fini(void *opaque)
{
    Wasapi *s = opaque;

    if (s == NULL) {
        return;
    }

    if (s->client != NULL) {
        IAudioClient_Release(s->client);
        s->client = NULL;
    }
    if (s->device != NULL) {
        IMMDevice_Release(s->device);
        s->device = NULL;
    }
    if (s->enumerator != NULL) {
        IMMDeviceEnumerator_Release(s->enumerator);
        s->enumerator = NULL;
    }
    if (s->com_initialized) {
        CoUninitialize();
    }
    g_free(s);
}

static int wasapi_init_out(HWVoiceOut *hw, struct audsettings *as,
                           void *drv_opaque)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;
    Wasapi *s = drv_opaque;
    Error *err = NULL;
    HRESULT hr;

    audio_pcm_init_info(&hw->info, as);

    w->s = s;
    w->started = false;

    if (s->client == NULL) {
        /* No endpoint: accept the voice and discard everything written. */
        hw->samples = 1024;
        hw->size_emul = hw->samples * hw->info.bytes_per_frame;
        w->buffer_frames = hw->samples;
        dolog("wasapi: no output endpoint; audio is discarded\n");
        return 0;
    }

    if (wasapi_initialize_client(s, as, false, &err) < 0) {
        error_report_err(err);
        return -1;
    }

    hr = IAudioClient_GetBufferSize(s->client, &w->buffer_frames);
    if (FAILED(hr) || w->buffer_frames == 0) {
        wasapi_logerr(hr, "could not read the audio buffer size");
        return -1;
    }

    hr = IAudioClient_GetService(s->client, &IID_IAudioRenderClient,
                                 (void **)&w->render);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not obtain the render client");
        return -1;
    }

    hw->samples = w->buffer_frames;
    hw->size_emul = w->buffer_frames * hw->info.bytes_per_frame;
    dolog("wasapi: %s %d Hz, %d channels, %u frames per buffer\n",
          s->exclusive ? "exclusive" : "shared", as->freq, as->nchannels,
          w->buffer_frames);
    return 0;
}

static void wasapi_fini_out(HWVoiceOut *hw)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;

    if (w->s != NULL && w->s->client != NULL && w->started) {
        IAudioClient_Stop(w->s->client);
        IAudioClient_Reset(w->s->client);
        w->started = false;
    }
    if (w->render != NULL) {
        IAudioRenderClient_Release(w->render);
        w->render = NULL;
    }
}

static void wasapi_enable_out(HWVoiceOut *hw, bool enable)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;
    Wasapi *s = w->s;
    HRESULT hr;

    if (s == NULL || s->client == NULL) {
        return;
    }

    if (enable) {
        if (w->started) {
            return;
        }

        /* Start from silence so the first callback is not an underrun. */
        if (w->render != NULL) {
            BYTE *data;
            hr = IAudioRenderClient_GetBuffer(w->render, w->buffer_frames,
                                              &data);
            if (SUCCEEDED(hr)) {
                memset(data, 0, w->buffer_frames * hw->info.bytes_per_frame);
                IAudioRenderClient_ReleaseBuffer(w->render, w->buffer_frames,
                                                 0);
            }
        }

        hr = IAudioClient_Start(s->client);
        if (FAILED(hr)) {
            wasapi_logerr(hr, "could not start audio playback");
            return;
        }
        w->started = true;
    } else if (w->started) {
        hr = IAudioClient_Stop(s->client);
        if (FAILED(hr)) {
            wasapi_logerr(hr, "could not stop audio playback");
        }
        IAudioClient_Reset(s->client);
        w->started = false;
    }
}

static size_t wasapi_buffer_get_free(HWVoiceOut *hw)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;
    UINT32 padding;
    HRESULT hr;

    if (w->s == NULL || w->s->client == NULL) {
        return 0;
    }

    hr = IAudioClient_GetCurrentPadding(w->s->client, &padding);
    if (FAILED(hr)) {
        return 0;
    }

    if (padding >= w->buffer_frames) {
        return 0;
    }

    return (w->buffer_frames - padding) * hw->info.bytes_per_frame;
}

static void *wasapi_get_buffer_out(HWVoiceOut *hw, size_t *size)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;
    UINT32 padding;
    size_t frames;
    BYTE *data;
    HRESULT hr;

    if (w->s == NULL || w->s->client == NULL || w->render == NULL) {
        *size = 0;
        return NULL;
    }

    hr = IAudioClient_GetCurrentPadding(w->s->client, &padding);
    if (FAILED(hr) || padding >= w->buffer_frames) {
        *size = 0;
        return NULL;
    }

    frames = MIN(*size / hw->info.bytes_per_frame,
                 (size_t)(w->buffer_frames - padding));
    if (frames == 0) {
        *size = 0;
        return NULL;
    }

    hr = IAudioRenderClient_GetBuffer(w->render, (UINT32)frames, &data);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not obtain a render buffer");
        *size = 0;
        return NULL;
    }

    if (padding == 0 && w->started) {
        w->underruns++;
        if (w->underruns == 1 || w->underruns % 100 == 0) {
            warn_report("WASAPI underrun (%" PRIu64 " total)",
                        w->underruns);
        }
    }

    *size = frames * hw->info.bytes_per_frame;
    return data;
}

static size_t wasapi_put_buffer_out(HWVoiceOut *hw, void *buf, size_t len)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;
    size_t frames = len / hw->info.bytes_per_frame;
    HRESULT hr;

    if (w->render == NULL || frames == 0) {
        return 0;
    }

    hr = IAudioRenderClient_ReleaseBuffer(w->render, (UINT32)frames, 0);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not release a render buffer");
        return 0;
    }

    return frames * hw->info.bytes_per_frame;
}

static struct audio_pcm_ops wasapi_pcm_ops = {
    .init_out = wasapi_init_out,
    .fini_out = wasapi_fini_out,
    .write = audio_generic_write,
    .buffer_get_free = wasapi_buffer_get_free,
    .get_buffer_out = wasapi_get_buffer_out,
    .put_buffer_out = wasapi_put_buffer_out,
    .enable_out = wasapi_enable_out,
};

static struct audio_driver wasapi_audio_driver = {
    .name = "wasapi",
    .init = wasapi_audio_init,
    .fini = wasapi_audio_fini,
    .pcm_ops = &wasapi_pcm_ops,
    .max_voices_out = 1,
    .max_voices_in = 0,
    .voice_size_out = sizeof(WasapiVoiceOut),
    .voice_size_in = 0,
};

static void register_audio_wasapi(void)
{
    audio_driver_register(&wasapi_audio_driver);
}

type_init(register_audio_wasapi);
