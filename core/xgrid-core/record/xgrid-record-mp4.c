/*
 * XGrid core-side H.264 MP4 recording and instant replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * x264 receives the core's composed RGB picture and produces AVCC samples.
 * The MP4 writer stores one AVC video track and writes its index when the
 * recording stops. The replay ring keeps encoded samples, not raw frames.
 */

#include "qemu/osdep.h"

#include <math.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include <x264.h>

#include "xgrid-mp4.h"
#include "xgrid-record.h"
#include "xgrid-record-queue.h"

#define XGRID_RECORD_MAX_PATH 1024
#define XGRID_RECORD_MAX_DIMENSION 16384
#define XGRID_RECORD_MAX_QUALITY 100
#define XGRID_RECORD_MIN_QUALITY 1

#ifdef _WIN32
#define record_fseek _fseeki64
#else
#define record_fseek(file, offset, whence) \
    fseeko((file), (off_t)(offset), (whence))
#endif

typedef struct XGridEncodedFrame {
    uint8_t *data;
    size_t size;
    bool keyframe;
} XGridEncodedFrame;

typedef struct XGridEncoder {
    x264_t *encoder;
    x264_param_t param;
    x264_picture_t picture;
    int width;
    int height;
    int fps;
    int quality;
    int64_t frame_index;
    uint8_t *avcc;
    size_t avcc_size;
    bool force_idr;
} XGridEncoder;

G_LOCK_DEFINE_STATIC(xgrid_record_lock);
G_LOCK_DEFINE_STATIC(xgrid_audio_lock);

static char record_error[512];
static XGridEncoder *encoder;

static struct {
    bool active;
    bool stopping;
    char path[XGRID_RECORD_MAX_PATH];
    char audio_path[XGRID_RECORD_MAX_PATH + 16];
    int fps;
    int quality;
    int width;
    int height;
    int64_t last_pts;
    uint64_t video_frames;
    uint64_t audio_frames;
    FILE *audio_file;
    bool audio_failed;
    bool audio_stop;
    XGridMp4Writer *writer;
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
    uint8_t *avcc;
    size_t avcc_size;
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
    return "mp4";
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

    /* The ring is filled in order; overflow drops the oldest frames. */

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

static int64_t record_interval(int fps)
{
    return fps > 0 ? 1000000 / fps : 0;
}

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

static int record_crf(int quality)
{
    int crf = 43 - (quality * 25) / 100;

    if (crf < 18) {
        return 18;
    }
    if (crf > 40) {
        return 40;
    }
    return crf;
}

static void record_encoded_frame_free(XGridEncodedFrame *frame)
{
    if (frame != NULL) {
        g_free(frame->data);
        g_free(frame);
    }
}

static void record_replay_free_frames_locked(void)
{
    if (replay.frames == NULL) {
        return;
    }

    while (!g_queue_is_empty(replay.frames)) {
        XGridEncodedFrame *frame = g_queue_pop_head(replay.frames);
        record_encoded_frame_free(frame);
    }

    g_queue_free(replay.frames);
    replay.frames = NULL;
}

static void record_replay_clear_ring_locked(void)
{
    record_replay_free_frames_locked();
    g_free(replay.avcc);
    replay.avcc = NULL;
    replay.avcc_size = 0;
    G_LOCK(xgrid_audio_lock);
    g_free(replay.audio);
    replay.audio = NULL;
    replay.audio_capacity_frames = 0;
    replay.audio_start = 0;
    replay.audio_frames = 0;
    G_UNLOCK(xgrid_audio_lock);
}

static void record_replay_clear_locked(void)
{
    record_replay_clear_ring_locked();
    replay.width = 0;
    replay.height = 0;
}

static void record_encoder_close(void)
{
    if (encoder == NULL) {
        return;
    }

    if (encoder->encoder != NULL) {
        x264_encoder_close(encoder->encoder);
    }
    x264_picture_clean(&encoder->picture);
    g_free(encoder->avcc);
    g_free(encoder);
    encoder = NULL;
}

static bool record_build_avcc(x264_nal_t *nals, int count, uint8_t **avcc,
                              size_t *avcc_size)
{
    const uint8_t *sps = NULL;
    const uint8_t *pps = NULL;
    int sps_size = 0;
    int pps_size = 0;
    GByteArray *record;

    for (int i = 0; i < count; i++) {
        x264_nal_t *nal = &nals[i];

        if (nal->i_payload <= 4) {
            continue;
        }

        const uint8_t *data = nal->p_payload + 4;
        int size = nal->i_payload - 4;
        int type = data[0] & 0x1F;

        if (type == 7 && sps == NULL) {
            sps = data;
            sps_size = size;
        } else if (type == 8 && pps == NULL) {
            pps = data;
            pps_size = size;
        }
    }

    if (sps == NULL || pps == NULL || sps_size < 4) {
        record_set_error("the encoder did not produce SPS/PPS headers");
        return false;
    }

    record = g_byte_array_new();
    guint8 version = 1;
    guint8 profile = sps[1];
    guint8 compatibility = sps[2];
    guint8 level = sps[3];
    guint8 length_size = 0xFC | 3;
    guint8 sps_count = 0xE0 | 1;
    guint8 pps_count = 1;

    g_byte_array_append(record, &version, 1);
    g_byte_array_append(record, &profile, 1);
    g_byte_array_append(record, &compatibility, 1);
    g_byte_array_append(record, &level, 1);
    g_byte_array_append(record, &length_size, 1);
    g_byte_array_append(record, &sps_count, 1);
    guint8 sps_length[2] = { (guint8)(sps_size >> 8), (guint8)sps_size };
    g_byte_array_append(record, sps_length, 2);
    g_byte_array_append(record, sps, sps_size);
    g_byte_array_append(record, &pps_count, 1);
    guint8 pps_length[2] = { (guint8)(pps_size >> 8), (guint8)pps_size };
    g_byte_array_append(record, pps_length, 2);
    g_byte_array_append(record, pps, pps_size);

    *avcc_size = record->len;
    *avcc = g_byte_array_free(record, FALSE);
    return true;
}

static bool record_encoder_open(int width, int height, int fps, int quality)
{
    XGridEncoder *next;
    x264_nal_t *nals = NULL;
    int nal_count = 0;

    if ((width & 1) != 0 || (height & 1) != 0) {
        record_set_error("the H.264 encoder needs an even picture size");
        return false;
    }

    next = g_new0(XGridEncoder, 1);
    next->width = width;
    next->height = height;
    next->fps = fps;
    next->quality = quality;
    next->force_idr = true;

    if (x264_param_default_preset(&next->param, "veryfast", "zerolatency") <
        0) {
        record_set_error("x264 could not initialise its encoder parameters");
        g_free(next);
        return false;
    }

    next->param.i_width = width;
    next->param.i_height = height;
    next->param.i_csp = X264_CSP_I420;
    next->param.i_fps_num = fps;
    next->param.i_fps_den = 1;
    next->param.b_vfr_input = 0;
    next->param.b_annexb = 0;
    next->param.b_aud = 0;
    next->param.i_bframe = 0;
    next->param.i_keyint_max = MAX(1, fps);
    next->param.i_keyint_min = MAX(1, fps / 2);
    next->param.rc.i_rc_method = X264_RC_CRF;
    next->param.rc.f_rf_constant = record_crf(quality);
    next->param.rc.f_rf_constant_max = record_crf(quality);
    next->param.vui.b_fullrange = 0;
    next->param.i_log_level = X264_LOG_ERROR;

    if (x264_param_apply_profile(&next->param, "high") < 0) {
        record_set_error("x264 rejected the H.264 High profile");
        g_free(next);
        return false;
    }

    next->encoder = x264_encoder_open(&next->param);
    if (next->encoder == NULL) {
        record_set_error("x264 could not open the encoder");
        g_free(next);
        return false;
    }

    if (x264_picture_alloc(&next->picture, X264_CSP_I420, width, height) < 0) {
        record_set_error("x264 could not allocate the picture buffer");
        x264_encoder_close(next->encoder);
        g_free(next);
        return false;
    }

    if (x264_encoder_headers(next->encoder, &nals, &nal_count) < 0 ||
        !record_build_avcc(nals, nal_count, &next->avcc, &next->avcc_size)) {
        x264_picture_clean(&next->picture);
        x264_encoder_close(next->encoder);
        g_free(next);
        return false;
    }

    encoder = next;
    return true;
}

static uint8_t clamp_byte(int value)
{
    if (value < 0) {
        return 0;
    }
    if (value > 255) {
        return 255;
    }
    return (uint8_t)value;
}

static void record_rgb_to_i420(const uint8_t *rgb, int source_width, int width,
                               int height, x264_picture_t *picture)
{
    uint8_t *y_plane = picture->img.plane[0];
    uint8_t *u_plane = picture->img.plane[1];
    uint8_t *v_plane = picture->img.plane[2];
    int y_stride = picture->img.i_stride[0];
    int u_stride = picture->img.i_stride[1];
    int v_stride = picture->img.i_stride[2];

    for (int row = 0; row < height; row += 2) {
        int rows = MIN(2, height - row);

        for (int column = 0; column < width; column += 2) {
            int columns = MIN(2, width - column);
            int count = rows * columns;
            int r_sum = 0;
            int g_sum = 0;
            int b_sum = 0;

            for (int dy = 0; dy < rows; dy++) {
                const uint8_t *source =
                    rgb + ((size_t)(row + dy) * source_width + column) * 3;
                uint8_t *target = y_plane + (row + dy) * y_stride + column;

                for (int dx = 0; dx < columns; dx++) {
                    int r = source[dx * 3 + 0];
                    int g = source[dx * 3 + 1];
                    int b = source[dx * 3 + 2];
                    int luma = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;

                    target[dx] = clamp_byte(luma);
                    r_sum += r;
                    g_sum += g;
                    b_sum += b;
                }
            }

            int u = ((-38 * r_sum - 74 * g_sum + 112 * b_sum + 128 * count) /
                     (256 * count)) +
                    128;
            int v = ((112 * r_sum - 94 * g_sum - 18 * b_sum + 128 * count) /
                     (256 * count)) +
                    128;

            u_plane[(row / 2) * u_stride + column / 2] = clamp_byte(u);
            v_plane[(row / 2) * v_stride + column / 2] = clamp_byte(v);
        }
    }
}

static bool record_build_sample(x264_nal_t *nals, int count, bool keyframe,
                                uint8_t **data, size_t *size)
{
    GByteArray *sample = g_byte_array_new();

    for (int i = 0; i < count; i++) {
        x264_nal_t *nal = &nals[i];
        int type = (nal->i_payload > 4 ? nal->p_payload[4] & 0x1F : -1);

        if (type == 7 || type == 8 || type == 9 || nal->i_payload <= 4) {
            continue;
        }

        g_byte_array_append(sample, nal->p_payload, nal->i_payload);
    }

    if (sample->len == 0) {
        g_byte_array_free(sample, TRUE);
        return false;
    }

    *size = sample->len;
    *data = g_byte_array_free(sample, FALSE);
    (void)keyframe;
    return true;
}

/*
 * Encodes one RGB frame. The x264 picture is filled in place and the returned
 * sample owns its buffer. The caller must free it with g_free().
 */
static bool record_encode_locked(const uint8_t *rgb, int source_width,
                                 int width, int height, uint8_t **data,
                                 size_t *size, bool *keyframe)
{
    x264_picture_t output;
    x264_nal_t *nals = NULL;
    int nal_count = 0;
    int bytes;

    if (encoder == NULL) {
        record_set_error("the H.264 encoder is not open");
        return false;
    }

    if (encoder->width != width || encoder->height != height) {
        record_set_error("the encoded picture size changed");
        return false;
    }

    record_rgb_to_i420(rgb, source_width, width, height, &encoder->picture);
    encoder->picture.i_pts = encoder->frame_index++;
    encoder->picture.i_type =
        encoder->force_idr ? X264_TYPE_IDR : X264_TYPE_AUTO;
    encoder->force_idr = false;

    bytes = x264_encoder_encode(encoder->encoder, &nals, &nal_count,
                                &encoder->picture, &output);
    if (bytes < 0) {
        record_set_error("x264 could not encode a frame");
        return false;
    }

    *keyframe = output.b_keyframe != 0;
    if (!record_build_sample(nals, nal_count, *keyframe, data, size)) {
        record_set_error("x264 produced no video slice for a frame");
        return false;
    }

    return true;
}

static bool record_ensure_encoder_locked(int width, int height, int fps,
                                         int quality)
{
    if (encoder != NULL) {
        if (encoder->width != width || encoder->height != height) {
            record_set_error(
                "the picture resolution changed; start a new recording");
            return false;
        }
        if (encoder->fps != fps) {
            record_set_error("the frame rate changed; start a new recording");
            return false;
        }
        if (replay.active && replay.avcc == NULL) {
            replay.width = width;
            replay.height = height;
            replay.fps = encoder->fps;
            replay.avcc = g_memdup2(encoder->avcc, encoder->avcc_size);
            replay.avcc_size = encoder->avcc_size;
        }
        return true;
    }

    if (!record_encoder_open(width, height, fps, quality)) {
        return false;
    }

    if (replay.active) {
        replay.width = width;
        replay.height = height;
        replay.fps = encoder->fps;
        g_free(replay.avcc);
        replay.avcc = g_memdup2(encoder->avcc, encoder->avcc_size);
        replay.avcc_size = encoder->avcc_size;
    }

    if (live.active) {
        live.width = width;
        live.height = height;
        live.fps = encoder->fps;
    }

    return true;
}

static bool record_open_live_writer_locked(void)
{
    if (live.writer != NULL) {
        return true;
    }

    char error[256];

    live.writer = xgrid_mp4_writer_open(
        live.path, live.width, live.height, live.fps, encoder->avcc,
        encoder->avcc_size, error, sizeof(error));
    if (live.writer == NULL) {
        record_set_error(
            "%s", error[0] != '\0' ? error : "could not open the MP4 file");
        live.active = false;
        if (!replay.active) {
            record_encoder_close();
        }
        return false;
    }

    return true;
}

static bool record_mux_resampled_audio(XGridMp4Writer *writer,
                                       FILE *source_file,
                                       size_t source_frames,
                                       size_t target_frames, char *error,
                                       size_t error_size)
{
    enum { OUTPUT_BLOCK_FRAMES = 8192 };
    int16_t *input = NULL;
    int16_t *output = NULL;
    size_t input_capacity = 0;
    size_t output_pos = 0;
    double ratio = 0;
    bool ok = false;

    if (source_frames == 0 || target_frames == 0) {
        return true;
    }

    if (source_frames > 1 && target_frames > 1) {
        ratio = (double)(source_frames - 1) / (double)(target_frames - 1);
        double needed = (double)(OUTPUT_BLOCK_FRAMES - 1) * ratio + 3.0;
        if (needed > (double)(SIZE_MAX / 4)) {
            snprintf(error, error_size, "the audio is too large to resample");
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
        snprintf(error, error_size, "not enough memory for the audio");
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
                snprintf(error, error_size,
                         "not enough memory for the audio");
                goto out;
            }
            input = grown;
            input_capacity = input_frames;
        }

        if (record_fseek(source_file, (int64_t)input_start * 4, SEEK_SET) !=
            0) {
            snprintf(error, error_size, "could not read the captured audio");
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

        if (!xgrid_mp4_writer_add_audio(writer, output, out_count, error,
                                        error_size)) {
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
    char error[256];

    if (live.writer == NULL || live.audio_file == NULL ||
        live.video_frames == 0) {
        record_audio_close_locked();
        return;
    }

    expected = (live.video_frames * 48000u + (uint64_t)live.fps / 2) /
               (uint64_t)live.fps;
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

    if (!record_mux_resampled_audio(
            live.writer, live.audio_file, captured, (size_t)expected, error,
            sizeof(error))) {
        record_set_error("%s", error[0] != '\0' ? error :
                                                   "could not mux the audio");
    }
    record_audio_close_locked();
}

static void record_replay_push_locked(const uint8_t *data, size_t size,
                                      bool keyframe)
{
    XGridEncodedFrame *frame;

    if (replay.frames == NULL) {
        replay.frames = g_queue_new();
    }

    frame = g_new0(XGridEncodedFrame, 1);
    frame->data = g_memdup2(data, size);
    frame->size = size;
    frame->keyframe = keyframe;
    g_queue_push_tail(replay.frames, frame);

    while (replay.frames->length > replay.max_frames) {
        XGridEncodedFrame *old = g_queue_pop_head(replay.frames);
        record_encoded_frame_free(old);
    }
}

static void record_dispatch_sample_locked(const uint8_t *data, size_t size,
                                          bool keyframe)
{
    if (live.active && live.writer != NULL) {
        char error[256];

        if (!xgrid_mp4_writer_add(live.writer, data, size, keyframe, error,
                                  sizeof(error))) {
            record_set_error("%s", error[0] != '\0' ?
                                       error :
                                       "could not write a video sample");
            (void)xgrid_mp4_writer_close(live.writer, error, sizeof(error));
            live.writer = NULL;
            live.active = false;
        } else {
            live.video_frames++;
        }
    }

    if (replay.active) {
        record_replay_push_locked(data, size, keyframe);
    }
}

static void record_drain_encoder_locked(void)
{
    while (encoder != NULL &&
           x264_encoder_delayed_frames(encoder->encoder) > 0) {
        x264_picture_t output;
        x264_nal_t *nals = NULL;
        int nal_count = 0;
        uint8_t *data = NULL;
        size_t size = 0;

        if (x264_encoder_encode(encoder->encoder, &nals, &nal_count, NULL,
                                &output) < 0 ||
            !record_build_sample(nals, nal_count, output.b_keyframe != 0, &data,
                                 &size)) {
            break;
        }

        record_dispatch_sample_locked(data, size, output.b_keyframe != 0);
        g_free(data);
    }
}

static void record_stop_live_locked(void)
{
    if (!live.active && live.writer == NULL && live.video_frames == 0) {
        live.stopping = false;
        if (!replay.active) {
            record_encoder_close();
        }
        return;
    }

    record_drain_encoder_locked();
    record_mux_live_audio_locked();

    if (live.writer != NULL) {
        char error[256];

        if (!xgrid_mp4_writer_close(live.writer, error, sizeof(error))) {
            record_set_error("%s", error[0] != '\0' ?
                                       error :
                                       "could not finalize the MP4 file");
        }
        live.writer = NULL;
    }

    live.active = false;
    live.stopping = false;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
    live.video_frames = 0;

    if (!replay.active) {
        record_encoder_close();
    }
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
        /*
         * The new generation's dimensions and timestamp were recorded while
         * the render thread queued this barrier; keep them and only drop the
         * old ring and encoder.
         */
        record_replay_clear_ring_locked();
        if (!live.active) {
            record_encoder_close();
        }
    }
    G_UNLOCK(xgrid_record_lock);
}

bool xgrid_record_start(const char *path, int fps, int quality)
{
    if (path == NULL || path[0] == '\0' ||
        strlen(path) >= XGRID_RECORD_MAX_PATH) {
        record_set_error("invalid recording path");
        return false;
    }

    if (fps < 1 || fps > XGRID_RECORD_MAX_FPS) {
        record_set_error("recording fps must be between 1 and %d",
                         XGRID_RECORD_MAX_FPS);
        return false;
    }

    if (quality < XGRID_RECORD_MIN_QUALITY ||
        quality > XGRID_RECORD_MAX_QUALITY) {
        record_set_error("recording quality must be between 1 and 100");
        return false;
    }

    G_LOCK(xgrid_record_lock);
    if (encoder != NULL &&
        (encoder->fps != fps || encoder->quality != quality) &&
        replay.active) {
        record_set_error(
            "stop instant replay before changing the recording settings");
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    live.stopping = true;
    G_UNLOCK(xgrid_record_lock);

    xgrid_record_queue_reset(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    record_stop_live_locked();

    if (encoder != NULL &&
        (encoder->fps != fps || encoder->quality != quality)) {
        if (replay.active) {
            record_set_error(
                "stop instant replay before changing the recording settings");
            G_UNLOCK(xgrid_record_lock);
            return false;
        }
        record_encoder_close();
    }

    record_audio_close_locked();
    live.active = true;
    live.stopping = false;
    live.fps = fps;
    live.quality = quality;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
    live.video_frames = 0;
    snprintf(live.path, sizeof(live.path), "%s", path);

    /*
     * Open the audio spool at start, not on the first encoded frame: the
     * caller may write audio before the worker has opened the container.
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

    if (encoder != NULL) {
        encoder->force_idr = true;
    }

    record_clear_error();
    G_UNLOCK(xgrid_record_lock);
    return true;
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

static bool record_queue_encode(void *opaque, const uint8_t *rgb,
                                int source_width, int width, int height,
                                int64_t pts_us, int64_t now_us,
                                bool live_due, bool replay_due)
{
    bool ok = true;
    uint8_t *data = NULL;
    size_t size = 0;
    bool keyframe = false;

    (void)opaque;
    (void)pts_us;
    (void)now_us;

    G_LOCK(xgrid_record_lock);
    live_due = live_due && live.active;
    replay_due = replay_due && replay.active;
    if (!live_due && !replay_due) {
        G_UNLOCK(xgrid_record_lock);
        return true;
    }

    int fps = live_due ? live.fps : replay.fps;
    int quality = live_due ? live.quality : replay.quality;
    if (!record_ensure_encoder_locked(width, height, fps, quality)) {
        if (live_due) {
            record_stop_live_locked();
        }
        if (replay_due) {
            replay.active = false;
            record_replay_clear_locked();
        }
        if (!live.active && !replay.active) {
            record_encoder_close();
        }
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (live_due && !record_open_live_writer_locked()) {
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    /*
     * The encoder and the live writer are owned by the worker between start
     * and stop: every stop/start/save path drains this queue before touching
     * them. Encoding outside xgrid_record_lock keeps the render thread's
     * schedule path from waiting for x264.
     */
    G_UNLOCK(xgrid_record_lock);

    if (!record_encode_locked(rgb, source_width, width, height, &data, &size,
                              &keyframe)) {
        G_LOCK(xgrid_record_lock);
        if (live_due) {
            record_stop_live_locked();
        }
        if (replay_due) {
            replay.active = false;
            record_replay_clear_locked();
        }
        if (!live.active && !replay.active) {
            record_encoder_close();
        }
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    G_LOCK(xgrid_record_lock);
    if (live_due && live.active) {
        char error[256];

        if (!xgrid_mp4_writer_add(live.writer, data, size, keyframe, error,
                                  sizeof(error))) {
            record_set_error("%s", error[0] != '\0' ?
                                       error :
                                       "could not write a video sample");
            (void)xgrid_mp4_writer_close(live.writer, error, sizeof(error));
            live.writer = NULL;
            live.active = false;
            if (!replay.active) {
                record_encoder_close();
            }
            ok = false;
        } else {
            live.video_frames++;
        }
    }

    if (ok && replay_due && replay.active) {
        record_replay_push_locked(data, size, keyframe);
    }

    g_free(data);
    G_UNLOCK(xgrid_record_lock);
    return ok;
}

bool xgrid_record_add_frame(const uint8_t *rgb, int width, int height,
                            int64_t pts_us)
{
    bool live_due;
    bool replay_due;
    int64_t now;
    int source_width = width;

    if (rgb == NULL || width <= 0 || height <= 0 ||
        width > XGRID_RECORD_MAX_DIMENSION ||
        height > XGRID_RECORD_MAX_DIMENSION) {
        record_set_error("invalid frame dimensions");
        return false;
    }

    /* H.264 4:2:0 needs an even picture; crop at most one edge pixel. */
    width &= ~1;
    height &= ~1;
    if (width < 2 || height < 2) {
        record_set_error("the picture is too small to record");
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
         * the old ring and encoder, and the new generation starts fresh.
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
                                  rgb, source_width, width, height, pts_us,
                                  now, live_due, replay_due);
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
    int source_width = width;

    if (!xgrid_frame_capture_valid(capture)) {
        return false;
    }
    if (width <= 0 || height <= 0 ||
        width > XGRID_RECORD_MAX_DIMENSION ||
        height > XGRID_RECORD_MAX_DIMENSION) {
        record_set_error("invalid frame dimensions");
        capture->release(capture->opaque);
        return false;
    }

    /* H.264 4:2:0 needs an even picture; crop at most one edge pixel. */
    width &= ~1;
    height &= ~1;
    if (width < 2 || height < 2) {
        record_set_error("the picture is too small to record");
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
         * the old ring and encoder, and the new generation starts fresh.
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
        xgrid_record_queue_get(record_queue_encode, NULL), capture,
        source_width, width, height, pts_us, now, live_due, replay_due);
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

    if (quality < XGRID_RECORD_MIN_QUALITY ||
        quality > XGRID_RECORD_MAX_QUALITY) {
        record_set_error("replay quality must be between 1 and 100");
        return false;
    }

    G_LOCK(xgrid_record_lock);
    replay.stopping = true;
    G_UNLOCK(xgrid_record_lock);

    xgrid_record_queue_drain(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    if (encoder != NULL &&
        (encoder->fps != fps || encoder->quality != quality)) {
        if (live.active) {
            record_set_error(
                "stop the recording before changing the replay settings");
            replay.stopping = false;
            G_UNLOCK(xgrid_record_lock);
            return false;
        }
        record_encoder_close();
    }

    record_replay_clear_locked();
    replay.active = true;
    replay.stopping = false;
    replay.seconds = seconds;
    replay.fps = fps;
    replay.quality = quality;
    replay.width = 0;
    replay.height = 0;
    replay.last_pts = 0;
    G_LOCK(xgrid_audio_lock);
    replay.audio_capacity_frames = (size_t)seconds * 48000u;
    replay.audio = g_try_malloc0(replay.audio_capacity_frames * 4);
    if (replay.audio == NULL) {
        replay.audio_capacity_frames = 0;
    }
    G_UNLOCK(xgrid_audio_lock);
    replay.max_frames = (uint32_t)seconds * (uint32_t)fps;
    if (replay.max_frames > XGRID_REPLAY_MAX_FRAMES) {
        replay.max_frames = XGRID_REPLAY_MAX_FRAMES;
    }

    if (encoder != NULL) {
        encoder->force_idr = true;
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
    record_replay_clear_locked();
    replay.active = false;
    replay.stopping = false;
    if (!live.active) {
        record_encoder_close();
    }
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
    count = replay.frames != NULL ? (int)replay.frames->length : 0;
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
    bool ok = false;
    guint first = 0;
    guint count;
    XGridMp4Sample *samples;
    int16_t *audio = NULL;
    char error[256];
    size_t sample_count;
    size_t audio_frames = 0;

    if (path == NULL || path[0] == '\0') {
        record_set_error("invalid replay path");
        return false;
    }

    xgrid_record_queue_drain(xgrid_record_queue_peek());

    G_LOCK(xgrid_record_lock);
    if (replay.frames == NULL || replay.frames->length == 0 ||
        replay.avcc == NULL) {
        record_set_error("the replay ring has no encoded frames");
        goto out;
    }

    count = replay.frames->length;
    while (first < count) {
        XGridEncodedFrame *frame = g_queue_peek_nth(replay.frames, first);
        if (frame->keyframe) {
            break;
        }
        first++;
    }

    if (first >= count) {
        record_set_error("the replay ring has no keyframe to start from");
        goto out;
    }

    sample_count = count - first;
    samples = g_new0(XGridMp4Sample, sample_count);
    for (guint i = 0; i < sample_count; i++) {
        XGridEncodedFrame *frame = g_queue_peek_nth(replay.frames, first + i);
        samples[i].data = frame->data;
        samples[i].size = frame->size;
        samples[i].keyframe = frame->keyframe;
    }

    if (replay.audio != NULL) {
        audio_frames = (sample_count * 48000u + (size_t)replay.fps / 2) /
                       (size_t)replay.fps;

        if (audio_frames > 0 && audio_frames <= UINT32_MAX) {
            size_t available;

            G_LOCK(xgrid_audio_lock);
            available = MIN(audio_frames, replay.audio_frames);
            if (available > 0) {
                int16_t *source = g_new(int16_t, available * 2);
                available = record_replay_audio_extract_locked(source, available);
                G_UNLOCK(xgrid_audio_lock);
                audio = record_resample_audio(source, available, audio_frames);
                g_free(source);
            } else {
                G_UNLOCK(xgrid_audio_lock);
                audio_frames = 0;
            }
        } else {
            audio_frames = 0;
        }
    }

    ok = xgrid_mp4_write_file(path, replay.width, replay.height, replay.fps,
                              replay.avcc, replay.avcc_size, samples,
                              sample_count, audio, audio_frames, error,
                              sizeof(error));
    if (!ok) {
        record_set_error(
            "%s", error[0] != '\0' ? error : "could not write the replay MP4");
    }
    g_free(audio);
    g_free(samples);

out:
    G_UNLOCK(xgrid_record_lock);
    return ok;
}
