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
#include "wasapi.h"

#define COBJMACROS
#include <windows.h>
#include <mmreg.h>
#include <mmsystem.h>
#include <ksmedia.h>
#include <objbase.h>
#include <audioclient.h>
#include <mmdeviceapi.h>

/*
 * The shared endpoint uses this as the requested buffer duration. 20 ms was
 * too tight for a TCG guest that can hold the main loop: a delayed mix tick
 * drained the endpoint before the next refill. 50 ms keeps playback stable
 * while remaining below the range where menu sounds feel late.
 */
#define WASAPI_BUFFER_DURATION (50 * 10000)

typedef struct Wasapi {
    IMMDeviceEnumerator *enumerator;
    IMMDevice *device;
    IAudioClient *client;
    struct WasapiNotify *notify;
    char *device_id;
    bool exclusive;
    bool com_initialized;
    int device_changed;
    uint32_t latency_us;
    uint32_t period_frames;
    bool low_latency;
    HANDLE event;
    AudioFormat format;
    int freq;
    int channels;
} Wasapi;

typedef struct WasapiVoiceOut {
    HWVoiceOut hw;
    IAudioRenderClient *render;
    UINT32 buffer_frames;
    bool started;
    /* The first fill after start is primed silence, not a playback underrun. */
    bool warmup;
    uint64_t underruns;
    struct audsettings settings;
    Wasapi *s;
} WasapiVoiceOut;

static WasapiVoiceOut *wasapi_voice;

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

typedef struct WasapiNotify {
    IMMNotificationClientVtbl *lpVtbl;
    LONG refs;
    Wasapi *owner;
} WasapiNotify;

static void wasapi_note_device_change(WasapiNotify *notify)
{
    if (notify != NULL && notify->owner != NULL) {
        qatomic_set(&notify->owner->device_changed, 1);
    }
}

static HRESULT STDMETHODCALLTYPE wasapi_notify_query_interface(
    IMMNotificationClient *iface, REFIID riid, void **object)
{
    if (object == NULL) {
        return E_POINTER;
    }

    if (IsEqualIID(riid, &IID_IUnknown) ||
        IsEqualIID(riid, &IID_IMMNotificationClient)) {
        *object = iface;
        iface->lpVtbl->AddRef(iface);
        return S_OK;
    }

    *object = NULL;
    return E_NOINTERFACE;
}

static ULONG STDMETHODCALLTYPE wasapi_notify_add_ref(
    IMMNotificationClient *iface)
{
    WasapiNotify *notify = (WasapiNotify *)iface;
    return (ULONG)InterlockedIncrement(&notify->refs);
}

static ULONG STDMETHODCALLTYPE wasapi_notify_release(
    IMMNotificationClient *iface)
{
    WasapiNotify *notify = (WasapiNotify *)iface;
    LONG refs = InterlockedDecrement(&notify->refs);
    if (refs == 0) {
        g_free(notify);
    }
    return (ULONG)refs;
}

static HRESULT STDMETHODCALLTYPE wasapi_notify_device_state(
    IMMNotificationClient *iface, LPCWSTR device_id, DWORD new_state)
{
    (void)device_id;
    (void)new_state;
    wasapi_note_device_change((WasapiNotify *)iface);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE wasapi_notify_device_added(
    IMMNotificationClient *iface, LPCWSTR device_id)
{
    (void)device_id;
    wasapi_note_device_change((WasapiNotify *)iface);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE wasapi_notify_device_removed(
    IMMNotificationClient *iface, LPCWSTR device_id)
{
    (void)device_id;
    wasapi_note_device_change((WasapiNotify *)iface);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE wasapi_notify_default_device(
    IMMNotificationClient *iface, EDataFlow flow, ERole role,
    LPCWSTR default_device_id)
{
    (void)role;
    (void)default_device_id;
    if (flow == eRender) {
        wasapi_note_device_change((WasapiNotify *)iface);
    }
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE wasapi_notify_property_changed(
    IMMNotificationClient *iface, LPCWSTR device_id,
    const PROPERTYKEY key)
{
    (void)iface;
    (void)device_id;
    (void)key;
    return S_OK;
}

static const IMMNotificationClientVtbl wasapi_notify_vtbl = {
    .QueryInterface = wasapi_notify_query_interface,
    .AddRef = wasapi_notify_add_ref,
    .Release = wasapi_notify_release,
    .OnDeviceStateChanged = wasapi_notify_device_state,
    .OnDeviceAdded = wasapi_notify_device_added,
    .OnDeviceRemoved = wasapi_notify_device_removed,
    .OnDefaultDeviceChanged = wasapi_notify_default_device,
    .OnPropertyValueChanged = wasapi_notify_property_changed,
};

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
    if (as->nchannels == 6) {
        wfx->dwChannelMask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT |
                             SPEAKER_FRONT_CENTER | SPEAKER_LOW_FREQUENCY |
                             SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT;
    } else if (as->nchannels == 2) {
        wfx->dwChannelMask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT;
    } else {
        wfx->dwChannelMask = 0;
    }
    wfx->SubFormat = KSDATAFORMAT_SUBTYPE_PCM;

    s->format = as->fmt;
    s->freq = as->freq;
    s->channels = as->nchannels;
    return wfx;
}

static void wasapi_close_event(Wasapi *s)
{
    if (s->event != NULL) {
        CloseHandle(s->event);
        s->event = NULL;
    }
    s->low_latency = false;
    s->period_frames = 0;
}

static bool wasapi_reactivate_client(Wasapi *s)
{
    HRESULT hr;

    if (s->client != NULL) {
        IAudioClient_Release(s->client);
        s->client = NULL;
    }

    hr = IMMDevice_Activate(s->device, &IID_IAudioClient, CLSCTX_ALL, NULL,
                            (void **)&s->client);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not reactivate the audio client");
        return false;
    }
    return true;
}

/*
 * Tries the Windows 10 shared-mode low-latency engine. Returns 1 when the
 * stream is initialized with the event callback, 0 when the endpoint does not
 * support the path (the client is still uninitialized), and -1 when the attempt
 * touched the client and the caller must reactivate it before the fallback.
 */
static int wasapi_try_low_latency(Wasapi *s, WAVEFORMATEXTENSIBLE *wfx,
                                  bool exclusive)
{
    IAudioClient3 *client3 = NULL;
    UINT32 default_period = 0;
    UINT32 fundamental = 0;
    UINT32 min_period = 0;
    UINT32 max_period = 0;
    UINT32 requested;
    uint64_t wanted;
    HANDLE event;
    HRESULT hr;

    if (s->latency_us == 0 || exclusive || s->client == NULL) {
        return 0;
    }

    hr = IAudioClient_QueryInterface(s->client, &IID_IAudioClient3,
                                     (void **)&client3);
    if (FAILED(hr) || client3 == NULL) {
        return 0;
    }

    hr = IAudioClient3_GetSharedModeEnginePeriod(
        client3, &wfx->Format, &default_period, &fundamental, &min_period,
        &max_period);
    if (FAILED(hr)) {
        IAudioClient3_Release(client3);
        return 0;
    }

    wanted = ((uint64_t)s->latency_us * (uint64_t)s->freq + 500000u) / 1000000u;
    requested = wanted > UINT32_MAX ? UINT32_MAX : (UINT32)wanted;
    if (requested < min_period) {
        requested = min_period;
    }
    if (requested > max_period) {
        requested = max_period;
    }
    if (fundamental > 1) {
        UINT32 rounded =
            ((requested + fundamental - 1) / fundamental) * fundamental;

        if (rounded <= max_period) {
            requested = rounded;
        }
    }

    event = CreateEventW(NULL, FALSE, FALSE, NULL);
    if (event == NULL) {
        IAudioClient3_Release(client3);
        return 0;
    }

    hr = IAudioClient3_InitializeSharedAudioStream(
        client3,
        AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
            AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
            AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
        requested, &wfx->Format, NULL);
    IAudioClient3_Release(client3);
    if (FAILED(hr)) {
        wasapi_logerr(
            hr, "shared-mode low latency unavailable; using the default buffer");
        CloseHandle(event);
        /* Initialization may have touched the client; reactivate it. */
        return -1;
    }

    hr = IAudioClient_SetEventHandle(s->client, event);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not attach the low-latency event");
        CloseHandle(event);
        return -1;
    }

    s->event = event;
    s->low_latency = true;
    s->period_frames = requested;
    (void)default_period;
    dolog("wasapi: low-latency shared stream, %u frames (%.1f ms, default %u)\n",
          requested, requested * 1000.0 / (double)s->freq, default_period);
    return 1;
}

static int wasapi_initialize_client(Wasapi *s, struct audsettings *as,
                                    bool exclusive, Error **errp)
{
    WAVEFORMATEXTENSIBLE *wfx;
    AUDCLNT_SHAREMODE share_mode;
    DWORD flags;
    REFERENCE_TIME period;
    HRESULT hr;

    if (!exclusive && as->nchannels > 2) {
        WAVEFORMATEX *mix = NULL;
        if (SUCCEEDED(IAudioClient_GetMixFormat(s->client, &mix)) &&
            mix != NULL) {
            int endpoint_channels = mix->nChannels;
            CoTaskMemFree(mix);
            if (endpoint_channels < as->nchannels) {
                error_setg(errp,
                           "WASAPI endpoint mixes %d channels; %d-channel "
                           "output needs a matching endpoint",
                           endpoint_channels, as->nchannels);
                return -1;
            }
        }
    }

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

    if (!exclusive) {
        int low = wasapi_try_low_latency(s, wfx, exclusive);

        if (low > 0) {
            g_free(wfx);
            s->exclusive = false;
            return 0;
        }
        if (low < 0 && !wasapi_reactivate_client(s)) {
            g_free(wfx);
            error_setg(errp, "WASAPI could not reactivate the audio client");
            return -1;
        }
    }

    hr = IAudioClient_Initialize(s->client, share_mode, flags,
                                 WASAPI_BUFFER_DURATION, period,
                                 &wfx->Format, NULL);
    g_free(wfx);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not initialize the %s stream",
                      exclusive ? "exclusive" : "shared");
        if (exclusive && (hr == AUDCLNT_E_UNSUPPORTED_FORMAT ||
                          hr == AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED ||
                          hr == AUDCLNT_E_DEVICE_INVALIDATED ||
                          hr == AUDCLNT_E_BUFDURATION_PERIOD_NOT_EQUAL ||
                          hr == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED ||
                          hr == AUDCLNT_E_INVALID_DEVICE_PERIOD)) {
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

/*
 * Resolves and activates the configured endpoint, falling back to the system
 * default and finally to a silent driver. Returns 0 with a client, 1 when no
 * endpoint exists (audio is discarded) and -1 on a hard activation error.
 */
static int wasapi_open_device(Wasapi *s, Error **errp)
{
    HRESULT hr;

    if (s->device != NULL) {
        IMMDevice_Release(s->device);
        s->device = NULL;
    }

    if (s->device_id != NULL && s->device_id[0] != '\0') {
        gunichar2 *wide = g_utf8_to_utf16(s->device_id, -1, NULL, NULL, NULL);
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
            wasapi_logerr(hr, "no audio output endpoint is available");
            warn_report("WASAPI found no audio output endpoint; audio will be discarded");
            return 1;
        }
    }

    LPWSTR endpoint_id = NULL;
    if (SUCCEEDED(IMMDevice_GetId(s->device, &endpoint_id)) &&
        endpoint_id != NULL) {
        gchar *utf8 = g_utf16_to_utf8((const gunichar2 *)endpoint_id, -1,
                                      NULL, NULL, NULL);
        if (utf8 != NULL) {
            dolog("wasapi: endpoint %s\n", utf8);
            g_free(utf8);
        }
        CoTaskMemFree(endpoint_id);
    }

    hr = IMMDevice_Activate(s->device, &IID_IAudioClient, CLSCTX_ALL, NULL,
                            (void **)&s->client);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not activate the audio client");
        error_setg(errp, "WASAPI could not activate the audio client");
        return -1;
    }

    return 0;
}

static void *wasapi_audio_init(Audiodev *dev, Error **errp)
{
    AudiodevWasapiOptions *wo;
    Wasapi *s = g_new0(Wasapi, 1);
    HRESULT hr;
    int opened;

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

    WasapiNotify *notify = g_new0(WasapiNotify, 1);
    notify->lpVtbl = (IMMNotificationClientVtbl *)&wasapi_notify_vtbl;
    notify->refs = 1;
    notify->owner = s;
    s->notify = notify;
    hr = IMMDeviceEnumerator_RegisterEndpointNotificationCallback(
        s->enumerator, (IMMNotificationClient *)notify);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not watch the audio endpoints");
        notify->lpVtbl->Release((IMMNotificationClient *)notify);
        s->notify = NULL;
    }

    s->device_id = g_strdup(wo->device);
    s->latency_us = wo->has_latency ? wo->latency : 0;
    if (s->latency_us != 0 &&
        (s->latency_us < 5000 || s->latency_us > 200000)) {
        warn_report("WASAPI latency %u us is out of range; using the default",
                    s->latency_us);
        s->latency_us = 0;
    }
    opened = wasapi_open_device(s, errp);
    if (opened < 0) {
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

    if (s->notify != NULL) {
        if (s->enumerator != NULL) {
            IMMDeviceEnumerator_UnregisterEndpointNotificationCallback(
                s->enumerator, (IMMNotificationClient *)s->notify);
        }
        s->notify->lpVtbl->Release((IMMNotificationClient *)s->notify);
        s->notify = NULL;
    }
    if (s->client != NULL) {
        IAudioClient_Release(s->client);
        s->client = NULL;
    }
    wasapi_close_event(s);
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
    g_free(s->device_id);
    g_free(s);
}

static void wasapi_close_client(WasapiVoiceOut *w)
{
    Wasapi *s = w->s;

    if (w->render != NULL) {
        IAudioRenderClient_Release(w->render);
        w->render = NULL;
    }
    if (s->client != NULL) {
        if (w->started) {
            IAudioClient_Stop(s->client);
        }
        IAudioClient_Reset(s->client);
        IAudioClient_Release(s->client);
        s->client = NULL;
    }
    wasapi_close_event(s);
    if (s->device != NULL) {
        IMMDevice_Release(s->device);
        s->device = NULL;
    }
    w->started = false;
}

/*
 * Re-resolves the endpoint after a device change. If the host has no endpoint
 * left the voice keeps running silently; the next notification can reopen it.
 */
static bool wasapi_reopen_out(WasapiVoiceOut *w)
{
    Wasapi *s = w->s;
    Error *err = NULL;
    HRESULT hr;
    bool was_started = w->started;

    qatomic_set(&s->device_changed, 0);
    wasapi_close_client(w);

    int opened = wasapi_open_device(s, &err);
    if (opened > 0) {
        warn_report("WASAPI lost its endpoint; audio will be discarded");
        return false;
    }
    if (opened < 0) {
        error_report_err(err);
        return false;
    }

    if (wasapi_initialize_client(s, &w->settings, false, &err) < 0) {
        error_report_err(err);
        wasapi_close_client(w);
        return false;
    }

    hr = IAudioClient_GetBufferSize(s->client, &w->buffer_frames);
    if (FAILED(hr) || w->buffer_frames == 0) {
        wasapi_logerr(hr, "could not read the audio buffer size");
        wasapi_close_client(w);
        return false;
    }

    hr = IAudioClient_GetService(s->client, &IID_IAudioRenderClient,
                                 (void **)&w->render);
    if (FAILED(hr)) {
        wasapi_logerr(hr, "could not obtain the render client");
        wasapi_close_client(w);
        return false;
    }

    w->hw.samples = w->buffer_frames;
    w->hw.size_emul = w->buffer_frames * w->hw.info.bytes_per_frame;

    if (was_started) {
        hr = IAudioClient_Start(s->client);
        if (FAILED(hr)) {
            wasapi_logerr(hr, "could not restart audio playback");
        } else {
            w->started = true;
        }
    }

    dolog("wasapi: endpoint reopened (%s, %u frames)\n",
          s->exclusive ? "exclusive" : "shared", w->buffer_frames);
    return true;
}

static bool wasapi_has_client(WasapiVoiceOut *w)
{
    if (w->s == NULL) {
        return false;
    }

    if (qatomic_read(&w->s->device_changed)) {
        wasapi_reopen_out(w);
    }

    return w->s->client != NULL;
}

static int wasapi_init_out(HWVoiceOut *hw, struct audsettings *as,
                           void *drv_opaque)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;
    Wasapi *s = drv_opaque;
    Error *err = NULL;
    HRESULT hr;

    audio_pcm_init_info(&hw->info, as);
    w->settings = *as;

    w->s = s;
    w->started = false;

    if (!wasapi_has_client(w)) {
        /* No endpoint: accept the voice and discard everything written. */
        hw->samples = 1024;
        hw->size_emul = hw->samples * hw->info.bytes_per_frame;
        w->buffer_frames = hw->samples;
        wasapi_voice = w;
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
    wasapi_voice = w;
    dolog("wasapi: %s %d Hz, %d channels, %u frames (%.1f ms per buffer)\n",
          s->exclusive ? "exclusive" : "shared", as->freq, as->nchannels,
          w->buffer_frames,
          w->buffer_frames * 1000.0 / (double)as->freq);
    return 0;
}

static void wasapi_fini_out(HWVoiceOut *hw)
{
    WasapiVoiceOut *w = (WasapiVoiceOut *)hw;

    if (wasapi_voice == w) {
        wasapi_voice = NULL;
    }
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

    if (!wasapi_has_client(w)) {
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

        w->warmup = true;
        hr = IAudioClient_Start(s->client);
        if (FAILED(hr)) {
            if (hr == AUDCLNT_E_DEVICE_INVALIDATED) {
                qatomic_set(&s->device_changed, 1);
                wasapi_reopen_out(w);
                return;
            }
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

    if (!wasapi_has_client(w)) {
        return 0;
    }

    hr = IAudioClient_GetCurrentPadding(w->s->client, &padding);
    if (FAILED(hr)) {
        if (hr == AUDCLNT_E_DEVICE_INVALIDATED) {
            qatomic_set(&w->s->device_changed, 1);
            wasapi_reopen_out(w);
        }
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

    if (!wasapi_has_client(w) || w->render == NULL) {
        *size = 0;
        return NULL;
    }

    hr = IAudioClient_GetCurrentPadding(w->s->client, &padding);
    if (FAILED(hr)) {
        if (hr == AUDCLNT_E_DEVICE_INVALIDATED) {
            qatomic_set(&w->s->device_changed, 1);
            wasapi_reopen_out(w);
        }
        *size = 0;
        return NULL;
    }
    if (padding >= w->buffer_frames) {
        *size = 0;
        return NULL;
    }

    /*
     * The low-latency stream signals its event once per engine period. Refill
     * on that signal; if it has not fired and the buffer is still more than
     * half full, leave it alone. The APU audio timer remains the safety net for
     * a missed signal, so a stalled event cannot drain the endpoint.
     */
    if (w->s->event != NULL &&
        WaitForSingleObject(w->s->event, 0) != WAIT_OBJECT_0 &&
        padding > w->buffer_frames / 2) {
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
        if (hr == AUDCLNT_E_DEVICE_INVALIDATED) {
            qatomic_set(&w->s->device_changed, 1);
            wasapi_reopen_out(w);
        } else {
            wasapi_logerr(hr, "could not obtain a render buffer");
        }
        *size = 0;
        return NULL;
    }

    if (padding == 0 && w->started) {
        if (w->warmup) {
            /*
             * The endpoint may drain the initial silence before the mixer's
             * first tick. That is startup latency, not a playback underrun;
             * count it only after the first real fill.
             */
            w->warmup = false;
        } else {
            uint64_t underruns = qatomic_add_fetch(&w->underruns, 1);
            if (underruns == 1 || underruns % 100 == 0) {
                warn_report("WASAPI underrun (%" PRIu64 " total)",
                            underruns);
            }
        }
    } else if (w->started) {
        w->warmup = false;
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
        if (hr == AUDCLNT_E_DEVICE_INVALIDATED) {
            qatomic_set(&w->s->device_changed, 1);
        } else {
            wasapi_logerr(hr, "could not release a render buffer");
        }
        return 0;
    }

    return frames * hw->info.bytes_per_frame;
}

/*
 * Re-resolves the output endpoint on demand. The notification client does the
 * same when Windows reports a device change; the AUDIO command lets the shell
 * ask for it explicitly after the user picks a new default device.
 */
bool wasapi_audio_reopen(void)
{
    WasapiVoiceOut *w = wasapi_voice;

    if (w == NULL || w->s == NULL) {
        return false;
    }

    return wasapi_reopen_out(w);
}

bool wasapi_audio_get_stats(WasapiAudioStats *stats)
{
    WasapiVoiceOut *w = wasapi_voice;
    UINT32 padding = 0;

    if (stats == NULL) {
        return false;
    }

    memset(stats, 0, sizeof(*stats));
    if (w == NULL || w->s == NULL) {
        return false;
    }

    stats->active = true;
    stats->buffer_frames = w->buffer_frames;
    stats->frequency = (uint32_t)MAX(0, w->settings.freq);
    stats->period_frames = w->s->period_frames;
    stats->underruns = qatomic_read(&w->underruns);

    if (w->s->client == NULL) {
        stats->mode = WASAPI_AUDIO_SILENT;
        return true;
    }

    stats->mode = w->s->exclusive ? WASAPI_AUDIO_EXCLUSIVE
                                  : WASAPI_AUDIO_SHARED;
    if (SUCCEEDED(IAudioClient_GetCurrentPadding(w->s->client, &padding))) {
        stats->padding_frames = padding;
    }
    return true;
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
