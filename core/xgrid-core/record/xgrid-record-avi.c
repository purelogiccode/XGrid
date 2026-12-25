/*
 * XGrid core-side MJPEG AVI recording and instant replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * AVI 1.0 is deliberately simple: one MJPEG video stream, one PCM audio
 * stream and one index. The encoder is stb_image_write's baseline JPEG writer,
 * so the core does not depend on a host codec or a media framework. AVI 1.0 is
 * limited to 4 GiB; the writer finalizes the file cleanly at that boundary.
 */

#include "qemu/osdep.h"

#include <math.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include "stb_image_write.h"
#include "xgrid-record.h"
#include "xgrid-record-queue.h"

#define XGRID_AVI_HASINDEX 0x00000010u
#define XGRID_AVI_KEYFRAME 0x00000010u
#define XGRID_AVI_MAX_PATH 1024
#define XGRID_AVI_MAX_DIMENSION 16384
#define XGRID_AVI_INDEX_ENTRY_SIZE 16u

#ifdef _WIN32
#define xgrid_ftell _ftelli64
#define xgrid_fseek _fseeki64
#else
#define xgrid_ftell ftello
#define xgrid_fseek fseeko
#endif

typedef struct XGridAviIndexEntry {
    uint32_t ckid;
    uint32_t flags;
    uint32_t offset;
    uint32_t length;
} XGridAviIndexEntry;

typedef struct XGridAvi {
    FILE *file;
    int width;
    int height;
    int fps;
    int quality;
    uint32_t frame_count;
    uint32_t max_frame;
    int64_t riff_size_pos;
    int64_t movi_size_pos;
    int64_t movi_data_start;
    int64_t avih_total_frames_pos;
    int64_t avih_max_bytes_pos;
    int64_t avih_suggested_pos;
    int64_t strh_length_pos;
    int64_t strh_suggested_pos;
    int64_t audio_length_pos;
    int64_t audio_suggested_pos;
    uint32_t audio_frames;
    uint32_t audio_max_chunk;
    GArray *index;
    bool failed;
} XGridAvi;

typedef struct XGridReplayFrame {
    uint8_t *jpeg;
    size_t size;
} XGridReplayFrame;

typedef struct XGridMemBuffer {
    uint8_t *data;
    size_t length;
    size_t capacity;
    bool failed;
} XGridMemBuffer;

G_LOCK_DEFINE_STATIC(xgrid_record_lock);
G_LOCK_DEFINE_STATIC(xgrid_audio_lock);

static char record_error[512];

static struct {
    bool active;
    bool stopping;
    char path[XGRID_AVI_MAX_PATH];
    char audio_path[XGRID_AVI_MAX_PATH + 16];
    int fps;
    int quality;
    int width;
    int height;
    int64_t last_pts;
    uint64_t audio_frames;
    FILE *audio_file;
    bool audio_failed;
    bool audio_stop;
    XGridAvi avi;
} live;

static struct {
    bool active;
    bool stopping;
    int seconds;
    int fps;
    int quality;
    int width;
    int height;
    int64_t last_pts;
    uint32_t max_frames;
    GQueue *frames;
    int16_t *audio;
    size_t audio_capacity_frames;
    size_t audio_start;
    size_t audio_frames;
} replay;

static void record_clear_error(void)
{
    record_error[0] = '\0';
}

static void record_set_error(const char *format, ...) G_GNUC_PRINTF(1, 2);

static void record_set_error(const char *format, ...)
{
    va_list args;

    va_start(args, format);
    vsnprintf(record_error, sizeof(record_error), format, args);
    va_end(args);
}

const char *xgrid_record_last_error(void)
{
    return record_error;
}

void xgrid_record_queue_info(uint32_t *depth, uint64_t *dropped)
{
    xgrid_record_queue_stats(xgrid_record_queue_peek(), depth, dropped);
}

const char *xgrid_record_file_extension(void)
{
    return "avi";
}

const char *xgrid_record_encoder_name(void)
{
    return "mjpeg";
}

bool xgrid_record_start_with_encoder(const char *path, int fps, int quality,
                                     XGridRecordEncoderPreference preference)
{
    (void)preference;
    return xgrid_record_start(path, fps, quality);
}

static int16_t *record_resample_audio(const int16_t *source,
                                      size_t source_frames,
                                      size_t target_frames)
{
    int16_t *result;

    if (target_frames == 0) {
        return NULL;
    }

    result = g_new0(int16_t, target_frames * 2);
    if (source == NULL || source_frames == 0) {
        return result;
    }

    if (source_frames == target_frames) {
        memcpy(result, source, target_frames * 4);
        return result;
    }

    for (size_t i = 0; i < target_frames; i++) {
        double position =
            (double)i * (double)(source_frames - 1) /
            (double)(target_frames > 1 ? target_frames - 1 : 1);
        size_t index = (size_t)position;
        double fraction = position - (double)index;

        if (index >= source_frames - 1) {
            index = source_frames - 1;
            fraction = 0;
        }

        for (int channel = 0; channel < 2; channel++) {
            double a = source[index * 2 + channel];
            double b = index + 1 < source_frames
                           ? source[(index + 1) * 2 + channel]
                           : a;
            double value = a + (b - a) * fraction;
            result[i * 2 + channel] =
                (int16_t)(value >= 0 ? value + 0.5 : value - 0.5);
        }
    }

    return result;
}

static void record_audio_close_locked(void)
{
    G_LOCK(xgrid_audio_lock);
    live.audio_stop = true;
    if (live.audio_file != NULL) {
        fclose(live.audio_file);
        live.audio_file = NULL;
    }
    if (live.audio_path[0] != '\0') {
        remove(live.audio_path);
        live.audio_path[0] = '\0';
    }
    live.audio_frames = 0;
    live.audio_failed = false;
    G_UNLOCK(xgrid_audio_lock);
}

static void record_replay_audio_push_locked(const int16_t *samples,
                                            size_t frames)
{
    size_t capacity = replay.audio_capacity_frames;
    const uint8_t *source = (const uint8_t *)samples;

    if (replay.audio == NULL || capacity == 0) {
        return;
    }

    while (frames > 0) {
        size_t tail = (replay.audio_start + replay.audio_frames) % capacity;
        size_t chunk = MIN(frames, capacity - tail);
        size_t overflow;

        memcpy((uint8_t *)replay.audio + tail * 4, source, chunk * 4);
        source += chunk * 4;
        frames -= chunk;

        overflow = replay.audio_frames + chunk;
        if (overflow > capacity) {
            size_t drop = overflow - capacity;
            replay.audio_start = (replay.audio_start + drop) % capacity;
            replay.audio_frames -= drop;
        }
        replay.audio_frames += chunk;
    }
}

void xgrid_record_audio_write(const int16_t *samples, int frames)
{
    size_t bytes;

    if (samples == NULL || frames <= 0) {
        return;
    }

    bytes = (size_t)frames * 4;
    G_LOCK(xgrid_audio_lock);
    if (!live.audio_stop && live.audio_file != NULL) {
        if (fwrite(samples, 1, bytes, live.audio_file) == bytes) {
            /* The AVI header reports the audio length at close. */
            live.audio_frames += frames;
        } else {
            live.audio_failed = true;
        }
    }
    if (replay.audio != NULL) {
        record_replay_audio_push_locked(samples, (size_t)frames);
    }
    G_UNLOCK(xgrid_audio_lock);
}

static void mem_buffer_append(void *opaque, void *data, int size)
{
    XGridMemBuffer *buffer = opaque;
    size_t needed;

    if (buffer->failed || size <= 0) {
        return;
    }

    needed = buffer->length + (size_t)size;
    if (needed > buffer->capacity) {
        size_t capacity = buffer->capacity ? buffer->capacity : 16384;
        while (capacity < needed) {
            capacity *= 2;
        }

        uint8_t *next = g_try_realloc(buffer->data, capacity);
        if (next == NULL) {
            buffer->failed = true;
            return;
        }

        buffer->data = next;
        buffer->capacity = capacity;
    }

    memcpy(buffer->data + buffer->length, data, (size_t)size);
    buffer->length = needed;
}

static bool encode_jpeg(const uint8_t *rgb, int width, int height, int quality,
                        uint8_t **out, size_t *out_size)
{
    XGridMemBuffer buffer = { 0 };

    if (!stbi_write_jpg_to_func(mem_buffer_append, &buffer, width, height, 3,
                                rgb, quality)) {
        g_free(buffer.data);
        record_set_error("JPEG encoding failed");
        return false;
    }

    if (buffer.failed) {
        g_free(buffer.data);
        record_set_error("memory ran out while encoding a frame");
        return false;
    }

    *out = buffer.data;
    *out_size = buffer.length;
    return true;
}

static bool avi_put_bytes(XGridAvi *avi, const void *data, size_t size)
{
    if (avi->failed) {
        return false;
    }

    if (size != 0 && fwrite(data, 1, size, avi->file) != size) {
        avi->failed = true;
        return false;
    }

    return true;
}

static bool avi_put_fourcc(XGridAvi *avi, const char tag[4])
{
    return avi_put_bytes(avi, tag, 4);
}

static bool avi_put_u16(XGridAvi *avi, uint16_t value)
{
    uint8_t bytes[2] = {
        (uint8_t)value,
        (uint8_t)(value >> 8),
    };
    return avi_put_bytes(avi, bytes, sizeof(bytes));
}

static bool avi_put_u32(XGridAvi *avi, uint32_t value)
{
    uint8_t bytes[4] = {
        (uint8_t)value,
        (uint8_t)(value >> 8),
        (uint8_t)(value >> 16),
        (uint8_t)(value >> 24),
    };
    return avi_put_bytes(avi, bytes, sizeof(bytes));
}

static int64_t avi_here(XGridAvi *avi)
{
    int64_t position = xgrid_ftell(avi->file);
    if (position < 0) {
        avi->failed = true;
        return 0;
    }

    return position;
}

static void avi_patch_u32(XGridAvi *avi, int64_t position, uint32_t value)
{
    int64_t restore;

    if (avi->failed || position < 0) {
        return;
    }

    restore = avi_here(avi);
    if (avi->failed || xgrid_fseek(avi->file, position, SEEK_SET) != 0) {
        avi->failed = true;
        return;
    }

    _Static_assert(sizeof(value) == 4, "AVI fields are 32-bit");
    if (fwrite(
            &(uint8_t[4]){
                (uint8_t)value,
                (uint8_t)(value >> 8),
                (uint8_t)(value >> 16),
                (uint8_t)(value >> 24),
            },
            1, 4, avi->file) != 4) {
        avi->failed = true;
        return;
    }

    if (xgrid_fseek(avi->file, restore, SEEK_SET) != 0) {
        avi->failed = true;
    }
}

static void avi_write_fixed_list_size(XGridAvi *avi, int64_t list_start)
{
    int64_t end = avi_here(avi);
    if (end >= list_start + 8 && end - (list_start + 8) <= UINT32_MAX) {
        avi_patch_u32(avi, list_start + 4, (uint32_t)(end - (list_start + 8)));
    }
}

static bool avi_open(XGridAvi *avi, const char *path, int width, int height,
                     int fps, int quality)
{
    int64_t hdrl_start;
    int64_t strl_start;

    memset(avi, 0, sizeof(*avi));
    avi->width = width;
    avi->height = height;
    avi->fps = fps;
    avi->quality = quality;
    avi->index = g_array_new(FALSE, FALSE, sizeof(XGridAviIndexEntry));

    avi->file = qemu_fopen(path, "wb");
    if (avi->file == NULL) {
        record_set_error("cannot open the recording file: %s", path);
        g_array_free(avi->index, TRUE);
        avi->index = NULL;
        return false;
    }

    avi_put_fourcc(avi, "RIFF");
    avi->riff_size_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_fourcc(avi, "AVI ");

    hdrl_start = avi_here(avi);
    avi_put_fourcc(avi, "LIST");
    avi_put_u32(avi, 0);
    avi_put_fourcc(avi, "hdrl");

    avi_put_fourcc(avi, "avih");
    avi_put_u32(avi, 56);
    avi_put_u32(avi, (uint32_t)(1000000 / fps));
    avi->avih_max_bytes_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, XGRID_AVI_HASINDEX);
    avi->avih_total_frames_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 2);
    avi->avih_suggested_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, (uint32_t)width);
    avi_put_u32(avi, (uint32_t)height);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);

    strl_start = avi_here(avi);
    avi_put_fourcc(avi, "LIST");
    avi_put_u32(avi, 0);
    avi_put_fourcc(avi, "strl");

    avi_put_fourcc(avi, "strh");
    avi_put_u32(avi, 56);
    avi_put_fourcc(avi, "vids");
    avi_put_fourcc(avi, "MJPG");
    avi_put_u32(avi, 0);
    avi_put_u16(avi, 0);
    avi_put_u16(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 1);
    avi_put_u32(avi, (uint32_t)fps);
    avi_put_u32(avi, 0);
    avi->strh_length_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi->strh_suggested_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, (uint32_t)quality * 100);
    avi_put_u32(avi, 0);
    avi_put_u16(avi, 0);
    avi_put_u16(avi, 0);
    avi_put_u16(avi, (uint16_t)width);
    avi_put_u16(avi, (uint16_t)height);

    avi_put_fourcc(avi, "strf");
    avi_put_u32(avi, 40);
    avi_put_u32(avi, 40);
    avi_put_u32(avi, (uint32_t)width);
    avi_put_u32(avi, (uint32_t)height);
    avi_put_u16(avi, 1);
    avi_put_u16(avi, 24);
    avi_put_fourcc(avi, "MJPG");
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);

    avi_write_fixed_list_size(avi, strl_start);

    {
        int64_t audio_strl_start = avi_here(avi);

        avi_put_fourcc(avi, "LIST");
        avi_put_u32(avi, 0);
        avi_put_fourcc(avi, "strl");

        avi_put_fourcc(avi, "strh");
        avi_put_u32(avi, 56);
        avi_put_fourcc(avi, "auds");
        avi_put_u32(avi, 0);
        avi_put_u32(avi, 0);
        avi_put_u16(avi, 0);
        avi_put_u16(avi, 0);
        avi_put_u32(avi, 0);
        avi_put_u32(avi, 1);
        avi_put_u32(avi, XGRID_RECORD_AUDIO_RATE);
        avi_put_u32(avi, 0);
        avi->audio_length_pos = avi_here(avi);
        avi_put_u32(avi, 0);
        avi->audio_suggested_pos = avi_here(avi);
        avi_put_u32(avi, 0);
        avi_put_u32(avi, 0xFFFFFFFFu);
        avi_put_u32(avi, 4);
        avi_put_u16(avi, 0);
        avi_put_u16(avi, 0);
        avi_put_u16(avi, 0);
        avi_put_u16(avi, 0);

        avi_put_fourcc(avi, "strf");
        avi_put_u32(avi, 18);
        avi_put_u16(avi, 1);
        avi_put_u16(avi, XGRID_RECORD_AUDIO_CHANNELS);
        avi_put_u32(avi, XGRID_RECORD_AUDIO_RATE);
        avi_put_u32(avi, XGRID_RECORD_AUDIO_RATE * 4);
        avi_put_u16(avi, 4);
        avi_put_u16(avi, 16);
        avi_put_u16(avi, 0);

        avi_write_fixed_list_size(avi, audio_strl_start);
    }

    avi_write_fixed_list_size(avi, hdrl_start);

    avi->movi_size_pos = avi_here(avi);
    avi_put_fourcc(avi, "LIST");
    avi_put_u32(avi, 0);
    avi_put_fourcc(avi, "movi");
    avi->movi_data_start = avi_here(avi);

    if (avi->failed) {
        record_set_error("cannot write the AVI header: %s", path);
        fclose(avi->file);
        avi->file = NULL;
        g_array_free(avi->index, TRUE);
        avi->index = NULL;
        return false;
    }

    return true;
}

static bool avi_write_jpeg(XGridAvi *avi, const uint8_t *jpeg, size_t size)
{
    XGridAviIndexEntry entry;
    int64_t chunk_start;
    uint64_t projected;
    uint64_t index_bytes;

    if (avi->failed) {
        return false;
    }

    if (size > UINT32_MAX) {
        record_set_error("encoded frame is too large for AVI");
        return false;
    }

    chunk_start = avi_here(avi);
    projected = (uint64_t)chunk_start + 8 + size + (size & 1);
    index_bytes =
        ((uint64_t)avi->index->len + 1) * XGRID_AVI_INDEX_ENTRY_SIZE + 8;
    if (projected + index_bytes > UINT32_MAX) {
        record_set_error("recording reached the 4 GiB AVI 1.0 limit");
        return false;
    }

    avi_put_fourcc(avi, "00dc");
    avi_put_u32(avi, (uint32_t)size);
    avi_put_bytes(avi, jpeg, size);
    if ((size & 1) != 0) {
        avi_put_bytes(avi, "", 1);
    }

    entry.ckid = 0x63643030u; /* '00dc' little endian */
    entry.flags = XGRID_AVI_KEYFRAME;
    /*
     * The AVI index stores offsets from the 'movi' fourcc, so the first
     * data chunk (which follows the fourcc) is 4. Players differ, but this
     * is what VirtualDub and FFmpeg write.
     */
    entry.offset = (uint32_t)(chunk_start - (avi->movi_data_start - 4));
    entry.length = (uint32_t)size;
    g_array_append_val(avi->index, entry);

    avi->frame_count++;
    if (size > avi->max_frame) {
        avi->max_frame = (uint32_t)size;
    }

    if (avi->failed) {
        record_set_error("cannot write an AVI frame");
        return false;
    }

    return true;
}

static bool avi_write_audio(XGridAvi *avi, const int16_t *samples,
                            size_t frames)
{
    XGridAviIndexEntry entry;
    int64_t chunk_start;
    uint64_t projected;
    uint64_t index_bytes;
    size_t size;

    if (avi->failed) {
        return false;
    }
    if (frames == 0) {
        return true;
    }
    if (samples == NULL || frames > UINT32_MAX / 4) {
        record_set_error("audio chunk is too large for AVI");
        return false;
    }

    size = frames * 4;
    chunk_start = avi_here(avi);
    projected = (uint64_t)chunk_start + 8 + size;
    index_bytes =
        ((uint64_t)avi->index->len + 1) * XGRID_AVI_INDEX_ENTRY_SIZE + 8;
    if (projected + index_bytes > UINT32_MAX) {
        record_set_error("recording reached the 4 GiB AVI 1.0 limit");
        return false;
    }

    avi_put_fourcc(avi, "01wb");
    avi_put_u32(avi, (uint32_t)size);
    avi_put_bytes(avi, samples, size);

    entry.ckid = 0x62773130u; /* '01wb' little endian */
    entry.flags = 0;
    entry.offset = (uint32_t)(chunk_start - (avi->movi_data_start - 4));
    entry.length = (uint32_t)size;
    g_array_append_val(avi->index, entry);

    avi->audio_frames += (uint32_t)frames;
    if (size > avi->audio_max_chunk) {
        avi->audio_max_chunk = (uint32_t)size;
    }

    if (avi->failed) {
        record_set_error("cannot write AVI audio");
        return false;
    }

    return true;
}

static bool avi_close(XGridAvi *avi)
{
    int64_t idx_start;
    int64_t file_end;
    uint32_t index_size;
    uint64_t max_bytes;

    if (avi->file == NULL) {
        return false;
    }

    idx_start = avi_here(avi);
    avi_put_fourcc(avi, "idx1");
    index_size = (uint32_t)(avi->index->len * sizeof(XGridAviIndexEntry));
    avi_put_u32(avi, index_size);
    avi_put_bytes(avi, avi->index->data, index_size);
    file_end = avi_here(avi);

    if (!avi->failed && file_end > UINT32_MAX) {
        avi->failed = true;
        record_set_error("recording exceeded the 4 GiB AVI 1.0 limit");
    }

    if (!avi->failed && idx_start >= avi->movi_data_start) {
        avi_patch_u32(avi, avi->movi_size_pos + 4,
                      (uint32_t)(idx_start - (avi->movi_size_pos + 8)));
    }

    if (!avi->failed && file_end >= 8) {
        avi_patch_u32(avi, avi->riff_size_pos, (uint32_t)(file_end - 8));
    }

    if (!avi->failed) {
        avi_patch_u32(avi, avi->avih_total_frames_pos, avi->frame_count);
        avi_patch_u32(avi, avi->strh_length_pos, avi->frame_count);
        avi_patch_u32(avi, avi->avih_suggested_pos, avi->max_frame);
        avi_patch_u32(avi, avi->strh_suggested_pos, avi->max_frame);
        avi_patch_u32(avi, avi->audio_length_pos, avi->audio_frames);
        avi_patch_u32(avi, avi->audio_suggested_pos, avi->audio_max_chunk);

        max_bytes = (uint64_t)avi->max_frame * (uint64_t)avi->fps +
                    (uint64_t)XGRID_RECORD_AUDIO_RATE * 4;
        avi_patch_u32(avi, avi->avih_max_bytes_pos,
                      max_bytes > UINT32_MAX ? UINT32_MAX :
                                               (uint32_t)max_bytes);
    }

    if (fclose(avi->file) != 0) {
        avi->failed = true;
    }

    avi->file = NULL;
    g_array_free(avi->index, TRUE);
    avi->index = NULL;

    if (avi->failed) {
        record_set_error("the recording file could not be finalized");
        return false;
    }

    return true;
}

static int64_t record_interval(int fps)
{
    return fps > 0 ? 1000000 / fps : 0;
}

/*
 * A frame is due at the configured rate. The 1 ms tolerance keeps a 60 Hz
 * display from dropping every other sample when its refresh is a hair under
 * 16.666 ms; the scheduled timestamp still advances by exactly one interval,
 * so the average rate stays correct on displays faster than the target.
 */
static bool record_due(int64_t last_pts, int fps, int64_t now)
{
    int64_t interval = record_interval(fps);

    return interval > 0 && (last_pts == 0 || now - last_pts >= interval - 1000);
}

static int64_t record_next_pts(int64_t last_pts, int fps, int64_t now)
{
    int64_t interval = record_interval(fps);

    if (last_pts == 0 || now - last_pts > interval * 2) {
        return now;
    }

    return last_pts + interval;
}

static void replay_clear_locked(void)
{
    G_LOCK(xgrid_audio_lock);
    g_free(replay.audio);
    replay.audio = NULL;
    replay.audio_capacity_frames = 0;
    replay.audio_start = 0;
    replay.audio_frames = 0;
    G_UNLOCK(xgrid_audio_lock);

    if (replay.frames == NULL) {
        return;
    }

    for (guint i = 0; i < replay.frames->length; i++) {
        XGridReplayFrame *frame = g_queue_peek_nth(replay.frames, i);
        g_free(frame->jpeg);
        g_free(frame);
    }

    g_queue_clear(replay.frames);
}

static void replay_push_locked(uint8_t *jpeg, size_t size)
{
    XGridReplayFrame *frame;

    if (replay.frames == NULL) {
        replay.frames = g_queue_new();
    }

    frame = g_new0(XGridReplayFrame, 1);
    frame->jpeg = jpeg;
    frame->size = size;
    g_queue_push_tail(replay.frames, frame);

    while (replay.frames->length > replay.max_frames) {
        XGridReplayFrame *old = g_queue_pop_head(replay.frames);
        g_free(old->jpeg);
        g_free(old);
    }
}

static bool record_mux_resampled_audio(XGridAvi *avi, FILE *source_file,
                                       size_t source_frames,
                                       size_t target_frames)
{
    enum { OUTPUT_BLOCK_FRAMES = 8192 };
    int16_t *input = NULL;
    int16_t *output = NULL;
    size_t input_capacity = 0;
    size_t output_pos = 0;
    double ratio;
    bool ok = false;

    if (source_frames == 0 || target_frames == 0) {
        return true;
    }

    if (source_frames > 1 && target_frames > 1) {
        ratio = (double)(source_frames - 1) / (double)(target_frames - 1);
        double needed = (double)(OUTPUT_BLOCK_FRAMES - 1) * ratio + 3.0;
        if (needed > (double)(SIZE_MAX / 4)) {
            record_set_error("the audio is too large to resample");
            return false;
        }
        input_capacity = (size_t)needed;
    }
    if (input_capacity < 2) {
        input_capacity = 2;
    }
    if (input_capacity > source_frames) {
        input_capacity = source_frames;
    }

    input = g_try_malloc(input_capacity * 4);
    output = g_try_malloc(OUTPUT_BLOCK_FRAMES * 4);
    if (input == NULL || output == NULL) {
        record_set_error("not enough memory for the audio");
        goto out;
    }

    while (output_pos < target_frames) {
        size_t out_count = MIN((size_t)OUTPUT_BLOCK_FRAMES,
                               target_frames - output_pos);
        double denominator =
            target_frames > 1 ? (double)(target_frames - 1) : 1.0;
        double first_pos =
            (double)output_pos * (double)(source_frames - 1) / denominator;
        double last_pos =
            (double)(output_pos + out_count - 1) *
            (double)(source_frames - 1) / denominator;
        size_t input_start = (size_t)first_pos;
        size_t input_end = (size_t)ceil(last_pos) + 1;
        size_t input_frames;

        if (input_end >= source_frames) {
            input_end = source_frames - 1;
        }
        input_frames = input_end - input_start + 1;

        if (input_frames > input_capacity) {
            int16_t *grown = g_try_realloc(input, input_frames * 4);
            if (grown == NULL) {
                record_set_error("not enough memory for the audio");
                goto out;
            }
            input = grown;
            input_capacity = input_frames;
        }

        if (xgrid_fseek(source_file, (int64_t)input_start * 4, SEEK_SET) !=
            0) {
            record_set_error("could not read the captured audio");
            goto out;
        }
        size_t got = fread(input, 4, input_frames, source_file);
        if (got < input_frames) {
            memset((uint8_t *)input + got * 4, 0,
                   (input_frames - got) * 4);
        }

        for (size_t i = 0; i < out_count; i++) {
            double position =
                (double)(output_pos + i) * (double)(source_frames - 1) /
                denominator;
            size_t index = (size_t)position;
            double fraction = 0;
            size_t relative;

            if (index >= source_frames - 1) {
                index = source_frames - 1;
            } else {
                fraction = position - (double)index;
            }
            relative = index - input_start;

            for (int channel = 0; channel < 2; channel++) {
                double a = input[relative * 2 + channel];
                double b = index + 1 < source_frames
                               ? input[(relative + 1) * 2 + channel]
                               : a;
                double value = a + (b - a) * fraction;
                output[i * 2 + channel] =
                    (int16_t)(value >= 0 ? value + 0.5 : value - 0.5);
            }
        }

        if (!avi_write_audio(avi, output, out_count)) {
            goto out;
        }
        output_pos += out_count;
    }

    ok = true;
out:
    g_free(input);
    g_free(output);
    return ok;
}

static void record_mux_live_audio_locked(void)
{
    uint64_t expected;
    size_t captured;
    bool audio_ready;

    if (live.avi.file == NULL || live.audio_file == NULL ||
        live.avi.frame_count == 0) {
        record_audio_close_locked();
        return;
    }

    expected = ((uint64_t)live.avi.frame_count * XGRID_RECORD_AUDIO_RATE +
                (uint64_t)live.avi.fps / 2) /
               (uint64_t)live.avi.fps;
    if (expected > UINT32_MAX) {
        record_set_error("the recording is too long to index its audio");
        record_audio_close_locked();
        return;
    }

    G_LOCK(xgrid_audio_lock);
    live.audio_stop = true;
    captured = (size_t)live.audio_frames;
    audio_ready = fflush(live.audio_file) == 0 &&
                  fseek(live.audio_file, 0, SEEK_SET) == 0;
    G_UNLOCK(xgrid_audio_lock);

    if (captured == 0 || captured > SIZE_MAX / 4 ||
        expected > SIZE_MAX / 4) {
        record_audio_close_locked();
        return;
    }

    if (!audio_ready) {
        record_set_error("could not rewind the captured audio");
        record_audio_close_locked();
        return;
    }

    (void)record_mux_resampled_audio(&live.avi, live.audio_file, captured,
                                     (size_t)expected);
    record_audio_close_locked();
}

bool xgrid_record_start(const char *path, int fps, int quality)
{
    bool ok = true;

    if (path == NULL || path[0] == '\0' || strlen(path) >= XGRID_AVI_MAX_PATH) {
        record_set_error("invalid recording path");
        return false;
    }

    if (fps < 1 || fps > XGRID_RECORD_MAX_FPS) {
        record_set_error("recording fps must be between 1 and %d",
                         XGRID_RECORD_MAX_FPS);
        return false;
    }

    if (quality < 1 || quality > 100) {
        record_set_error("recording quality must be between 1 and 100");
        return false;
    }

    G_LOCK(xgrid_record_lock);
    live.stopping = true;
    G_UNLOCK(xgrid_record_lock);

    xgrid_record_queue_reset(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    if (live.active && live.avi.file != NULL) {
        record_mux_live_audio_locked();
        ok = avi_close(&live.avi);
    }
    record_audio_close_locked();

    if (!ok) {
        live.active = false;
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    memset(&live.avi, 0, sizeof(live.avi));
    live.active = true;
    live.stopping = false;
    live.fps = fps;
    live.quality = quality;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
    snprintf(live.path, sizeof(live.path), "%s", path);

    /*
     * Open the audio spool at start, not on the first encoded frame: the
     * caller may write audio before the worker has opened the AVI file.
     */
    G_LOCK(xgrid_audio_lock);
    snprintf(live.audio_path, sizeof(live.audio_path), "%s.audio.tmp",
             live.path);
    live.audio_file = qemu_fopen(live.audio_path, "w+b");
    if (live.audio_file == NULL) {
        live.audio_path[0] = '\0';
    } else {
        live.audio_stop = false;
    }
    G_UNLOCK(xgrid_audio_lock);

    record_clear_error();
    G_UNLOCK(xgrid_record_lock);

    return true;
}

static void record_stop_live_locked(void)
{
    if (live.avi.file != NULL) {
        record_mux_live_audio_locked();
        avi_close(&live.avi);
    } else {
        record_audio_close_locked();
    }
    live.active = false;
    live.stopping = false;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
}

static void record_deferred_stop_live(void *opaque)
{
    (void)opaque;

    G_LOCK(xgrid_record_lock);
    if (live.stopping) {
        record_stop_live_locked();
    }
    G_UNLOCK(xgrid_record_lock);
}

static void record_deferred_clear_replay(void *opaque)
{
    (void)opaque;

    G_LOCK(xgrid_record_lock);
    if (replay.active) {
        replay_clear_locked();
    }
    G_UNLOCK(xgrid_record_lock);
}

void xgrid_record_stop(void)
{
    G_LOCK(xgrid_record_lock);
    live.stopping = true;
    G_UNLOCK(xgrid_record_lock);

    xgrid_record_queue_drain(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    record_stop_live_locked();
    G_UNLOCK(xgrid_record_lock);
}

bool xgrid_record_is_active(void)
{
    bool active;

    G_LOCK(xgrid_record_lock);
    active = live.active;
    G_UNLOCK(xgrid_record_lock);
    return active;
}

bool xgrid_record_wants_frame(void)
{
    bool wanted = false;
    int64_t now;

    G_LOCK(xgrid_record_lock);
    if (live.active || replay.active) {
        now = g_get_monotonic_time();
        wanted =
            (live.active && !live.stopping &&
             record_due(live.last_pts, live.fps, now)) ||
            (replay.active && !replay.stopping &&
             record_due(replay.last_pts, replay.fps, now));
    }
    G_UNLOCK(xgrid_record_lock);
    return wanted;
}

void xgrid_record_skip_frame(void)
{
    int64_t now;
    bool live_due;
    bool replay_due;

    G_LOCK(xgrid_record_lock);
    if (!live.active && !replay.active) {
        G_UNLOCK(xgrid_record_lock);
        return;
    }

    now = g_get_monotonic_time();
    live_due = live.active && !live.stopping &&
               record_due(live.last_pts, live.fps, now);
    replay_due = replay.active && !replay.stopping &&
                 record_due(replay.last_pts, replay.fps, now);
    if (live_due) {
        live.last_pts = record_next_pts(live.last_pts, live.fps, now);
    }
    if (replay_due) {
        replay.last_pts = record_next_pts(replay.last_pts, replay.fps, now);
    }
    G_UNLOCK(xgrid_record_lock);
}

static bool record_queue_encode(void *opaque, const uint8_t *rgb,
                                int source_width, int width, int height,
                                int64_t pts_us, int64_t now_us,
                                bool live_due, bool replay_due)
{
    bool ok = true;
    uint8_t *jpeg = NULL;
    size_t jpeg_size = 0;

    (void)opaque;
    (void)source_width;
    (void)pts_us;
    (void)now_us;

    G_LOCK(xgrid_record_lock);
    live_due = live_due && live.active;
    replay_due = replay_due && replay.active;
    if (!live_due && !replay_due) {
        G_UNLOCK(xgrid_record_lock);
        return true;
    }

    int quality = live_due ? live.quality : replay.quality;

    if (live_due && live.avi.file == NULL) {
        if (!avi_open(&live.avi, live.path, width, height, live.fps,
                      live.quality)) {
            live.active = false;
            G_UNLOCK(xgrid_record_lock);
            return false;
        }
        live.width = width;
        live.height = height;
    }

    /*
     * The AVI file is owned by the worker between start and stop: every
     * stop/start/save path drains this queue before touching it. JPEG encoding
     * and the write stay outside xgrid_record_lock so the render thread never
     * waits for them.
     */
    G_UNLOCK(xgrid_record_lock);

    if (!encode_jpeg(rgb, width, height, quality, &jpeg, &jpeg_size)) {
        return false;
    }

    if (live_due) {
        ok = avi_write_jpeg(&live.avi, jpeg, jpeg_size);
    }

    G_LOCK(xgrid_record_lock);
    if (!ok) {
        avi_close(&live.avi);
        live.active = false;
    } else if (replay_due && replay.active) {
        if (replay.width == 0) {
            replay.width = width;
            replay.height = height;
        }
        replay_push_locked(jpeg, jpeg_size);
        jpeg = NULL; /* owned by the ring */
    }
    G_UNLOCK(xgrid_record_lock);

    g_free(jpeg);
    return ok;
}

bool xgrid_record_add_frame(const uint8_t *rgb, int width, int height,
                            int64_t pts_us)
{
    bool live_due;
    bool replay_due;
    int64_t now;

    if (rgb == NULL || width <= 0 || height <= 0 ||
        width > XGRID_AVI_MAX_DIMENSION || height > XGRID_AVI_MAX_DIMENSION) {
        record_set_error("invalid frame dimensions");
        return false;
    }

    G_LOCK(xgrid_record_lock);
    if (!live.active && !replay.active) {
        G_UNLOCK(xgrid_record_lock);
        return true;
    }

    now = pts_us > 0 ? pts_us : g_get_monotonic_time();
    live_due = live.active && !live.stopping &&
               record_due(live.last_pts, live.fps, now);
    replay_due = replay.active && !replay.stopping &&
                 record_due(replay.last_pts, replay.fps, now);
    if (!live_due && !replay_due) {
        G_UNLOCK(xgrid_record_lock);
        return true;
    }

    if (live_due && live.width != 0 &&
        (live.width != width || live.height != height)) {
        record_set_error("recording resolution changed; start a new recording");
        /*
         * Queue the stop behind frames already waiting on the worker. The
         * caller can be the render thread, and queued capture leases may need
         * its capture poll before the worker can finish them; draining here
         * would deadlock.
         */
        if (xgrid_record_queue_push_barrier(
                xgrid_record_queue_get(record_queue_encode, NULL),
                record_deferred_stop_live, NULL)) {
            live.stopping = true;
        }
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (replay_due && replay.width != 0 &&
        (replay.width != width || replay.height != height)) {
        /*
         * Queue the replay reset behind old-size frames so they finish with
         * the old ring and the new generation starts fresh.
         */
        if (!xgrid_record_queue_push_barrier(
                xgrid_record_queue_get(record_queue_encode, NULL),
                record_deferred_clear_replay, NULL)) {
            G_UNLOCK(xgrid_record_lock);
            return false;
        }
    }

    if (live_due) {
        live.width = width;
        live.height = height;
        live.last_pts = record_next_pts(live.last_pts, live.fps, now);
    }
    if (replay_due) {
        replay.width = width;
        replay.height = height;
        replay.last_pts = record_next_pts(replay.last_pts, replay.fps, now);
    }

    /*
     * Create and push under the record lock so a concurrent stop/start either
     * sees this frame in the queue (and drains it) or prevents it entirely.
     * The push only copies; the encode runs on the worker.
     */
    (void)xgrid_record_queue_push(xgrid_record_queue_get(record_queue_encode,
                                                         NULL),
                                  rgb, width, width, height, pts_us, now,
                                  live_due, replay_due);
    G_UNLOCK(xgrid_record_lock);
    return true;
}

bool xgrid_record_add_capture(const XGridFrameCapture *capture, int width,
                              int height, int64_t pts_us)
{
    bool live_due;
    bool replay_due;
    int64_t now;
    bool pushed;

    if (!xgrid_frame_capture_valid(capture)) {
        return false;
    }
    if (width <= 0 || height <= 0 ||
        width > XGRID_AVI_MAX_DIMENSION || height > XGRID_AVI_MAX_DIMENSION) {
        record_set_error("invalid frame dimensions");
        capture->release(capture->opaque);
        return false;
    }

    G_LOCK(xgrid_record_lock);
    if (!live.active && !replay.active) {
        G_UNLOCK(xgrid_record_lock);
        capture->release(capture->opaque);
        return true;
    }

    now = pts_us > 0 ? pts_us : g_get_monotonic_time();
    live_due = live.active && !live.stopping &&
               record_due(live.last_pts, live.fps, now);
    replay_due = replay.active && !replay.stopping &&
                 record_due(replay.last_pts, replay.fps, now);
    if (!live_due && !replay_due) {
        G_UNLOCK(xgrid_record_lock);
        capture->release(capture->opaque);
        return true;
    }

    if (live_due && live.width != 0 &&
        (live.width != width || live.height != height)) {
        record_set_error("recording resolution changed; start a new recording");
        /*
         * The render thread can hold the queued capture leases that the
         * worker waits on, so never drain synchronously here. Put the stop
         * behind the queued frames instead and refuse this capture.
         */
        if (xgrid_record_queue_push_barrier(
                xgrid_record_queue_get(record_queue_encode, NULL),
                record_deferred_stop_live, NULL)) {
            live.stopping = true;
        }
        G_UNLOCK(xgrid_record_lock);
        capture->release(capture->opaque);
        return false;
    }

    if (replay_due && replay.width != 0 &&
        (replay.width != width || replay.height != height)) {
        /*
         * Queue the replay reset behind old-size frames so they finish with
         * the old ring and the new generation starts fresh.
         */
        if (!xgrid_record_queue_push_barrier(
                xgrid_record_queue_get(record_queue_encode, NULL),
                record_deferred_clear_replay, NULL)) {
            G_UNLOCK(xgrid_record_lock);
            capture->release(capture->opaque);
            return false;
        }
    }

    if (live_due) {
        live.width = width;
        live.height = height;
        live.last_pts = record_next_pts(live.last_pts, live.fps, now);
    }
    if (replay_due) {
        replay.width = width;
        replay.height = height;
        replay.last_pts = record_next_pts(replay.last_pts, replay.fps, now);
    }

    pushed = xgrid_record_queue_push_capture(
        xgrid_record_queue_get(record_queue_encode, NULL), capture, width,
        width, height, pts_us, now, live_due, replay_due);
    G_UNLOCK(xgrid_record_lock);
    if (!pushed) {
        capture->release(capture->opaque);
    }
    return true;
}

bool xgrid_replay_start(int seconds, int fps, int quality)
{
    if (seconds < 1 || seconds > XGRID_REPLAY_MAX_SECONDS) {
        record_set_error("replay length must be between 1 and %d seconds",
                         XGRID_REPLAY_MAX_SECONDS);
        return false;
    }

    if (fps < 1 || fps > XGRID_RECORD_MAX_FPS) {
        record_set_error("replay fps must be between 1 and %d",
                         XGRID_RECORD_MAX_FPS);
        return false;
    }

    if (quality < 1 || quality > 100) {
        record_set_error("replay quality must be between 1 and 100");
        return false;
    }

    G_LOCK(xgrid_record_lock);
    replay.stopping = true;
    G_UNLOCK(xgrid_record_lock);

    xgrid_record_queue_drain(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    replay_clear_locked();
    if (replay.frames == NULL) {
        replay.frames = g_queue_new();
    }
    replay.active = true;
    replay.stopping = false;
    replay.seconds = seconds;
    replay.fps = fps;
    replay.quality = quality;
    replay.width = 0;
    replay.height = 0;
    replay.last_pts = 0;
    G_LOCK(xgrid_audio_lock);
    replay.audio_capacity_frames = (size_t)seconds * XGRID_RECORD_AUDIO_RATE;
    replay.audio = g_try_malloc0(replay.audio_capacity_frames * 4);
    if (replay.audio == NULL) {
        replay.audio_capacity_frames = 0;
    }
    G_UNLOCK(xgrid_audio_lock);
    replay.max_frames = (uint32_t)seconds * (uint32_t)fps;
    if (replay.max_frames == 0 || replay.max_frames > XGRID_REPLAY_MAX_FRAMES) {
        replay.max_frames = XGRID_REPLAY_MAX_FRAMES;
    }
    record_clear_error();
    G_UNLOCK(xgrid_record_lock);

    return true;
}

void xgrid_replay_stop(void)
{
    G_LOCK(xgrid_record_lock);
    replay.stopping = true;
    G_UNLOCK(xgrid_record_lock);

    xgrid_record_queue_drain(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    replay_clear_locked();
    replay.active = false;
    replay.stopping = false;
    replay.width = 0;
    replay.height = 0;
    replay.last_pts = 0;
    G_UNLOCK(xgrid_record_lock);
}

bool xgrid_replay_is_active(void)
{
    bool active;
    G_LOCK(xgrid_record_lock);
    active = replay.active;
    G_UNLOCK(xgrid_record_lock);
    return active;
}

int xgrid_replay_frame_count(void)
{
    int count;
    G_LOCK(xgrid_record_lock);
    count = replay.frames == NULL ? 0 : (int)replay.frames->length;
    G_UNLOCK(xgrid_record_lock);
    return count;
}

static size_t record_replay_audio_extract_locked(int16_t *destination,
                                                 size_t max_frames)
{
    size_t capacity = replay.audio_capacity_frames;
    size_t available;
    size_t start;
    size_t first;

    if (replay.audio == NULL || capacity == 0 || replay.audio_frames == 0) {
        return 0;
    }

    available = MIN(max_frames, replay.audio_frames);
    start = (replay.audio_start + replay.audio_frames - available) % capacity;
    first = MIN(available, capacity - start);

    memcpy(destination, (uint8_t *)replay.audio + start * 4, first * 4);
    if (available > first) {
        memcpy((uint8_t *)destination + first * 4, replay.audio,
               (available - first) * 4);
    }
    return available;
}

bool xgrid_replay_save(const char *path)
{
    XGridAvi avi;
    bool ok = true;
    int count;
    int16_t *audio = NULL;
    size_t audio_frames = 0;

    if (path == NULL || path[0] == '\0' || strlen(path) >= XGRID_AVI_MAX_PATH) {
        record_set_error("invalid replay path");
        return false;
    }

    xgrid_record_queue_drain(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    count = replay.frames == NULL ? 0 : (int)replay.frames->length;
    if (count == 0) {
        record_set_error("the replay buffer has no frames");
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (!avi_open(&avi, path, replay.width, replay.height, replay.fps,
                  replay.quality)) {
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (replay.audio != NULL) {
        size_t expected = ((size_t)count * XGRID_RECORD_AUDIO_RATE +
                           (size_t)replay.fps / 2) /
                          (size_t)replay.fps;
        if (expected > 0 && expected <= UINT32_MAX) {
            size_t available;
            int16_t *source = NULL;

            G_LOCK(xgrid_audio_lock);
            available = MIN(expected, replay.audio_frames);
            if (available > 0) {
                source = g_new(int16_t, available * 2);
                available =
                    record_replay_audio_extract_locked(source, available);
            }
            G_UNLOCK(xgrid_audio_lock);

            if (source != NULL) {
                audio = record_resample_audio(source, available, expected);
                audio_frames = expected;
                g_free(source);
            }
        }
    }

    for (int i = 0; i < count; i++) {
        XGridReplayFrame *frame = g_queue_peek_nth(replay.frames, i);
        if (!avi_write_jpeg(&avi, frame->jpeg, frame->size)) {
            ok = false;
            break;
        }
    }

    if (ok) {
        for (size_t offset = 0; offset < audio_frames;
             offset += XGRID_RECORD_AUDIO_RATE) {
            size_t chunk = MIN((size_t)XGRID_RECORD_AUDIO_RATE,
                               audio_frames - offset);
            if (!avi_write_audio(&avi, audio + offset * 2, chunk)) {
                ok = false;
                break;
            }
        }
    }

    if (ok) {
        ok = avi_close(&avi);
    } else {
        fclose(avi.file);
        avi.file = NULL;
        g_array_free(avi.index, TRUE);
        avi.index = NULL;
    }
    g_free(audio);
    G_UNLOCK(xgrid_record_lock);

    if (!ok) {
        qemu_unlink(path);
    }

    return ok;
}
