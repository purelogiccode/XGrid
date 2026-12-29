/* public domain */

#include "qemu/osdep.h"

#define AUDIO_CAP "win-int"
#include <windows.h>
#include <mmreg.h>
#include <mmsystem.h>

#include "qemu/audio.h"
#include "audio_int.h"
#include "audio_win_int.h"

int waveformat_from_audio_settings (WAVEFORMATEX *wfx,
                                    struct audsettings *as)
{
    int bytes_per_sample;

    memset (wfx, 0, sizeof (*wfx));

    wfx->nChannels = as->nchannels;
    wfx->nSamplesPerSec = as->freq;
    wfx->cbSize = 0;

    switch (as->fmt) {
    case AUDIO_FORMAT_S8:
    case AUDIO_FORMAT_U8:
        wfx->wFormatTag = WAVE_FORMAT_PCM;
        wfx->wBitsPerSample = 8;
        bytes_per_sample = 1;
        break;

    case AUDIO_FORMAT_S16:
    case AUDIO_FORMAT_U16:
        wfx->wFormatTag = WAVE_FORMAT_PCM;
        wfx->wBitsPerSample = 16;
        bytes_per_sample = 2;
        break;

    case AUDIO_FORMAT_S32:
    case AUDIO_FORMAT_U32:
        wfx->wFormatTag = WAVE_FORMAT_PCM;
        wfx->wBitsPerSample = 32;
        bytes_per_sample = 4;
        break;

    case AUDIO_FORMAT_F32:
        wfx->wFormatTag = WAVE_FORMAT_IEEE_FLOAT;
        wfx->wBitsPerSample = 32;
        bytes_per_sample = 4;
        break;

    default:
        dolog("Internal logic error: Bad audio format %d\n", as->fmt);
        return -1;
    }

    wfx->nBlockAlign = (WORD)(as->nchannels * bytes_per_sample);
    wfx->nAvgBytesPerSec = (DWORD)as->freq * wfx->nBlockAlign;
    return 0;
}

static const GUID xgrid_pcm_subformat = {
    0x00000001, 0x0000, 0x0010,
    { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 }
};

int waveformat_ext_from_audio_settings (WAVEFORMATEXTENSIBLE *wfx,
                                        struct audsettings *as)
{
    memset(wfx, 0, sizeof(*wfx));
    if (waveformat_from_audio_settings(&wfx->Format, as)) {
        return -1;
    }
    if (as->nchannels > 2) {
        wfx->Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
        wfx->Format.cbSize = sizeof(*wfx) - sizeof(WAVEFORMATEX);
        wfx->Samples.wValidBitsPerSample = wfx->Format.wBitsPerSample;
        wfx->dwChannelMask = as->nchannels == 6
            ? SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT |
              SPEAKER_FRONT_CENTER | SPEAKER_LOW_FREQUENCY |
              SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT
            : 0;
        wfx->SubFormat = xgrid_pcm_subformat;
    }
    return 0;
}

int waveformat_to_audio_settings (WAVEFORMATEX *wfx,
                                  struct audsettings *as)
{
    if (!wfx->nSamplesPerSec) {
        dolog ("Invalid wave format, frequency is zero\n");
        return -1;
    }
    as->freq = wfx->nSamplesPerSec;

    switch (wfx->nChannels) {
    case 1:
        as->nchannels = 1;
        break;

    case 2:
        as->nchannels = 2;
        break;

    case 6:
        as->nchannels = 6;
        break;

    default:
        dolog (
            "Invalid wave format, number of channels is not 1, 2 or 6, but %d\n",
            wfx->nChannels
            );
        return -1;
    }

    if (wfx->wFormatTag == WAVE_FORMAT_PCM ||
        wfx->wFormatTag == WAVE_FORMAT_EXTENSIBLE) {
        switch (wfx->wBitsPerSample) {
        case 8:
            as->fmt = AUDIO_FORMAT_U8;
            break;

        case 16:
            as->fmt = AUDIO_FORMAT_S16;
            break;

        case 32:
            as->fmt = AUDIO_FORMAT_S32;
            break;

        default:
            dolog("Invalid PCM wave format, bits per sample is not "
                  "8, 16 or 32, but %d\n",
                  wfx->wBitsPerSample);
            return -1;
        }
    } else if (wfx->wFormatTag == WAVE_FORMAT_IEEE_FLOAT) {
        switch (wfx->wBitsPerSample) {
        case 32:
            as->fmt = AUDIO_FORMAT_F32;
            break;

        default:
            dolog("Invalid IEEE_FLOAT wave format, bits per sample is not "
                  "32, but %d\n",
                  wfx->wBitsPerSample);
            return -1;
        }
    } else {
        dolog("Invalid wave format, tag is not PCM and not IEEE_FLOAT, "
              "but %d\n",
              wfx->wFormatTag);
        return -1;
    }

    return 0;
}

