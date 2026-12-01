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

#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include <x264.h>

#include "xgrid-mp4.h"
#include "xgrid-record.h"

#define XGRID_RECORD_MAX_PATH 1024
#define XGRID_RECORD_MAX_DIMENSION 16384
#define XGRID_RECORD_MAX_QUALITY 100
#define XGRID_RECORD_MIN_QUALITY 1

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

static char record_error[512];
static XGridEncoder *encoder;

static struct {
    bool active;
    char path[XGRID_RECORD_MAX_PATH];
    int fps;
    int quality;
    int width;
    int height;
    int64_t last_pts;
    XGridMp4Writer *writer;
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
    uint8_t *avcc;
    size_t avcc_size;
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
    return "mp4";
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

static void record_replay_clear_locked(void)
{
    record_replay_free_frames_locked();
    g_free(replay.avcc);
    replay.avcc = NULL;
    replay.avcc_size = 0;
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
        return true;
    }

    if (!record_encoder_open(width, height, fps, quality)) {
        return false;
    }

    if (replay.active && replay.width == 0) {
        replay.width = width;
        replay.height = height;
        replay.fps = encoder->fps;
        g_free(replay.avcc);
        replay.avcc = g_memdup2(encoder->avcc, encoder->avcc_size);
        replay.avcc_size = encoder->avcc_size;
    }

    if (live.active && live.width == 0) {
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
    if (!live.active) {
        if (!replay.active) {
            record_encoder_close();
        }
        return;
    }

    record_drain_encoder_locked();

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
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;

    if (!replay.active) {
        record_encoder_close();
    }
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

    live.active = true;
    live.fps = fps;
    live.quality = quality;
    live.width = 0;
    live.height = 0;
    live.last_pts = 0;
    snprintf(live.path, sizeof(live.path), "%s", path);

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
    int source_width = width;
    uint8_t *data = NULL;
    size_t size = 0;
    bool keyframe = false;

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
    live_due = live.active && record_due(live.last_pts, live.fps, now);
    replay_due = replay.active && record_due(replay.last_pts, replay.fps, now);
    if (!live_due && !replay_due) {
        G_UNLOCK(xgrid_record_lock);
        return true;
    }

    if (live_due && live.width != 0 &&
        (live.width != width || live.height != height)) {
        record_set_error("recording resolution changed; start a new recording");
        record_stop_live_locked();
        G_UNLOCK(xgrid_record_lock);
        return false;
    }

    if (replay_due && replay.width != 0 &&
        (replay.width != width || replay.height != height)) {
        if (live.active) {
            record_set_error(
                "the picture resolution changed; start a new recording");
            record_stop_live_locked();
        }
        record_replay_clear_locked();
        record_encoder_close();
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

    if (!record_encode_locked(rgb, source_width, width, height, &data, &size,
                              &keyframe)) {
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

    if (live_due) {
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
        }
        live.last_pts = record_next_pts(live.last_pts, live.fps, now);
    }

    if (ok && replay_due) {
        record_replay_push_locked(data, size, keyframe);
        replay.last_pts = record_next_pts(replay.last_pts, replay.fps, now);
    }

    g_free(data);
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

    if (quality < XGRID_RECORD_MIN_QUALITY ||
        quality > XGRID_RECORD_MAX_QUALITY) {
        record_set_error("replay quality must be between 1 and 100");
        return false;
    }

    G_LOCK(xgrid_record_lock);
    if (encoder != NULL &&
        (encoder->fps != fps || encoder->quality != quality)) {
        if (live.active) {
            record_set_error(
                "stop the recording before changing the replay settings");
            G_UNLOCK(xgrid_record_lock);
            return false;
        }
        record_encoder_close();
    }

    record_replay_clear_locked();
    replay.active = true;
    replay.seconds = seconds;
    replay.fps = fps;
    replay.quality = quality;
    replay.width = 0;
    replay.height = 0;
    replay.last_pts = 0;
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
    replay.active = false;
    record_replay_clear_locked();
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

bool xgrid_replay_save(const char *path)
{
    bool ok = false;
    guint first = 0;
    guint count;
    XGridMp4Sample *samples;
    char error[256];
    size_t sample_count;

    if (path == NULL || path[0] == '\0') {
        record_set_error("invalid replay path");
        return false;
    }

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

    ok = xgrid_mp4_write_file(path, replay.width, replay.height, replay.fps,
                              replay.avcc, replay.avcc_size, samples,
                              sample_count, error, sizeof(error));
    if (!ok) {
        record_set_error(
            "%s", error[0] != '\0' ? error : "could not write the replay MP4");
    }
    g_free(samples);

out:
    G_UNLOCK(xgrid_record_lock);
    return ok;
}
