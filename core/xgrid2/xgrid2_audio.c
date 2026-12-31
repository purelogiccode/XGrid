/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - host audio device
 * selection and stream reopen state.
 */
#include "xgrid2_audio.h"

#include <string.h>

void xgrid2_audio_init(Xgrid2Audio *audio, const char *device)
{
    if (audio == NULL) {
        return;
    }
    memset(audio, 0, sizeof(*audio));
    if (xgrid2_audio_device_valid(device)) {
        memcpy(audio->device, device, strlen(device) + 1u);
    }
}

bool xgrid2_audio_device_valid(const char *device)
{
    return device != NULL && device[0] != '\0'
           && strlen(device) <= XGRID2_AUDIO_DEVICE_MAX
           && strpbrk(device, ",\r\n") == NULL;
}

const char *xgrid2_audio_device(const Xgrid2Audio *audio)
{
    return audio != NULL ? audio->device : "";
}

bool xgrid2_audio_set_device(Xgrid2Audio *audio, const char *name,
                             const Xgrid2AudioHost *host)
{
    if (audio == NULL || !xgrid2_audio_device_valid(name)) {
        return false;
    }
    const size_t length = strlen(name);
    memcpy(audio->device, name, length + 1u);
    if (host != NULL && host->set_device != NULL) {
        host->set_device(audio->device, host->context);
    }
    return true;
}

bool xgrid2_audio_clear_device(Xgrid2Audio *audio,
                               const Xgrid2AudioHost *host)
{
    if (audio == NULL) {
        return false;
    }
    audio->device[0] = '\0';
    if (host != NULL && host->set_device != NULL) {
        host->set_device("", host->context);
    }
    return true;
}

bool xgrid2_audio_reopen(const Xgrid2AudioHost *host)
{
    return host != NULL && host->reopen != NULL && host->reopen(host->context);
}

bool xgrid2_audio_set_volume(const Xgrid2AudioHost *host, float volume)
{
    if (host == NULL || host->set_volume == NULL
        || !(volume >= 0.0f && volume <= 1.0f)) {
        return false;
    }
    host->set_volume(volume, host->context);
    return true;
}
