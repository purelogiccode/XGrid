/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - video recording.
 *
 * AVI 1.0 MJPEG video + 48 kHz stereo PCM audio, mirroring the primary core's
 * MJPEG AVI fallback. Presenter captures are serially requested through the
 * host hooks; the captured JPEG frames and raw APU PCM are accumulated into a
 * single AVI with an idx1 index.
 */
#include "xgrid2_record.h"

#include <errno.h>
#include <math.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#include <process.h>
#define REC_FSEEK _fseeki64
#define REC_FTELL _ftelli64
#define REC_GETPID _getpid
#else
#include <unistd.h>
#define REC_FSEEK fseeko
#define REC_FTELL ftello
#define REC_GETPID getpid
#endif

#define RECORD_PATH_MAX 2048
#define RECORD_FRAME_PATH_MAX 512
#define RECORD_AVI_MAX_PATH 1024
#define RECORD_AUDIO_PATH_MAX 1024
#define RECORD_MAX_FRAME_BYTES (64u * 1024u * 1024u)
#define RECORD_CAPTURE_TIMEOUT_NS 5000000000ull
#define RECORD_AVI_HASINDEX 0x00000010u
#define RECORD_AVI_KEYFRAME 0x00000010u
#define RECORD_AVI_INDEX_ENTRY_SIZE 16u

typedef struct Xgrid2AviIndexEntry {
    uint32_t ckid;
    uint32_t flags;
    uint32_t offset;
    uint32_t length;
} Xgrid2AviIndexEntry;

typedef struct Xgrid2Avi {
    FILE *file;
    int width;
    int height;
    int fps;
    int quality;
    uint32_t frame_count;
    uint32_t max_frame;
    uint32_t audio_frames;
    uint32_t audio_max_chunk;
    int64_t riff_size_pos;
    int64_t movi_size_pos;
    int64_t movi_data_start;
    int64_t avih_usec_pos;
    int64_t avih_total_frames_pos;
    int64_t avih_max_bytes_pos;
    int64_t avih_suggested_pos;
    int64_t strh_scale_pos;
    int64_t strh_rate_pos;
    int64_t strh_length_pos;
    int64_t strh_suggested_pos;
    int64_t audio_length_pos;
    int64_t audio_suggested_pos;
    uint64_t duration_us;
    Xgrid2AviIndexEntry *index;
    size_t index_count;
    size_t index_capacity;
    bool failed;
} Xgrid2Avi;

static pthread_mutex_t g_record_lock = PTHREAD_MUTEX_INITIALIZER;
static Xgrid2RecordCaptureOps g_ops;
static void *g_ops_context;
static bool g_configured;

static bool g_active;
static bool g_stopping;
static bool g_capture_in_flight;
static bool g_audio_started;
static bool g_audio_captured;
static int g_fps;
static int g_quality;
static char g_path[RECORD_PATH_MAX];
static char g_audio_path[RECORD_PATH_MAX + 32];
static char g_frame_path[RECORD_FRAME_PATH_MAX];
static uint64_t g_capture_deadline_ns;
static uint64_t g_next_due_ns;
static uint64_t g_first_frame_ns;
static uint64_t g_last_tick_ns;
static char g_error[512];
static Xgrid2Avi g_avi;

static void record_set_error(const char *format, ...);

static void record_set_error(const char *format, ...)
{
    va_list args;
    va_start(args, format);
    vsnprintf(g_error, sizeof(g_error), format, args);
    va_end(args);
}

static void record_clear_error(void)
{
    g_error[0] = '\0';
}

static void build_frame_path(char *out, size_t capacity)
{
    const char *base = getenv("TMPDIR");
#ifdef _WIN32
    if (base == NULL || base[0] == '\0') {
        base = getenv("TEMP");
    }
    if (base == NULL || base[0] == '\0') {
        base = getenv("TMP");
    }
#endif
    if (base == NULL || base[0] == '\0') {
        base = ".";
    }
    const size_t length = strlen(base);
    const char *separator =
        length > 0 && (base[length - 1] == '/' || base[length - 1] == '\\')
            ? ""
            : "/";
    int written = snprintf(out, capacity, "%s%sxgrid2-record-%d.jpg", base,
                           separator, (int)REC_GETPID());
    if (written <= 0 || (size_t)written >= capacity || written >= 500) {
        snprintf(out, capacity, "xgrid2-record-%d.jpg", (int)REC_GETPID());
    }
}

static bool jpeg_dimensions(const uint8_t *data, size_t size, int *width,
                            int *height)
{
    if (data == NULL || size < 4 || data[0] != 0xff || data[1] != 0xd8) {
        return false;
    }
    size_t at = 2;
    while (at + 1 < size) {
        if (data[at] != 0xff) {
            return false;
        }
        while (at < size && data[at] == 0xff) {
            at++;
        }
        if (at >= size) {
            return false;
        }
        const uint8_t marker = data[at++];
        if (marker == 0xd8 || marker == 0xd9 || marker == 0x01 ||
            (marker >= 0xd0 && marker <= 0xd7)) {
            continue;
        }
        if (marker == 0xda) {
            return false;
        }
        if (at + 2 > size) {
            return false;
        }
        const size_t length = ((size_t)data[at] << 8) | data[at + 1];
        if (length < 2 || at + length > size) {
            return false;
        }
        const bool sof =
            marker == 0xc0 || marker == 0xc1 || marker == 0xc2 ||
            marker == 0xc3 || marker == 0xc5 || marker == 0xc6 ||
            marker == 0xc7 || marker == 0xc9 || marker == 0xca ||
            marker == 0xcb || marker == 0xcd || marker == 0xce ||
            marker == 0xcf;
        if (sof) {
            if (length < 7) {
                return false;
            }
            const int h = ((int)data[at + 3] << 8) | data[at + 4];
            const int w = ((int)data[at + 5] << 8) | data[at + 6];
            if (w <= 0 || h <= 0 || w > 16384 || h > 16384) {
                return false;
            }
            *width = w;
            *height = h;
            return true;
        }
        at += length;
    }
    return false;
}

static int64_t avi_here(Xgrid2Avi *avi)
{
    const int64_t position = REC_FTELL(avi->file);
    if (position < 0) {
        avi->failed = true;
        return 0;
    }
    return position;
}

static bool avi_put_bytes(Xgrid2Avi *avi, const void *data, size_t size)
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

static bool avi_put_fourcc(Xgrid2Avi *avi, const char tag[4])
{
    return avi_put_bytes(avi, tag, 4);
}

static bool avi_put_u16(Xgrid2Avi *avi, uint16_t value)
{
    const uint8_t bytes[2] = { (uint8_t)value, (uint8_t)(value >> 8) };
    return avi_put_bytes(avi, bytes, sizeof(bytes));
}

static bool avi_put_u32(Xgrid2Avi *avi, uint32_t value)
{
    const uint8_t bytes[4] = { (uint8_t)value, (uint8_t)(value >> 8),
                               (uint8_t)(value >> 16), (uint8_t)(value >> 24) };
    return avi_put_bytes(avi, bytes, sizeof(bytes));
}

static void avi_patch_u32(Xgrid2Avi *avi, int64_t position, uint32_t value)
{
    if (avi->failed || position < 0) {
        return;
    }
    const int64_t restore = avi_here(avi);
    if (avi->failed || REC_FSEEK(avi->file, position, SEEK_SET) != 0) {
        avi->failed = true;
        return;
    }
    const uint8_t bytes[4] = { (uint8_t)value, (uint8_t)(value >> 8),
                               (uint8_t)(value >> 16), (uint8_t)(value >> 24) };
    if (fwrite(bytes, 1, sizeof(bytes), avi->file) != sizeof(bytes)) {
        avi->failed = true;
        return;
    }
    if (REC_FSEEK(avi->file, restore, SEEK_SET) != 0) {
        avi->failed = true;
    }
}

static void avi_write_fixed_list_size(Xgrid2Avi *avi, int64_t list_start)
{
    const int64_t end = avi_here(avi);
    if (end >= list_start + 8 && end - (list_start + 8) <= UINT32_MAX) {
        avi_patch_u32(avi, list_start + 4, (uint32_t)(end - (list_start + 8)));
    }
}

static bool avi_open_locked(const char *path, int width, int height, int fps,
                            int quality)
{
    Xgrid2Avi *avi = &g_avi;
    memset(avi, 0, sizeof(*avi));
    avi->width = width;
    avi->height = height;
    avi->fps = fps;
    avi->quality = quality;

    avi->file = fopen(path, "wb");
    if (avi->file == NULL) {
        record_set_error("cannot open the recording file: %s (%s)", path,
                         strerror(errno));
        return false;
    }

    avi_put_fourcc(avi, "RIFF");
    avi->riff_size_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_fourcc(avi, "AVI ");

    const int64_t hdrl_start = avi_here(avi);
    avi_put_fourcc(avi, "LIST");
    avi_put_u32(avi, 0);
    avi_put_fourcc(avi, "hdrl");

    avi_put_fourcc(avi, "avih");
    avi_put_u32(avi, 56);
    avi->avih_usec_pos = avi_here(avi);
    avi_put_u32(avi, (uint32_t)(1000000 / fps));
    avi->avih_max_bytes_pos = avi_here(avi);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, 0);
    avi_put_u32(avi, RECORD_AVI_HASINDEX);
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

    const int64_t strl_start = avi_here(avi);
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
    avi->strh_scale_pos = avi_here(avi);
    avi_put_u32(avi, 1);
    avi->strh_rate_pos = avi_here(avi);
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

    const int64_t audio_strl_start = avi_here(avi);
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
    avi_put_u32(avi, XGRID2_RECORD_AUDIO_RATE);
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
    avi_put_u16(avi, 2);
    avi_put_u32(avi, XGRID2_RECORD_AUDIO_RATE);
    avi_put_u32(avi, XGRID2_RECORD_AUDIO_RATE * 4);
    avi_put_u16(avi, 4);
    avi_put_u16(avi, 16);
    avi_put_u16(avi, 0);
    avi_write_fixed_list_size(avi, audio_strl_start);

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
        return false;
    }
    return true;
}

static bool avi_add_index_locked(uint32_t ckid, uint32_t flags, uint32_t offset,
                                 uint32_t length)
{
    Xgrid2Avi *avi = &g_avi;
    if (avi->index_count == avi->index_capacity) {
        const size_t capacity =
            avi->index_capacity == 0 ? 64u : avi->index_capacity * 2u;
        Xgrid2AviIndexEntry *grown = realloc(
            avi->index, capacity * sizeof(Xgrid2AviIndexEntry));
        if (grown == NULL) {
            record_set_error("not enough memory for the AVI index");
            avi->failed = true;
            return false;
        }
        avi->index = grown;
        avi->index_capacity = capacity;
    }
    Xgrid2AviIndexEntry *entry = &avi->index[avi->index_count++];
    entry->ckid = ckid;
    entry->flags = flags;
    entry->offset = offset;
    entry->length = length;
    return true;
}

static bool avi_write_jpeg_locked(const uint8_t *jpeg, size_t size)
{
    Xgrid2Avi *avi = &g_avi;
    if (avi->failed) {
        return false;
    }
    if (jpeg == NULL || size == 0 || size > UINT32_MAX) {
        record_set_error("the captured frame is too large for AVI");
        return false;
    }
    const int64_t chunk_start = avi_here(avi);
    const uint64_t projected =
        (uint64_t)chunk_start + 8u + size + (size & 1u);
    const uint64_t index_bytes =
        ((uint64_t)avi->index_count + 1u) * RECORD_AVI_INDEX_ENTRY_SIZE + 8u;
    if (projected + index_bytes > UINT32_MAX) {
        record_set_error("recording reached the 4 GiB AVI 1.0 limit");
        return false;
    }

    avi_put_fourcc(avi, "00dc");
    avi_put_u32(avi, (uint32_t)size);
    avi_put_bytes(avi, jpeg, size);
    if ((size & 1u) != 0) {
        avi_put_bytes(avi, "", 1);
    }
    if (avi->failed) {
        record_set_error("cannot write an AVI frame");
        return false;
    }

    const uint32_t offset =
        (uint32_t)(chunk_start - (avi->movi_data_start - 4));
    if (!avi_add_index_locked(0x63643030u, RECORD_AVI_KEYFRAME, offset,
                              (uint32_t)size)) {
        return false;
    }
    avi->frame_count++;
    if (size > avi->max_frame) {
        avi->max_frame = (uint32_t)size;
    }
    return true;
}

static bool avi_write_audio_locked(const int16_t *samples, size_t frames)
{
    Xgrid2Avi *avi = &g_avi;
    if (avi->failed) {
        return false;
    }
    if (frames == 0) {
        return true;
    }
    if (samples == NULL || frames > UINT32_MAX / 4u) {
        record_set_error("audio chunk is too large for AVI");
        return false;
    }
    const size_t size = frames * 4u;
    const int64_t chunk_start = avi_here(avi);
    const uint64_t projected = (uint64_t)chunk_start + 8u + size;
    const uint64_t index_bytes =
        ((uint64_t)avi->index_count + 1u) * RECORD_AVI_INDEX_ENTRY_SIZE + 8u;
    if (projected + index_bytes > UINT32_MAX) {
        record_set_error("recording reached the 4 GiB AVI 1.0 limit");
        return false;
    }

    avi_put_fourcc(avi, "01wb");
    avi_put_u32(avi, (uint32_t)size);
    avi_put_bytes(avi, samples, size);
    const uint32_t offset =
        (uint32_t)(chunk_start - (avi->movi_data_start - 4));
    if (!avi_add_index_locked(0x62773130u, 0, offset, (uint32_t)size)) {
        return false;
    }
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

static bool avi_close_locked(void)
{
    Xgrid2Avi *avi = &g_avi;
    if (avi->file == NULL) {
        return true;
    }
    const int64_t idx_start = avi_here(avi);
    const uint32_t index_size =
        (uint32_t)(avi->index_count * RECORD_AVI_INDEX_ENTRY_SIZE);
    avi_put_fourcc(avi, "idx1");
    avi_put_u32(avi, index_size);
    avi_put_bytes(avi, avi->index, index_size);
    const int64_t file_end = avi_here(avi);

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
        double effective_fps = (double)avi->fps;
        if (avi->duration_us > 0 && avi->frame_count > 0) {
            const double rate_double =
                (double)avi->frame_count * 1000000000.0 /
                (double)avi->duration_us;
            uint32_t rate = rate_double >= (double)UINT32_MAX
                                ? UINT32_MAX
                                : (uint32_t)llround(rate_double);
            if (rate == 0) {
                rate = 1;
            }
            uint32_t usec =
                (uint32_t)((avi->duration_us + avi->frame_count / 2u) /
                           avi->frame_count);
            if (usec == 0) {
                usec = 1;
            }
            avi_patch_u32(avi, avi->avih_usec_pos, usec);
            avi_patch_u32(avi, avi->strh_scale_pos, 1000u);
            avi_patch_u32(avi, avi->strh_rate_pos, rate);
            effective_fps = (double)avi->frame_count * 1000000.0 /
                            (double)avi->duration_us;
        }
        const uint64_t max_bytes =
            (uint64_t)((double)avi->max_frame * effective_fps) +
            (uint64_t)XGRID2_RECORD_AUDIO_RATE * 4u;
        avi_patch_u32(avi, avi->avih_max_bytes_pos,
                      max_bytes > UINT32_MAX ? UINT32_MAX
                                             : (uint32_t)max_bytes);
    }
    if (fclose(avi->file) != 0) {
        avi->failed = true;
    }
    avi->file = NULL;
    free(avi->index);
    avi->index = NULL;
    avi->index_count = 0;
    avi->index_capacity = 0;
    if (avi->failed) {
        if (g_error[0] == '\0') {
            record_set_error("the recording file could not be finalized");
        }
        return false;
    }
    return true;
}

static bool mux_audio_locked(void)
{
    Xgrid2Avi *avi = &g_avi;
    if (avi->file == NULL || avi->frame_count == 0 ||
        g_audio_path[0] == '\0' || !g_audio_captured) {
        return true;
    }
    FILE *source = fopen(g_audio_path, "rb");
    if (source == NULL) {
        return true;
    }
    if (REC_FSEEK(source, 0, SEEK_END) != 0) {
        fclose(source);
        return true;
    }
    const int64_t bytes = REC_FTELL(source);
    if (bytes <= 0 || (bytes % 4) != 0) {
        fclose(source);
        return true;
    }
    const size_t source_frames = (size_t)(bytes / 4);
    uint64_t expected64;
    if (avi->duration_us > 0) {
        expected64 =
            (avi->duration_us * XGRID2_RECORD_AUDIO_RATE + 500000u) /
            1000000u;
    } else {
        expected64 =
            ((uint64_t)avi->frame_count * XGRID2_RECORD_AUDIO_RATE +
             (uint64_t)avi->fps / 2u) /
            (uint64_t)avi->fps;
    }
    if (expected64 == 0 || expected64 > UINT32_MAX) {
        fclose(source);
        return true;
    }

    enum { OUTPUT_BLOCK_FRAMES = 8192 };
    const size_t target_frames = (size_t)expected64;
    int16_t *output = malloc(OUTPUT_BLOCK_FRAMES * 2u * sizeof(int16_t));
    if (output == NULL) {
        fclose(source);
        record_set_error("not enough memory for the recorded audio");
        return false;
    }

    if (source_frames == target_frames) {
        size_t done = 0;
        bool ok = true;
        while (done < target_frames) {
            const size_t count =
                target_frames - done > OUTPUT_BLOCK_FRAMES
                    ? OUTPUT_BLOCK_FRAMES
                    : target_frames - done;
            const size_t got = fread(output, 4, count, source);
            if (got < count) {
                memset((uint8_t *)output + got * 4u, 0,
                       (count - got) * 4u);
            }
            if (!avi_write_audio_locked(output, count)) {
                ok = false;
                break;
            }
            done += count;
        }
        free(output);
        fclose(source);
        return ok;
    }

    int16_t *input = NULL;
    size_t input_capacity = 0;
    size_t out_pos = 0;
    bool ok = true;
    const double source_span =
        source_frames > 1 ? (double)(source_frames - 1) : 1.0;
    const double target_span =
        target_frames > 1 ? (double)(target_frames - 1) : 1.0;
    while (ok && out_pos < target_frames) {
        const size_t out_count =
            target_frames - out_pos > OUTPUT_BLOCK_FRAMES
                ? OUTPUT_BLOCK_FRAMES
                : target_frames - out_pos;
        const double first_pos =
            (double)out_pos * source_span / target_span;
        const double last_pos =
            (double)(out_pos + out_count - 1u) * source_span / target_span;
        size_t input_start = (size_t)first_pos;
        size_t input_end = (size_t)ceil(last_pos) + 1u;
        if (input_end >= source_frames) {
            input_end = source_frames - 1u;
        }
        if (input_start > input_end) {
            input_start = input_end;
        }
        const size_t input_frames = input_end - input_start + 1u;
        if (input_frames > input_capacity) {
            int16_t *grown = realloc(input, input_frames * 2u * sizeof(int16_t));
            if (grown == NULL) {
                record_set_error("not enough memory for the recorded audio");
                ok = false;
                break;
            }
            input = grown;
            input_capacity = input_frames;
        }
        if (REC_FSEEK(source, (int64_t)input_start * 4, SEEK_SET) != 0) {
            record_set_error("could not read the recorded audio");
            ok = false;
            break;
        }
        const size_t got = fread(input, 4, input_frames, source);
        if (got < input_frames) {
            memset((uint8_t *)input + got * 4u, 0,
                   (input_frames - got) * 4u);
        }
        for (size_t i = 0; i < out_count; i++) {
            const double position =
                (double)(out_pos + i) * source_span / target_span;
            size_t index = (size_t)position;
            double fraction = 0.0;
            if (index >= source_frames - 1u) {
                index = source_frames - 1u;
            } else {
                fraction = position - (double)index;
            }
            const size_t relative = index - input_start;
            for (int channel = 0; channel < 2; channel++) {
                const double a = input[relative * 2u + (size_t)channel];
                const double b =
                    index + 1u < source_frames
                        ? input[(relative + 1u) * 2u + (size_t)channel]
                        : a;
                const double value = a + (b - a) * fraction;
                output[i * 2u + (size_t)channel] =
                    (int16_t)(value >= 0 ? value + 0.5 : value - 0.5);
            }
        }
        if (!avi_write_audio_locked(output, out_count)) {
            ok = false;
            break;
        }
        out_pos += out_count;
    }
    free(input);
    free(output);
    fclose(source);
    return ok;
}

static void release_capture_locked(void)
{
    if (!g_capture_in_flight) {
        return;
    }
    g_capture_in_flight = false;
    if (g_ops.release != NULL) {
        g_ops.release(g_ops_context);
    }
}

static void remove_temp_files_locked(void)
{
    if (g_frame_path[0] != '\0') {
        remove(g_frame_path);
    }
    if (g_audio_path[0] != '\0') {
        remove(g_audio_path);
    }
}

static void finalize_locked(uint64_t now_ns)
{
    if (g_audio_started) {
        if (g_ops.audio_stop != NULL) {
            g_ops.audio_stop(g_ops_context);
        }
        g_audio_started = false;
    }
    if (g_avi.frame_count > 0 && g_first_frame_ns > 0 &&
        now_ns > g_first_frame_ns) {
        g_avi.duration_us = (now_ns - g_first_frame_ns) / 1000u;
    }
    if (g_avi.file != NULL) {
        if (!mux_audio_locked() && g_error[0] == '\0') {
            record_set_error("the recorded audio could not be muxed");
        }
        (void)avi_close_locked();
    }
    remove_temp_files_locked();
    g_active = false;
    g_stopping = false;
    g_capture_in_flight = false;
    g_audio_started = false;
    g_audio_captured = false;
    g_next_due_ns = 0;
    g_first_frame_ns = 0;
    g_last_tick_ns = 0;
    g_audio_path[0] = '\0';
}

static bool append_captured_frame_locked(void)
{
    FILE *file = fopen(g_frame_path, "rb");
    if (file == NULL) {
        record_set_error("cannot read the captured frame: %s",
                         strerror(errno));
        return false;
    }
    if (REC_FSEEK(file, 0, SEEK_END) != 0) {
        fclose(file);
        record_set_error("cannot read the captured frame");
        return false;
    }
    const int64_t length = REC_FTELL(file);
    if (length <= 0 || (uint64_t)length > RECORD_MAX_FRAME_BYTES) {
        fclose(file);
        record_set_error("the captured frame has an invalid size");
        return false;
    }
    if (REC_FSEEK(file, 0, SEEK_SET) != 0) {
        fclose(file);
        record_set_error("cannot read the captured frame");
        return false;
    }
    uint8_t *data = malloc((size_t)length);
    if (data == NULL) {
        fclose(file);
        record_set_error("not enough memory for a captured frame");
        return false;
    }
    const size_t got = fread(data, 1, (size_t)length, file);
    fclose(file);
    if (got != (size_t)length) {
        free(data);
        record_set_error("could not read the captured frame");
        return false;
    }

    int width = 0;
    int height = 0;
    if (!jpeg_dimensions(data, got, &width, &height)) {
        free(data);
        record_set_error("the captured frame is not a readable JPEG");
        return false;
    }

    if (g_avi.file == NULL) {
        if (!avi_open_locked(g_path, width, height, g_fps, g_quality)) {
            free(data);
            return false;
        }
        if (!g_audio_started && g_ops.audio_start != NULL &&
            g_audio_path[0] != '\0') {
            g_ops.audio_start(g_audio_path, g_ops_context);
            FILE *probe = fopen(g_audio_path, "rb");
            if (probe != NULL) {
                fclose(probe);
                g_audio_started = true;
                g_audio_captured = true;
            }
        }
    } else if (width != g_avi.width || height != g_avi.height) {
        free(data);
        record_set_error(
            "the picture size changed during recording; recording stopped");
        return false;
    }

    const bool written = avi_write_jpeg_locked(data, got);
    free(data);
    return written;
}

static void fail_recording_locked(void)
{
    g_active = false;
    g_stopping = true;
}

void xgrid2_record_configure(const Xgrid2RecordCaptureOps *ops, void *context)
{
    pthread_mutex_lock(&g_record_lock);
    if (ops != NULL) {
        g_ops = *ops;
    } else {
        memset(&g_ops, 0, sizeof(g_ops));
    }
    g_ops_context = context;
    g_configured = true;
    pthread_mutex_unlock(&g_record_lock);
}

void xgrid2_record_shutdown(void)
{
    pthread_mutex_lock(&g_record_lock);
    if (g_active) {
        g_active = false;
        g_stopping = true;
    }
    if (g_capture_in_flight) {
        release_capture_locked();
    }
    if (g_stopping || g_avi.file != NULL || g_audio_started) {
        finalize_locked(g_last_tick_ns);
    }
    g_path[0] = '\0';
    g_frame_path[0] = '\0';
    g_audio_path[0] = '\0';
    pthread_mutex_unlock(&g_record_lock);
}

bool xgrid2_record_start(const char *path, int fps, int quality,
                         int encoder_preference)
{
    pthread_mutex_lock(&g_record_lock);
    if (!g_configured) {
        record_set_error("recording capture is not configured");
        pthread_mutex_unlock(&g_record_lock);
        return false;
    }
    if (g_active || g_stopping) {
        record_set_error("a recording is already active");
        pthread_mutex_unlock(&g_record_lock);
        return false;
    }
    if (path == NULL || path[0] == '\0' ||
        strlen(path) >= RECORD_PATH_MAX - 32 ||
        strlen(path) + strlen(".audio.tmp") >= RECORD_AUDIO_PATH_MAX) {
        record_set_error("invalid recording path");
        pthread_mutex_unlock(&g_record_lock);
        return false;
    }
    if (fps < 1 || (uint32_t)fps > XGRID2_RECORD_MAX_FPS) {
        record_set_error("recording fps must be between 1 and %u",
                         XGRID2_RECORD_MAX_FPS);
        pthread_mutex_unlock(&g_record_lock);
        return false;
    }
    if (quality < 1 || quality > 100) {
        record_set_error("recording quality must be between 1 and 100");
        pthread_mutex_unlock(&g_record_lock);
        return false;
    }
    if (encoder_preference < 0 || encoder_preference > 7) {
        record_set_error("unknown recording encoder preference");
        pthread_mutex_unlock(&g_record_lock);
        return false;
    }

    memset(&g_avi, 0, sizeof(g_avi));
    record_clear_error();
    snprintf(g_path, sizeof(g_path), "%s", path);
    snprintf(g_audio_path, sizeof(g_audio_path), "%s.audio.tmp", path);
    remove(g_audio_path);
    build_frame_path(g_frame_path, sizeof(g_frame_path));
    g_fps = fps;
    g_quality = quality;
    g_active = true;
    g_stopping = false;
    g_capture_in_flight = false;
    g_audio_started = false;
    g_audio_captured = false;
    g_capture_deadline_ns = 0;
    g_next_due_ns = 0;
    g_first_frame_ns = 0;
    g_last_tick_ns = 0;
    pthread_mutex_unlock(&g_record_lock);
    return true;
}

void xgrid2_record_stop(void)
{
    pthread_mutex_lock(&g_record_lock);
    if (g_active) {
        g_active = false;
        g_stopping = true;
    }
    pthread_mutex_unlock(&g_record_lock);
}

bool xgrid2_record_active(void)
{
    pthread_mutex_lock(&g_record_lock);
    const bool active = g_active;
    pthread_mutex_unlock(&g_record_lock);
    return active;
}

void xgrid2_record_error_copy(char *out, size_t size)
{
    if (out == NULL || size == 0) {
        return;
    }
    pthread_mutex_lock(&g_record_lock);
    snprintf(out, size, "%s", g_error);
    pthread_mutex_unlock(&g_record_lock);
}

const char *xgrid2_record_extension(void)
{
    return "avi";
}

const char *xgrid2_record_encoder(void)
{
    return "mjpeg";
}

void xgrid2_record_tick(uint64_t now_ns)
{
    pthread_mutex_lock(&g_record_lock);
    if (!g_configured || (!g_active && !g_stopping)) {
        pthread_mutex_unlock(&g_record_lock);
        return;
    }
    g_last_tick_ns = now_ns;

    if (g_capture_in_flight) {
        char why[160] = "";
        int result = -1;
        if (g_ops.poll != NULL) {
            result = g_ops.poll(g_frame_path, why, sizeof(why), g_ops_context);
        } else {
            snprintf(why, sizeof(why), "no presenter capture is configured");
        }
        if (result == 0) {
            if (now_ns >= g_capture_deadline_ns) {
                record_set_error("no picture was captured in time");
                release_capture_locked();
                fail_recording_locked();
            } else {
                pthread_mutex_unlock(&g_record_lock);
                return;
            }
        } else if (result > 0) {
            const uint32_t frames_before = g_avi.frame_count;
            const bool appended = append_captured_frame_locked();
            remove(g_frame_path);
            release_capture_locked();
            if (!appended) {
                fail_recording_locked();
            } else if (frames_before == 0) {
                g_first_frame_ns = now_ns;
            }
        } else {
            record_set_error("%s",
                             why[0] != '\0'
                                 ? why
                                 : "the presenter could not capture a frame");
            release_capture_locked();
            fail_recording_locked();
        }
    }

    if (g_active && !g_capture_in_flight &&
        (g_next_due_ns == 0 || now_ns >= g_next_due_ns)) {
        bool requested = false;
        if (g_ops.request != NULL &&
            g_ops.request(g_frame_path, g_quality, g_ops_context)) {
            requested = true;
        }
        if (requested) {
            g_capture_in_flight = true;
            g_capture_deadline_ns = now_ns + RECORD_CAPTURE_TIMEOUT_NS;
            const uint64_t interval =
                1000000000ull / (uint64_t)g_fps;
            if (g_next_due_ns == 0) {
                g_next_due_ns = now_ns + interval;
            } else {
                g_next_due_ns += interval;
                if (g_next_due_ns + 2u * interval < now_ns) {
                    g_next_due_ns = now_ns + interval;
                }
            }
        }
    }

    if (g_stopping && !g_capture_in_flight) {
        finalize_locked(now_ns);
    }
    pthread_mutex_unlock(&g_record_lock);
}
