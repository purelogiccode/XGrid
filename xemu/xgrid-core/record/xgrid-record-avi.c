/*
 * XGrid core-side MJPEG AVI recording and instant replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * AVI 1.0 is deliberately simple: one MJPEG video stream, one index, no audio.
 * The encoder is stb_image_write's baseline JPEG writer, so the core does not
 * depend on a host codec or a media framework. AVI 1.0 is limited to 4 GiB;
 * the writer finalizes the file cleanly at that boundary.
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include "stb_image_write.h"
#include "xgrid-record.h"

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

static char record_error[512];

static struct {
    bool active;
    char path[XGRID_AVI_MAX_PATH];
    int fps;
    int quality;
    int width;
    int height;
    int64_t last_pts;
    XGridAvi avi;
} live;

static struct {
    bool active;
    int seconds;
    int fps;
    int quality;
    int width;
    int height;
    int64_t last_pts;
    uint32_t max_frames;
    GQueue *frames;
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

const char *xgrid_record_file_extension(void)
{
    return "avi";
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
    avi_put_u32(avi, 1);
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
        ((uint64_t)avi->frame_count + 1) * XGRID_AVI_INDEX_ENTRY_SIZE + 8;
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

        max_bytes = (uint64_t)avi->max_frame * (uint64_t)avi->fps;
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
    if (live.active && live.avi.file != NULL) {
        ok = avi_close(&live.avi);
    }

    if (!ok) {
        live.active = false;
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    memset(&live.avi, 0, sizeof(live.avi));
    live.active = true;
    live.fps = fps;
    live.quality = quality;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
    snprintf(live.path, sizeof(live.path), "%s", path);
    record_clear_error();
    G_UNLOCK(xgrid_record_lock);

    return true;
}

void xgrid_record_stop(void)
{
    G_LOCK(xgrid_record_lock);
    if (live.avi.file != NULL) {
        avi_close(&live.avi);
    }
    live.active = false;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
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
            (live.active && record_due(live.last_pts, live.fps, now)) ||
            (replay.active && record_due(replay.last_pts, replay.fps, now));
    }
    G_UNLOCK(xgrid_record_lock);
    return wanted;
}

bool xgrid_record_add_frame(const uint8_t *rgb, int width, int height,
                            int64_t pts_us)
{
    bool live_due;
    bool replay_due;
    bool ok = true;
    int64_t now;
    uint8_t *jpeg = NULL;
    size_t jpeg_size = 0;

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
    live_due = live.active && record_due(live.last_pts, live.fps, now);
    replay_due = replay.active && record_due(replay.last_pts, replay.fps, now);
    if (!live_due && !replay_due) {
        G_UNLOCK(xgrid_record_lock);
        return true;
    }

    if (live_due && live.width != 0 &&
        (live.width != width || live.height != height)) {
        record_set_error("recording resolution changed; start a new recording");
        live.active = false;
        if (live.avi.file != NULL) {
            avi_close(&live.avi);
        }
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (replay_due && replay.width != 0 &&
        (replay.width != width || replay.height != height)) {
        replay_clear_locked();
        replay.width = 0;
        replay.height = 0;
    }

    if (!encode_jpeg(rgb, width, height,
                     live_due ? live.quality : replay.quality, &jpeg,
                     &jpeg_size)) {
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (live_due) {
        if (live.avi.file == NULL) {
            if (!avi_open(&live.avi, live.path, width, height, live.fps,
                          live.quality)) {
                live.active = false;
                g_free(jpeg);
                G_UNLOCK(xgrid_record_lock);
                return false;
            }
            live.width = width;
            live.height = height;
        }

        ok = avi_write_jpeg(&live.avi, jpeg, jpeg_size);
        if (!ok) {
            avi_close(&live.avi);
            live.active = false;
        }
        live.last_pts = record_next_pts(live.last_pts, live.fps, now);
    }

    if (ok && replay_due) {
        if (replay.width == 0) {
            replay.width = width;
            replay.height = height;
        }
        replay_push_locked(jpeg, jpeg_size);
        replay.last_pts = record_next_pts(replay.last_pts, replay.fps, now);
        jpeg = NULL; /* owned by the ring */
    }

    g_free(jpeg);
    G_UNLOCK(xgrid_record_lock);
    return ok;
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
    replay_clear_locked();
    if (replay.frames == NULL) {
        replay.frames = g_queue_new();
    }
    replay.active = true;
    replay.seconds = seconds;
    replay.fps = fps;
    replay.quality = quality;
    replay.width = 0;
    replay.height = 0;
    replay.last_pts = 0;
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
    replay_clear_locked();
    replay.active = false;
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

bool xgrid_replay_save(const char *path)
{
    XGridAvi avi;
    bool ok = true;
    int count;

    if (path == NULL || path[0] == '\0' || strlen(path) >= XGRID_AVI_MAX_PATH) {
        record_set_error("invalid replay path");
        return false;
    }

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

    for (int i = 0; i < count; i++) {
        XGridReplayFrame *frame = g_queue_peek_nth(replay.frames, i);
        if (!avi_write_jpeg(&avi, frame->jpeg, frame->size)) {
            ok = false;
            break;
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
    G_UNLOCK(xgrid_record_lock);

    if (!ok) {
        qemu_unlink(path);
    }

    return ok;
}
