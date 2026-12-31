/*
 * xbased native core — the APU's output: 48 kHz 16-bit stereo or 5.1 on an
 * SDL3 audio stream.
 *
 * The frame thread pushes each EP frame (256 samples) into a ring; the
 * stream's callback drains it. One producer and one consumer, so the ring is
 * two counters: the producer publishes its writes with the head (release),
 * the callback its reads with the tail. With no output device, a thread
 * drains the ring at the device's rate instead (the sound goes nowhere, the
 * APU keeps its timing).
 */
#include "native/dev/apu/apu_int.h"

#include <SDL3/SDL.h>
#include <errno.h>
#include <stdio.h>
#ifdef XBASED_UWP
#include "native/compat/uwp/uwp.h"
#endif

#define OUT_RATE 48000
/* The channels out: 2, or 6 for 5.1 (nc_audio_set_channels: FL FR C LFE BL BR,
 * SDL's order and the Xbox's mixbins'); a sample frame: 16 bits each. */
int g_apu_out_channels = 2;
int16_t g_apu_frame6[256][6];
#define OUT_FRAME_BYTES (2 * g_apu_out_channels)
static bool g_wav_on;

/* The channels out (2 or 6), before the APU starts (the run's audio=
 * option; back to 2 at the run's end): SDL mixes six down to the device's
 * speakers when it has fewer. */
void nc_audio_set_channels(int n)
{
    g_apu_out_channels = n == 6 ? 6 : 2;
}

/* SDL's audio, started once for the process (kept: the output stream
 * lives as long). A start that failed is tried again by the next run. */
#ifndef XBASED_UWP
static bool g_audio_up;

static bool audio_up(void)
{
    if (!g_audio_up) {
        g_audio_up = SDL_InitSubSystem(SDL_INIT_AUDIO);
    }
    return g_audio_up;
}

static SDL_AudioDeviceID selected_device(bool *missing);
#endif

/* 5.1 on a device of one or two speakers (headphones, a TV): the APU's own
 * stereo, the six folded as the console's analog out folds them (gp_ep.c,
 * vp.c), the title still mixing for 5.1. SDL's downmix keeps any sum from
 * clipping, the front pair at 0.29: Shenmue II's intro 7 to 10 dB under
 * the stereo setting's (#550). Decided as the APU starts: a 5.1 device
 * plugged in later plays the folded pair. */
void apu_out_fit_channels(void)
{
#ifndef XBASED_UWP
    if (g_apu_out_channels != 6 || __atomic_load_n(&g_wav_on, __ATOMIC_ACQUIRE) || !audio_up()) {
        return;
    }
    SDL_AudioSpec dev = {0};
    const SDL_AudioDeviceID dev_id = selected_device(NULL);
    if (SDL_GetAudioDeviceFormat(dev_id, &dev, NULL) && dev.channels > 0 && dev.channels <= 2) {
        g_apu_out_channels = 2;
        nc_log("xbased-apu", "5.1: the device has %d channel%s, the six folded to stereo here",
               dev.channels, dev.channels == 1 ? "" : "s");
    }
#endif
}

static struct {
    uint8_t *buf;
    uint32_t cap;
    uint64_t head, tail;     /* bytes written, bytes read */
    int samples;             /* the callback's size, in frames */
    pthread_cond_t *wake;
    pthread_mutex_t mu;      /* the stream's pause, app_paused */
    bool app_paused;
    uint32_t callbacks, short_callbacks;
    uint32_t takes;          /* the bytes the device takes at a time (took) */
    int64_t took_us;         /* the last callback's time */
    uint32_t took, times;    /* bytes taken, in how many times, since the last measure */
    bool measured;           /* its first times over */
    /* the run's ring there for fill (apu_out_open to apu_out_stop), and the
     * fills under way: the stream outlives the run */
    bool live;
    int inside;
    /* no device: the drain thread, the run's (joined at its stop) */
    pthread_t drain;
    bool drain_on, drain_stop;
    /* the stream's shape as opened (the process's, with the stream) */
    int open_channels, open_samples;
    int fine;                /* nc_speed_fine as the stream plays it */
    bool primed;             /* a full callback has armed underrun counting */
    uint64_t callbacks_total, short_callbacks_total;
} g_out = { .mu = PTHREAD_MUTEX_INITIALIZER };

/* SDL follows the default device itself (a headset plugged in, the default
 * changed in Windows' settings): one stream, kept for the process (each
 * run's open takes it over; a run of another shape opens a new one). Its
 * callback asks for what the device will play next; the ring gives it,
 * padded with silence. The volume is the front end's, kept too. */
static SDL_AudioStream *g_sdl;
static float g_volume = 1.0f;
static char g_device[256];

void nc_audio_set_device(const char *name)
{
    snprintf(g_device, sizeof(g_device), "%s", name != NULL ? name : "");
    if (g_device[0] != '\0') {
        nc_log("xbased-apu", "audio device: %s", g_device);
    }
}

#ifndef XBASED_UWP
/* The named SDL playback device, or the default; *missing is set when a name
 * was asked for and no playback device carries it. */
static SDL_AudioDeviceID selected_device(bool *missing)
{
    if (missing != NULL) {
        *missing = false;
    }
    if (g_device[0] == '\0') {
        return SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK;
    }
    int count = 0;
    SDL_AudioDeviceID *ids = SDL_GetAudioPlaybackDevices(&count);
    SDL_AudioDeviceID found = 0;
    for (int i = 0; ids != NULL && i < count; i++) {
        const char *name = SDL_GetAudioDeviceName(ids[i]);
        if (name != NULL && SDL_strcasecmp(name, g_device) == 0) {
            found = ids[i];
            break;
        }
    }
    if (ids != NULL) {
        SDL_free(ids);
    }
    if (found == 0 && missing != NULL) {
        *missing = true;
    }
    return found != 0 ? found : SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK;
}
#endif

/* WAV capture (XGrid): the mixed ring written to a 48 kHz 16-bit PCM file,
 * opened when the APU starts and finalized when the front end closes it. */
static struct {
    char path[1024];
    FILE *f;
    uint32_t data_bytes;
    int channels;
    bool failed;
} g_wav;
static pthread_mutex_t g_wav_mu = PTHREAD_MUTEX_INITIALIZER;

/* XGrid: raw 48 kHz 16-bit stereo PCM spool for Core2 video recording.
 * Active only while a recording is running; six-channel output is folded to
 * stereo as it is written. */
static struct {
    char path[1024];
    FILE *f;
    uint32_t bytes;
} g_rec;
static pthread_mutex_t g_rec_mu = PTHREAD_MUTEX_INITIALIZER;
static bool g_rec_on;

static void rec_write(const void *data, int bytes)
{
    if (!__atomic_load_n(&g_rec_on, __ATOMIC_ACQUIRE) || bytes <= 0) {
        return;
    }
    pthread_mutex_lock(&g_rec_mu);
    if (g_rec.f != NULL) {
        const uint8_t *src = data;
        if (g_apu_out_channels == 2) {
            if (fwrite(src, 1, (size_t)bytes, g_rec.f) == (size_t)bytes) {
                g_rec.bytes += (uint32_t)bytes;
            }
        } else if (g_apu_out_channels == 6) {
            const int frames = bytes / 12;
            int16_t stereo[256 * 2];
            int at = 0;
            while (at < frames) {
                const int count = frames - at > 256 ? 256 : frames - at;
                for (int i = 0; i < count; i++) {
                    const int16_t *s =
                        (const int16_t *)(src + (size_t)(at + i) * 12);
                    const int32_t l = (int32_t)s[0] +
                                      ((int32_t)s[2] * 707 / 1000) +
                                      ((int32_t)s[4] * 707 / 1000);
                    const int32_t r = (int32_t)s[1] +
                                      ((int32_t)s[2] * 707 / 1000) +
                                      ((int32_t)s[5] * 707 / 1000);
                    stereo[i * 2] = (int16_t)(l < -32768 ? -32768
                                             : l > 32767 ? 32767
                                                         : l);
                    stereo[i * 2 + 1] = (int16_t)(r < -32768 ? -32768
                                                 : r > 32767 ? 32767
                                                             : r);
                }
                const size_t n = (size_t)count * 4;
                if (fwrite(stereo, 1, n, g_rec.f) == n) {
                    g_rec.bytes += (uint32_t)n;
                }
                at += count;
            }
        }
    }
    pthread_mutex_unlock(&g_rec_mu);
}

void nc_audio_record_start(const char *path)
{
    pthread_mutex_lock(&g_rec_mu);
    if (g_rec.f != NULL) {
        fclose(g_rec.f);
        g_rec.f = NULL;
    }
    g_rec.bytes = 0;
    g_rec.path[0] = '\0';
    __atomic_store_n(&g_rec_on, false, __ATOMIC_RELEASE);
    if (path != NULL && path[0] != '\0' &&
        strlen(path) < sizeof(g_rec.path)) {
        FILE *f = fopen(path, "wb");
        if (f != NULL) {
            g_rec.f = f;
            snprintf(g_rec.path, sizeof(g_rec.path), "%s", path);
            __atomic_store_n(&g_rec_on, true, __ATOMIC_RELEASE);
        } else {
            nc_log("xbased-apu", "recording capture: cannot open %s: %s",
                   path, strerror(errno));
        }
    }
    pthread_mutex_unlock(&g_rec_mu);
}

void nc_audio_record_stop(void)
{
    pthread_mutex_lock(&g_rec_mu);
    __atomic_store_n(&g_rec_on, false, __ATOMIC_RELEASE);
    if (g_rec.f != NULL) {
        fflush(g_rec.f);
        fclose(g_rec.f);
        g_rec.f = NULL;
        nc_log("xbased-apu", "recording capture: finalized %s (%u bytes)",
               g_rec.path, g_rec.bytes);
    }
    pthread_mutex_unlock(&g_rec_mu);
}

static void wav_le16(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
}

static void wav_le32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
    p[2] = (uint8_t)(v >> 16);
    p[3] = (uint8_t)(v >> 24);
}

static size_t wav_header(uint8_t *hdr, int channels)
{
    const uint32_t block = (uint32_t)channels * 2u;
    if (channels == 6) {
        static const uint8_t pcm_guid[16] = {
            0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00,
            0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71,
        };
        memset(hdr, 0, 68);
        memcpy(hdr, "RIFF", 4);
        memcpy(hdr + 8, "WAVEfmt ", 8);
        wav_le32(hdr + 16, 40);
        wav_le16(hdr + 20, 0xfffe);
        wav_le16(hdr + 22, (uint32_t)channels);
        wav_le32(hdr + 24, OUT_RATE);
        wav_le32(hdr + 28, OUT_RATE * block);
        wav_le16(hdr + 32, block);
        wav_le16(hdr + 34, 16);
        wav_le16(hdr + 36, 22);
        wav_le16(hdr + 38, 16);
        wav_le32(hdr + 40, 0x3f);
        memcpy(hdr + 44, pcm_guid, sizeof(pcm_guid));
        memcpy(hdr + 60, "data", 4);
        return 68;
    }
    memset(hdr, 0, 44);
    memcpy(hdr, "RIFF", 4);
    memcpy(hdr + 8, "WAVEfmt ", 8);
    wav_le32(hdr + 16, 16);
    wav_le16(hdr + 20, 1);
    wav_le16(hdr + 22, (uint32_t)channels);
    wav_le32(hdr + 24, OUT_RATE);
    wav_le32(hdr + 28, OUT_RATE * block);
    wav_le16(hdr + 32, block);
    wav_le16(hdr + 34, 16);
    memcpy(hdr + 36, "data", 4);
    return 44;
}

static void wav_finish_locked(void)
{
    if (g_wav.f == NULL) {
        return;
    }
    uint8_t value[4];
    const uint32_t data = g_wav.data_bytes;
    const uint32_t riff = data + (g_wav.channels == 6 ? 60u : 36u);
    wav_le32(value, riff);
    if (fseek(g_wav.f, 4, SEEK_SET) == 0) {
        (void)fwrite(value, 1, 4, g_wav.f);
    }
    wav_le32(value, data);
    if (fseek(g_wav.f, g_wav.channels == 6 ? 64 : 40, SEEK_SET) == 0) {
        (void)fwrite(value, 1, 4, g_wav.f);
    }
    fflush(g_wav.f);
    fclose(g_wav.f);
    nc_log("xbased-apu", "WAV capture: finalized %s (%u bytes)", g_wav.path, (unsigned)data);
    g_wav.f = NULL;
    g_wav.data_bytes = 0;
    g_wav.channels = 0;
}

static void wav_open(void)
{
    pthread_mutex_lock(&g_wav_mu);
    if (!__atomic_load_n(&g_wav_on, __ATOMIC_ACQUIRE) || g_wav.failed) {
        pthread_mutex_unlock(&g_wav_mu);
        return;
    }
    if (g_wav.f != NULL) {
        if (g_wav.channels == g_apu_out_channels) {
            pthread_mutex_unlock(&g_wav_mu);
            return;
        }
        /* A new run's shape: finish the old capture and start it over. */
        wav_finish_locked();
    }
    FILE *f = fopen(g_wav.path, "wb");
    if (f == NULL) {
        nc_log("xbased-apu", "WAV capture: cannot open %s: %s", g_wav.path, strerror(errno));
        g_wav.failed = true;
        pthread_mutex_unlock(&g_wav_mu);
        return;
    }
    uint8_t hdr[68];
    const size_t hdr_len = wav_header(hdr, g_apu_out_channels);
    if (fwrite(hdr, 1, hdr_len, f) != hdr_len) {
        nc_log("xbased-apu", "WAV capture: cannot write %s: %s", g_wav.path, strerror(errno));
        fclose(f);
        g_wav.failed = true;
        pthread_mutex_unlock(&g_wav_mu);
        return;
    }
    g_wav.f = f;
    g_wav.channels = g_apu_out_channels;
    nc_log("xbased-apu", "WAV capture: %s (%d Hz, 16-bit, %d channels)", g_wav.path, OUT_RATE,
           g_wav.channels);
    pthread_mutex_unlock(&g_wav_mu);
}

static void wav_write(const void *data, int bytes)
{
    if (!__atomic_load_n(&g_wav_on, __ATOMIC_ACQUIRE)) {
        return;
    }
    pthread_mutex_lock(&g_wav_mu);
    if (g_wav.f != NULL && bytes > 0) {
        if (fwrite(data, 1, (size_t)bytes, g_wav.f) == (size_t)bytes) {
            g_wav.data_bytes += (uint32_t)bytes;
        } else if (!g_wav.failed) {
            g_wav.failed = true;
            nc_log("xbased-apu", "WAV capture: write to %s failed: %s", g_wav.path, strerror(errno));
        }
    }
    pthread_mutex_unlock(&g_wav_mu);
}

void nc_audio_set_wav(const char *path)
{
    pthread_mutex_lock(&g_wav_mu);
    g_wav.failed = false;
    g_wav.f = NULL;
    g_wav.data_bytes = 0;
    g_wav.channels = 0;
    const size_t len = path != NULL ? strlen(path) : 0;
    if (len == 0 || len >= sizeof(g_wav.path)) {
        g_wav.path[0] = '\0';
        __atomic_store_n(&g_wav_on, false, __ATOMIC_RELEASE);
        if (len >= sizeof(g_wav.path)) {
            nc_log("xbased-apu", "WAV capture: path is too long");
        }
    } else {
        memcpy(g_wav.path, path, len + 1);
        __atomic_store_n(&g_wav_on, true, __ATOMIC_RELEASE);
    }
    pthread_mutex_unlock(&g_wav_mu);
}

void nc_audio_close_wav(void)
{
    pthread_mutex_lock(&g_wav_mu);
    wav_finish_locked();
    pthread_mutex_unlock(&g_wav_mu);
}

int apu_out_queued(void)
{
    return (int)(apu_ld_acq(&g_out.head) - apu_ld_acq(&g_out.tail));
}

static void push(const void *frame, int bytes)
{
    const uint64_t head = g_out.head;
    assert(head + (uint64_t)bytes - apu_ld_acq(&g_out.tail) <= g_out.cap);
    const uint32_t at = (uint32_t)(head % g_out.cap);
    const uint32_t first = MIN((uint32_t)bytes, g_out.cap - at);
    memcpy(g_out.buf + at, frame, first);
    memcpy(g_out.buf, (const uint8_t *)frame + first, (uint32_t)bytes - first);
    apu_st_rel(&g_out.head, head + (uint64_t)bytes);
}

/* The console sped up n times (nc_speed): a frame out for every n of its
 * own, its sound as fast without going up in pitch. Pieces of it of 2 *
 * FAST_HOP samples, each n hops after the one before in the sound and one in
 * what is heard, cross faded (overlap and add). */
#define FAST_FRAME 256
#define FAST_HOP   1024
#define FAST_KEEP  32768                /* a power of 2, over 2 * FAST_HOP * (16 - 1) */

static struct {
    unsigned n;
    uint64_t in, out;                   /* samples taken, given */
    int16_t s[FAST_KEEP][6];
} g_fast;

static void push_fast(const int16_t *frame, unsigned n)
{
    const int ch = g_apu_out_channels;
    if (g_fast.n != n) {
        g_fast.n = n;
        g_fast.in = g_fast.out = 0;
    }
    for (unsigned i = 0; i < FAST_FRAME; i++) {
        memcpy(g_fast.s[(g_fast.in + i) % FAST_KEEP], frame + i * ch, 2 * (size_t)ch);
    }
    g_fast.in += FAST_FRAME;
    if (g_fast.in < (g_fast.out + FAST_FRAME) * n) {
        return;
    }
    int16_t o[FAST_FRAME * 6];
    for (unsigned i = 0; i < FAST_FRAME; i++, g_fast.out++) {
        const uint64_t piece = g_fast.out / FAST_HOP;
        const int at = (int)(g_fast.out % FAST_HOP);
        const int16_t *a = g_fast.s[(piece * FAST_HOP * n + (uint64_t)at) % FAST_KEEP];
        const int16_t *b = piece ? g_fast.s[((piece - 1) * FAST_HOP * n + FAST_HOP + (uint64_t)at) % FAST_KEEP] : NULL;
        for (int c = 0; c < ch; c++) {
            o[i * (unsigned)ch + (unsigned)c] =
                (int16_t)((a[c] * at + (b ? b[c] : 0) * (FAST_HOP - at)) / FAST_HOP);
        }
    }
    push(o, FAST_FRAME * 2 * ch);
}

/* The console a little faster or slower than its own speed (nc_speed_fine):
 * the device takes its sound as much faster or slower, up to a third of a
 * semitone higher or lower. (mu held) */
static void play_fine(void)
{
    g_out.fine = nc_speed_fine();
    if (g_sdl) {
        SDL_SetAudioStreamFrequencyRatio(g_sdl, 1.0f + (float)g_out.fine / 1e6f);
    }
}

/* The frame thread's, a frame of 256 samples */
void apu_out_push(const void *frame, int bytes)
{
    const unsigned n = nc_speed();
    if (nc_speed_fine() != g_out.fine) {
        pthread_mutex_lock(&g_out.mu);
        play_fine();
        pthread_mutex_unlock(&g_out.mu);
    }
    if (n > 1) {
        push_fast(frame, n);
        return;
    }
    g_fast.n = 1;
    push(frame, bytes);
}

static int pop(uint8_t *out, int bytes)
{
    const uint64_t tail = g_out.tail;
    const int n = (int)MIN((uint64_t)bytes, apu_ld_acq(&g_out.head) - tail);
    const uint32_t at = (uint32_t)(tail % g_out.cap);
    const uint32_t first = MIN((uint32_t)n, g_out.cap - at);
    memcpy(out, g_out.buf + at, first);
    memcpy(out + first, g_out.buf, (uint32_t)n - first);
    apu_st_rel(&g_out.tail, tail + (uint64_t)n);
    return n;
}

int apu_out_takes(void)
{
    return (int)apu_ld(&g_out.takes);
}

/* How much the device takes at a time, the mean of 32: not what was asked at
 * the open, nor always one callback's. PulseAudio asks for a quarter of its
 * buffer; PipeWire, run at a longer period than asked (another program's, the
 * system's settings), for several callbacks in a row, one time here. A thread
 * that comes late takes more that once: the mean hardly moves. The first ones
 * left out: the device fills its whole buffer as it starts. */
static void took(int bytes)
{
    const int64_t now = apu_host_us();
    const bool again = now - g_out.took_us > 2000;
    g_out.took_us = now;
    if (again && ++g_out.times > (g_out.measured ? 32 : 16)) {
        if (g_out.measured) {
            apu_st(&g_out.takes, g_out.took / 32);
        }
        g_out.measured = true;
        g_out.times = 1;
        g_out.took = 0;
    }
    g_out.took += (uint32_t)bytes;
}

void apu_out_stats(uint32_t *callbacks, uint32_t *short_callbacks)
{
    *callbacks = apu_xchg(&g_out.callbacks, 0);
    *short_callbacks = apu_xchg(&g_out.short_callbacks, 0);
}

void nc_audio_get_stats(NcAudioStats *out)
{
    if (out == NULL) {
        return;
    }
    memset(out, 0, sizeof(*out));
    if (!__atomic_load_n(&g_out.live, __ATOMIC_ACQUIRE) || g_out.cap == 0) {
        return;
    }
    const int channels =
        __atomic_load_n(&g_apu_out_channels, __ATOMIC_RELAXED) == 6 ? 6 : 2;
    const uint32_t frame_bytes = (uint32_t)(2 * channels);
    const uint32_t capacity = g_out.cap;
    const int queued = apu_out_queued();
    const int takes = apu_out_takes();
    out->active = true;
    out->channels = channels;
    out->buffer_frames = capacity / frame_bytes;
    out->queued_frames =
        (uint32_t)(queued > 0 ? queued : 0) / frame_bytes;
    out->period_frames = takes > 0
                             ? (uint32_t)takes / frame_bytes
                             : (uint32_t)(g_out.samples > 0 ? g_out.samples : 0);
    out->underruns =
        __atomic_load_n(&g_out.short_callbacks_total, __ATOMIC_RELAXED);
}

/* One callback's worth: what the ring has, the rest silence (a short
 * callback). It never waits: the callback runs on the device's real-time
 * thread, and the frame thread keeps two to four times what the device takes
 * at a time queued (apu.c's watermarks). Paused (nc_pause_set), silence, the
 * ring kept: the frame thread stops at its high watermark. */
static void fill(uint8_t *stream, int bytes)
{
    /* between runs (apu_out_stop to the next open), silence, nothing of a
     * run's touched: apu_out_stop clears live, then waits for no fill
     * inside (each side's store before its load, sequentially consistent) */
    __atomic_add_fetch(&g_out.inside, 1, __ATOMIC_SEQ_CST);
    if (!__atomic_load_n(&g_out.live, __ATOMIC_SEQ_CST) || nc_paused()) {
        memset(stream, 0, (size_t)bytes);
        wav_write(stream, bytes);
        rec_write(stream, bytes);
        __atomic_sub_fetch(&g_out.inside, 1, __ATOMIC_RELEASE);
        return;
    }
    took(bytes);
    const int n = pop(stream, bytes);
    apu_inc(&g_out.callbacks);
    __atomic_fetch_add(&g_out.callbacks_total, 1, __ATOMIC_RELAXED);
    if (n < bytes) {
        apu_inc(&g_out.short_callbacks);
        if (__atomic_load_n(&g_out.primed, __ATOMIC_ACQUIRE)) {
            __atomic_fetch_add(&g_out.short_callbacks_total, 1,
                               __ATOMIC_RELAXED);
        }
        memset(stream + n, 0, (size_t)(bytes - n));
    } else {
        __atomic_store_n(&g_out.primed, true, __ATOMIC_RELEASE);
    }
    wav_write(stream, bytes);
    rec_write(stream, bytes);
    pthread_cond_broadcast(g_out.wake);
    __atomic_sub_fetch(&g_out.inside, 1, __ATOMIC_RELEASE);
}

/* The frames asked of the device at a time. 512 (10.7 ms), Windows's.
 *
 * PulseAudio sets its whole buffer as big as that and asks for it in
 * quarters: with 512 the thread had 8 ms to come, every 2.7, and a busy
 * machine crackled with the ring never empty (Forza Motorsport, #82, #122).
 * 2048: 32 ms, a quarter every 10.7. PipeWire's own keeps one period ahead
 * whatever its size, and with the thread's priority (on_sdl) 512 holds with
 * every processor taken. ALSA and Android: what SDL asks for by itself. */
#if defined(__linux__)
static bool driver_is(const char *name)
{
    const char *d = SDL_GetCurrentAudioDriver();
    return d && !strcmp(d, name);
}
#endif

static int device_samples(void)
{
#if defined(__linux__)
    return driver_is("pulseaudio") ? 2048 : driver_is("pipewire") ? 512 : 1024;
#else
    return 512;
#endif
}

static void SDLCALL on_sdl(void *user, SDL_AudioStream *s, int additional, int total)
{
#if defined(__linux__)
    /* PipeWire calls from a thread of its own at the usual priority (SDL
     * raises those of the other servers' itself) */
    static _Thread_local bool raised;
    if (!raised) {
        raised = true;
        if (driver_is("pipewire")) {
            SDL_SetCurrentThreadPriority(SDL_THREAD_PRIORITY_TIME_CRITICAL);
        }
    }
#endif
    static uint8_t buf[16384];      /* (scratch: the stream's one callback at a time) */
    /* the stream's frames, which a run's channels match only while it's live */
    const int frame_bytes = 2 * __atomic_load_n(&g_out.open_channels, __ATOMIC_RELAXED);
    while (additional > 0) {
        int n = MIN(additional, (int)sizeof(buf));
        n -= n % frame_bytes;
        if (n <= 0) {
            break;
        }
        fill(buf, n);
        SDL_PutAudioStreamData(s, buf, n);
        additional -= n;
    }
}

#ifdef XBASED_UWP
static void stream_pause(bool on)
{
#ifdef XBASED_UWP
    uwp_audio_pause(g_sdl, on);
#else
    if (on) {
        SDL_PauseAudioStreamDevice(g_sdl);
    } else {
        SDL_ResumeAudioStreamDevice(g_sdl);
    }
#endif
}

#endif
/* No device at all: the ring drained at the device's rate, without sound. */
static void *drain_thread(void *arg)
{
    static uint8_t buf[16384];      /* (scratch: one drain thread at a time) */
    const int len = MIN(g_out.samples * OUT_FRAME_BYTES, (int)sizeof(buf));
    const int64_t frames_ns = (int64_t)(len / OUT_FRAME_BYTES) * 1000000000LL / OUT_RATE;
    struct timespec t0;
    clock_gettime(CLOCK_MONOTONIC, &t0);
    int64_t next = (int64_t)t0.tv_sec * 1000000000LL + t0.tv_nsec;
    while (!__atomic_load_n(&g_out.drain_stop, __ATOMIC_ACQUIRE)) {
        next += frames_ns * 1000000 / (1000000 + nc_speed_fine());
        struct timespec now;
        clock_gettime(CLOCK_MONOTONIC, &now);
        const int64_t left = next - ((int64_t)now.tv_sec * 1000000000LL + now.tv_nsec);
        if (left > 0) {
            usleep((unsigned long long)(left / 1000));
        }
        fill(buf, len);
    }
    return NULL;
}

static void stream_close(void)
{
#ifdef XBASED_UWP
    uwp_audio_close(g_sdl);
#else
    SDL_DestroyAudioStream(g_sdl);
#endif
    g_sdl = NULL;
}

/* samples: the frames to ask the device for at a time, 0 its own choice.
 * Returns the bytes it takes at a time as far as known now (apu_out_takes
 * measures it). */
int apu_out_open(int capacity_bytes, int samples, pthread_cond_t *wake)
{
#ifndef XBASED_UWP
    const bool up = audio_up();
#endif
    if (!samples) {
        samples = device_samples();
    }
    wav_open();
    g_out.buf = calloc(1, (size_t)capacity_bytes);
    g_out.cap = (uint32_t)capacity_bytes;
    g_out.samples = samples;
    g_out.wake = wake;
    g_out.primed = false;
    g_out.callbacks_total = g_out.short_callbacks_total = 0;

    pthread_mutex_lock(&g_out.mu);
    if (g_sdl && (g_out.open_channels != g_apu_out_channels || g_out.open_samples != samples)) {
        /* an earlier run's stream of another shape: a new one, as this run
         * opened it in a process of its own */
        stream_close();
    }
    if (!g_sdl) {
        char frames[16];
        snprintf(frames, sizeof(frames), "%d", samples);
        SDL_SetHint(SDL_HINT_AUDIO_DEVICE_SAMPLE_FRAMES, frames);
        const SDL_AudioSpec spec = {SDL_AUDIO_S16LE, g_apu_out_channels, OUT_RATE};
        __atomic_store_n(&g_out.open_channels, g_apu_out_channels, __ATOMIC_RELAXED);
        g_out.open_samples = samples;
#ifdef XBASED_UWP
        /* the Xbox: XAudio2 (SDL's device never opens there, uwp_audio.c) */
        g_sdl = uwp_audio_open(&spec, samples, on_sdl, NULL);
#else
        if (up) {
            bool missing = false;
            const SDL_AudioDeviceID dev_id = selected_device(&missing);
            if (missing) {
                nc_log("xbased-apu", "audio device %s not found; using the system default", g_device);
            }
            g_sdl = SDL_OpenAudioDeviceStream(dev_id, &spec, on_sdl, NULL);
            if (g_sdl == NULL && dev_id != SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK) {
                nc_log("xbased-apu", "audio device %s could not open (%s); using the system default",
                       g_device, SDL_GetError());
                g_sdl = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, on_sdl, NULL);
            }
        }
#endif
    }
    play_fine();
    pthread_mutex_unlock(&g_out.mu);
    __atomic_store_n(&g_out.live, true, __ATOMIC_SEQ_CST);
    if (!g_sdl) {
        nc_log("xbased-apu", "no output stream (SDL: %s); draining without sound", SDL_GetError());
        g_out.drain_stop = false;
        apu_thread_start(&g_out.drain, "apu.drain", drain_thread, NULL, true);
        g_out.drain_on = true;
    } else {
        pthread_mutex_lock(&g_out.mu);
        if (!g_out.app_paused) {
#ifdef XBASED_UWP
            stream_pause(false);
        }
        SDL_SetAudioStreamGain(g_sdl, g_volume);
        pthread_mutex_unlock(&g_out.mu);
#ifdef XBASED_UWP
        nc_log("xbased-apu", "output stream: XAudio2, %d frames a buffer, %d channels", samples, g_apu_out_channels);
#else
        /* what the device gives: PipeWire runs every client at the graph's
         * quantum, smaller than asked when another client or the system's
         * settings want it (128 frames, 2.7 ms, on one Linux machine) */
        const SDL_AudioDeviceID dev = SDL_GetAudioStreamDevice(g_sdl);
        SDL_AudioSpec got = {0};
        int got_frames = 0;
        SDL_GetAudioDeviceFormat(dev, &got, &got_frames);
        nc_log("xbased-apu", "output stream: %s (%s), %d frames a callback asked, %d channels; "
                            "the device: %d frames a period, %d channels, %d Hz",
               SDL_GetAudioDeviceName(dev), SDL_GetCurrentAudioDriver(), samples, g_apu_out_channels, got_frames,
               got.channels, got.freq);
#endif
#else
            SDL_ResumeAudioStreamDevice(g_sdl);
        }
        SDL_SetAudioStreamGain(g_sdl, g_volume);
        pthread_mutex_unlock(&g_out.mu);
        /* what the device gives: PipeWire runs every client at the graph's
         * quantum, smaller than asked when another client or the system's
         * settings want it (128 frames, 2.7 ms, on one Linux machine) */
        const SDL_AudioDeviceID dev = SDL_GetAudioStreamDevice(g_sdl);
        SDL_AudioSpec got = {0};
        int got_frames = 0;
        SDL_GetAudioDeviceFormat(dev, &got, &got_frames);
        nc_log("xbased-apu", "output stream: %s (%s), %d frames a callback asked, %d channels; "
                            "the device: %d frames a period, %d channels, %d Hz",
               SDL_GetAudioDeviceName(dev), SDL_GetCurrentAudioDriver(), samples, g_apu_out_channels, got_frames,
               got.channels, got.freq);
#endif
    }
#if defined(__linux__)
    if (g_sdl && driver_is("pulseaudio")) {
        samples /= 4;
    }
#endif
    return samples * OUT_FRAME_BYTES;
}

/* XGrid: rebuild the process's output stream on the currently selected
 * device (g_device, empty for the system default), keeping its shape, gain,
 * speed and pause state. The new stream is opened paused before the old one
 * is closed, so a failed open leaves the current output untouched. Not
 * usable while a live run has no stream and is draining. */
bool nc_audio_reopen(void)
{
#ifdef XBASED_UWP
    return false;
#else
    if (!audio_up()) {
        return false;
    }
    pthread_mutex_lock(&g_out.mu);
    if (!g_sdl && (g_out.live || g_out.drain_on)) {
        pthread_mutex_unlock(&g_out.mu);
        return false;
    }
    const int channels = g_sdl ? g_out.open_channels
                               : (g_apu_out_channels == 6 ? 6 : 2);
    const int samples = g_sdl && g_out.open_samples > 0
                            ? g_out.open_samples
                            : device_samples();
    char frames[16];
    snprintf(frames, sizeof(frames), "%d", samples);
    SDL_SetHint(SDL_HINT_AUDIO_DEVICE_SAMPLE_FRAMES, frames);
    const SDL_AudioSpec spec = {SDL_AUDIO_S16LE, channels, OUT_RATE};
    bool missing = false;
    const SDL_AudioDeviceID dev_id = selected_device(&missing);
    if (missing) {
        nc_log("xbased-apu", "audio device %s not found; using the system default", g_device);
    }
    SDL_AudioStream *next = SDL_OpenAudioDeviceStream(dev_id, &spec, on_sdl, NULL);
    if (next == NULL && dev_id != SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK) {
        nc_log("xbased-apu", "audio device %s could not open (%s); using the system default",
               g_device, SDL_GetError());
        next = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, on_sdl, NULL);
    }
    if (next == NULL) {
        nc_log("xbased-apu", "audio reopen failed (%s); keeping the current stream", SDL_GetError());
        pthread_mutex_unlock(&g_out.mu);
        return false;
    }
    SDL_AudioStream *old = g_sdl;
    if (old != NULL) {
        SDL_DestroyAudioStream(old);
    }
    g_sdl = next;
    __atomic_store_n(&g_out.open_channels, channels, __ATOMIC_RELAXED);
    g_out.open_samples = samples;
    SDL_SetAudioStreamGain(next, g_volume);
    SDL_SetAudioStreamFrequencyRatio(next, 1.0f + (float)g_out.fine / 1e6f);
    if (g_out.live && !g_out.app_paused) {
        SDL_ResumeAudioStreamDevice(next);
    }
    const SDL_AudioDeviceID dev = SDL_GetAudioStreamDevice(next);
    const char *name = SDL_GetAudioDeviceName(dev);
    nc_log("xbased-apu", "audio reopened on %s (%s), %d channels",
           name != NULL ? name : "unknown",
           SDL_GetCurrentAudioDriver() != NULL ? SDL_GetCurrentAudioDriver() : "?",
           channels);
    pthread_mutex_unlock(&g_out.mu);
    return true;
#endif
}

/* The run's end, phase 1 (apu.c nc_dev_apu_stop, the frame thread joined):
 * no fill touches the run's ring from here on, the drain thread joined, and
 * the stream (the process's) paused with what it queued dropped, so the
 * next run doesn't start on this one's last frames. */
void apu_out_stop(void)
{
    __atomic_store_n(&g_out.live, false, __ATOMIC_SEQ_CST);
    while (__atomic_load_n(&g_out.inside, __ATOMIC_SEQ_CST)) {
        usleep(100);
    }
    if (g_out.drain_on) {
        __atomic_store_n(&g_out.drain_stop, true, __ATOMIC_RELEASE);
        pthread_join(g_out.drain, NULL);
        g_out.drain_on = false;
    }
    pthread_mutex_lock(&g_out.mu);
    if (g_sdl) {
#ifdef XBASED_UWP
        stream_pause(true);
#else
        SDL_PauseAudioStreamDevice(g_sdl);
#endif
        SDL_ClearAudioStream(g_sdl);
    }
    pthread_mutex_unlock(&g_out.mu);
}

/* Phase 2 (nc_dev_apu_end): the ring freed, its counts and the channels
 * back to a new process's. The stream, its volume and the front end's pause
 * stay for the process. */
void apu_out_end(void)
{
    free(g_out.buf);
    g_out.buf = NULL;
    g_out.cap = 0;
    g_out.head = g_out.tail = 0;
    g_out.samples = 0;
    g_out.wake = NULL;
    g_out.callbacks = g_out.short_callbacks = 0;
    g_out.primed = false;
    g_out.callbacks_total = g_out.short_callbacks_total = 0;
    g_out.takes = g_out.took = g_out.times = 0;
    g_out.took_us = 0;
    g_out.measured = false;
    g_out.drain_stop = false;
    g_apu_out_channels = 2;
    memset(g_apu_frame6, 0, sizeof(g_apu_frame6));
}

/* The output's gain (0-2, the front end's volume: over 1 boosts a quiet
 * game, #673), before or after it opens. */
void nc_audio_set_volume(float v)
{
    pthread_mutex_lock(&g_out.mu);
    g_volume = v < 0 ? 0 : v > 2 ? 2 : v;
    if (g_sdl) {
        SDL_SetAudioStreamGain(g_sdl, g_volume);
    }
    pthread_mutex_unlock(&g_out.mu);
}

/* The emulation paused (the window minimized, the front end's pause): the
 * device stops pulling silence meanwhile, and starts again on resuming. */
void nc_audio_set_paused(bool on)
{
    pthread_mutex_lock(&g_out.mu);
    g_out.app_paused = on;
    if (g_sdl) {
#ifdef XBASED_UWP
        stream_pause(on);
#else
        if (on) {
            SDL_PauseAudioStreamDevice(g_sdl);
        } else {
            SDL_ResumeAudioStreamDevice(g_sdl);
        }
#endif
    }
    pthread_mutex_unlock(&g_out.mu);
}
