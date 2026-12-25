/*
 * XGrid recording container tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "../../xgrid-core/record/xgrid-record-queue.h"
#include "../../xgrid-core/record/xgrid-record.h"

typedef struct RecordContainerInfo {
    int video_streams;
    int audio_streams;
    uint32_t timescale;
    uint64_t duration;
    uint64_t media_bytes;
} RecordContainerInfo;

static uint32_t read_be32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) |
           ((uint32_t)p[2] << 8) | p[3];
}

static uint64_t read_be64(const uint8_t *p)
{
    return ((uint64_t)read_be32(p) << 32) | read_be32(p + 4);
}

static uint32_t read_le32(const uint8_t *p)
{
    return ((uint32_t)p[3] << 24) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[1] << 8) | p[0];
}

static void scan_mp4_trak(const uint8_t *data, size_t size,
                          RecordContainerInfo *info)
{
    size_t pos = 0;

    while (pos + 8 <= size) {
        uint64_t box_size = read_be32(data + pos);
        const uint8_t *type = data + pos + 4;
        size_t header = 8;

        if (box_size == 1) {
            if (pos + 16 > size) {
                return;
            }
            box_size = read_be64(data + pos + 8);
            header = 16;
        }
        if (box_size < header || box_size > size - pos) {
            return;
        }

        if (memcmp(type, "mdia", 4) == 0) {
            const uint8_t *child = data + pos + header;
            size_t child_size = (size_t)box_size - header;
            size_t child_pos = 0;

            while (child_pos + 8 <= child_size) {
                uint64_t child_box = read_be32(child + child_pos);
                const uint8_t *child_type = child + child_pos + 4;
                size_t child_header = 8;

                if (child_box == 1) {
                    if (child_pos + 16 > child_size) {
                        return;
                    }
                    child_box = read_be64(child + child_pos + 8);
                    child_header = 16;
                }
                if (child_box < child_header ||
                    child_box > child_size - child_pos) {
                    return;
                }
                if (memcmp(child_type, "hdlr", 4) == 0 &&
                    child_box >= child_header + 12) {
                    const uint8_t *handler = child + child_pos + child_header;
                    if (memcmp(handler + 8, "vide", 4) == 0) {
                        info->video_streams++;
                    } else if (memcmp(handler + 8, "soun", 4) == 0) {
                        info->audio_streams++;
                    }
                }
                child_pos += (size_t)child_box;
            }
        }
        pos += (size_t)box_size;
    }
}

static void scan_mp4_moov(const uint8_t *data, size_t size,
                          RecordContainerInfo *info)
{
    size_t pos = 0;

    while (pos + 8 <= size) {
        uint64_t box_size = read_be32(data + pos);
        const uint8_t *type = data + pos + 4;
        size_t header = 8;

        if (box_size == 1) {
            if (pos + 16 > size) {
                return;
            }
            box_size = read_be64(data + pos + 8);
            header = 16;
        }
        if (box_size < header || box_size > size - pos) {
            return;
        }

        if (memcmp(type, "trak", 4) == 0) {
            scan_mp4_trak(data + pos + header, (size_t)box_size - header, info);
        } else if (memcmp(type, "mvhd", 4) == 0 &&
                   box_size >= header + 20) {
            const uint8_t *mvhd = data + pos + header;
            uint8_t version = mvhd[0];
            if (version == 1 && box_size >= header + 32) {
                info->timescale = read_be32(mvhd + 20);
                info->duration = read_be64(mvhd + 24);
            } else {
                info->timescale = read_be32(mvhd + 12);
                info->duration = read_be32(mvhd + 16);
            }
        }
        pos += (size_t)box_size;
    }
}

static bool validate_mp4(const uint8_t *data, size_t size,
                         RecordContainerInfo *info)
{
    size_t pos = 0;
    bool saw_ftyp = false;
    bool saw_moov = false;

    while (pos + 8 <= size) {
        uint64_t box_size = read_be32(data + pos);
        const uint8_t *type = data + pos + 4;
        size_t header = 8;

        if (box_size == 1) {
            if (pos + 16 > size) {
                return false;
            }
            box_size = read_be64(data + pos + 8);
            header = 16;
        }
        if (box_size < header || box_size > size - pos) {
            return false;
        }

        if (memcmp(type, "ftyp", 4) == 0) {
            saw_ftyp = true;
        } else if (memcmp(type, "moov", 4) == 0) {
            scan_mp4_moov(data + pos + header, (size_t)box_size - header, info);
            saw_moov = true;
        } else if (memcmp(type, "mdat", 4) == 0) {
            info->media_bytes += box_size - header;
        }
        pos += (size_t)box_size;
    }

    return saw_ftyp && saw_moov && info->video_streams == 1 &&
           info->audio_streams == 1 && info->timescale > 0 &&
           info->duration >= info->timescale && info->media_bytes > 0;
}

static void scan_avi_hdrl(const uint8_t *data, size_t size,
                          RecordContainerInfo *info)
{
    size_t pos = 0;

    while (pos + 8 <= size) {
        uint32_t chunk_size = read_le32(data + pos + 4);
        const uint8_t *type = data + pos;
        size_t payload = pos + 8;
        size_t padded;

        if (chunk_size > size - payload) {
            return;
        }
        padded = (size_t)chunk_size + (chunk_size & 1);
        if (padded > size - payload) {
            return;
        }

        if (memcmp(type, "LIST", 4) == 0 && chunk_size >= 4 &&
            memcmp(data + payload, "strl", 4) == 0) {
            size_t child = payload + 4;
            size_t end = payload + chunk_size;
            while (child + 8 <= end) {
                uint32_t child_size = read_le32(data + child + 4);
                if (child_size > end - (child + 8)) {
                    break;
                }
                if (memcmp(data + child, "strh", 4) == 0 && child_size >= 4) {
                    const uint8_t *stream = data + child + 8;
                    if (memcmp(stream, "vids", 4) == 0) {
                        info->video_streams++;
                    } else if (memcmp(stream, "auds", 4) == 0) {
                        info->audio_streams++;
                    }
                }
                child += 8 + (size_t)child_size + (child_size & 1);
            }
        }
        pos = payload + padded;
    }
}

static bool validate_avi(const uint8_t *data, size_t size,
                         RecordContainerInfo *info)
{
    size_t end;
    size_t pos = 12;

    if (size < 12 || memcmp(data, "RIFF", 4) != 0 ||
        memcmp(data + 8, "AVI ", 4) != 0) {
        return false;
    }
    end = (size_t)read_le32(data + 4) + 8;
    if (end > size) {
        return false;
    }

    while (pos + 8 <= end) {
        uint32_t chunk_size = read_le32(data + pos + 4);
        const uint8_t *type = data + pos;
        size_t payload = pos + 8;
        size_t padded = (size_t)chunk_size + (chunk_size & 1);

        if (chunk_size > end - payload || padded > end - payload) {
            return false;
        }

        if (memcmp(type, "LIST", 4) == 0 && chunk_size >= 4) {
            if (memcmp(data + payload, "hdrl", 4) == 0) {
                scan_avi_hdrl(data + payload + 4, chunk_size - 4, info);
            } else if (memcmp(data + payload, "movi", 4) == 0) {
                info->media_bytes += chunk_size - 4;
            }
        }
        pos = payload + padded;
    }

    return info->video_streams == 1 && info->audio_streams == 1 &&
           info->media_bytes > 0;
}

static bool validate_container(const char *path, const char *extension,
                               RecordContainerInfo *info)
{
    gchar *data = NULL;
    gsize size = 0;
    bool valid;

    memset(info, 0, sizeof(*info));
    if (!g_file_get_contents(path, &data, &size, NULL) || size == 0) {
        g_free(data);
        return false;
    }
    if (g_strcmp0(extension, "mp4") == 0) {
        valid = validate_mp4((const uint8_t *)data, (size_t)size, info);
    } else {
        valid = validate_avi((const uint8_t *)data, (size_t)size, info);
    }
    g_free(data);
    return valid;
}

static void fill_frame(uint8_t *rgb, int width, int height, int index)
{
    for (int y = 0; y < height; y++) {
        for (int x = 0; x < width; x++) {
            uint8_t *pixel = rgb + ((size_t)y * width + x) * 3;
            pixel[0] = (uint8_t)(x + index);
            pixel[1] = (uint8_t)(y + index);
            pixel[2] = (uint8_t)(x + y + index);
        }
    }
}

static void feed_frames(int width, int height, int count)
{
    uint8_t *rgb = g_malloc((size_t)width * height * 3);
    int64_t base = g_get_monotonic_time();

    for (int i = 0; i < count; i++) {
        fill_frame(rgb, width, height, i);
        if (!xgrid_record_add_frame(rgb, width, height,
                                    base + (int64_t)i * 33333)) {
            g_error("record frame failed: %s", xgrid_record_last_error());
        }
    }
    g_free(rgb);
}

typedef struct TestCaptureFrame {
    uint8_t *rgb;
    bool released;
} TestCaptureFrame;

static const uint8_t *test_capture_acquire(void *opaque)
{
    return ((TestCaptureFrame *)opaque)->rgb;
}

static void test_capture_release(void *opaque)
{
    ((TestCaptureFrame *)opaque)->released = true;
}

static TestCaptureFrame *feed_capture_frames(int width, int height,
                                             int count)
{
    TestCaptureFrame *frames = g_new0(TestCaptureFrame, count);
    int64_t base = g_get_monotonic_time();

    for (int i = 0; i < count; i++) {
        XGridFrameCapture capture;

        frames[i].rgb = g_malloc((size_t)width * height * 3);
        fill_frame(frames[i].rgb, width, height, i);
        capture.opaque = &frames[i];
        capture.acquire = test_capture_acquire;
        capture.release = test_capture_release;
        if (!xgrid_record_add_capture(&capture, width, height,
                                      base + (int64_t)i * 33333)) {
            g_error("record capture failed: %s", xgrid_record_last_error());
        }
    }
    return frames;
}

static void free_capture_frames(TestCaptureFrame *frames, int count)
{
    for (int i = 0; i < count; i++) {
        g_assert_true(frames[i].released);
        g_free(frames[i].rgb);
    }
    g_free(frames);
}

static void feed_audio(int seconds)
{
    int16_t samples[480 * XGRID_RECORD_AUDIO_CHANNELS];

    memset(samples, 0, sizeof(samples));
    for (int i = 0; i < seconds * 100; i++) {
        xgrid_record_audio_write(samples, 480);
    }
}

static void record_and_validate(const char *path, const char *extension)
{
    RecordContainerInfo info;

    g_assert_true(xgrid_record_start(path, 30, 80));
    g_assert_true(xgrid_record_is_active());
    feed_frames(64, 48, 60);
    feed_audio(2);
    xgrid_record_stop();
    g_assert_false(xgrid_record_is_active());
    g_assert_true(g_file_test(path, G_FILE_TEST_EXISTS));

    g_assert_true(validate_container(path, extension, &info));
    g_assert_cmpint(info.video_streams, ==, 1);
    g_assert_cmpint(info.audio_streams, ==, 1);
    g_assert_cmpuint(info.media_bytes, >, 0);
    if (g_strcmp0(extension, "mp4") == 0) {
        g_assert_cmpuint(info.timescale, >, 0);
        g_assert_cmpuint(info.duration, >=, info.timescale);
    }
}

static void test_live_recording(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-XXXXXX", &error);
    g_autofree char *path = NULL;

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/live.%s", directory, extension);

    record_and_validate(path, extension);
    g_assert_cmpint(g_remove(path), ==, 0);
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

static void test_live_recording_repeat(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-repeat-XXXXXX", &error);
    g_autofree char *path = NULL;

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/repeat.%s", directory, extension);
    for (int i = 0; i < 2; i++) {
        RecordContainerInfo info;

        g_assert_true(xgrid_record_start(path, 30, 80));
        feed_frames(64, 48, 60);
        feed_audio(2);
        xgrid_record_stop();
        g_assert_true(validate_container(path, extension, &info));
        g_assert_cmpint(info.video_streams, ==, 1);
        g_assert_cmpint(info.audio_streams, ==, 1);
        g_remove(path);
    }
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

static void test_live_recording_capture(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-capture-XXXXXX", &error);
    g_autofree char *path = NULL;
    RecordContainerInfo info;

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/capture.%s", directory, extension);

    g_assert_true(xgrid_record_start(path, 30, 80));
    TestCaptureFrame *frames = feed_capture_frames(64, 48, 60);
    feed_audio(2);
    xgrid_record_stop();
    free_capture_frames(frames, 60);
    g_assert_true(g_file_test(path, G_FILE_TEST_EXISTS));
    g_assert_true(validate_container(path, extension, &info));
    g_assert_cmpint(info.video_streams, ==, 1);
    g_assert_cmpint(info.audio_streams, ==, 1);
    g_assert_cmpuint(info.media_bytes, >, 0);

    g_assert_cmpint(g_remove(path), ==, 0);
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

static void test_live_recording_resolution_change(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-resize-XXXXXX", &error);
    g_autofree char *path = NULL;
    RecordContainerInfo info;
    uint8_t *small;

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/resize.%s", directory, extension);

    g_assert_true(xgrid_record_start(path, 30, 80));
    feed_frames(64, 48, 60);
    feed_audio(2);
    small = g_malloc(32 * 24 * 3);
    fill_frame(small, 32, 24, 3);
    g_assert_false(xgrid_record_add_frame(small, 32, 24,
                                          g_get_monotonic_time() + 5000000));
    g_free(small);
    xgrid_record_stop();

    g_assert_true(g_file_test(path, G_FILE_TEST_EXISTS));
    g_assert_true(validate_container(path, extension, &info));
    g_assert_cmpint(info.video_streams, ==, 1);
    g_assert_cmpint(info.audio_streams, ==, 1);
    g_assert_cmpuint(info.media_bytes, >, 0);
    g_assert_nonnull(strstr(xgrid_record_last_error(), "resolution"));
    g_assert_cmpint(g_remove(path), ==, 0);
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

static void test_live_recording_capture_resolution_change(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-capture-resize-XXXXXX", &error);
    g_autofree char *path = NULL;
    RecordContainerInfo info;
    TestCaptureFrame frame = { 0 };
    TestCaptureFrame *frames;
    XGridFrameCapture capture;

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/capture-resize.%s", directory, extension);

    g_assert_true(xgrid_record_start(path, 30, 80));
    frames = feed_capture_frames(64, 48, 60);
    feed_audio(2);
    frame.rgb = g_malloc(32 * 24 * 3);
    fill_frame(frame.rgb, 32, 24, 3);
    capture.opaque = &frame;
    capture.acquire = test_capture_acquire;
    capture.release = test_capture_release;
    g_assert_false(xgrid_record_add_capture(
        &capture, 32, 24, g_get_monotonic_time() + 5000000));
    g_assert_true(frame.released);
    xgrid_record_stop();
    free_capture_frames(frames, 60);
    g_free(frame.rgb);

    g_assert_true(g_file_test(path, G_FILE_TEST_EXISTS));
    g_assert_true(validate_container(path, extension, &info));
    g_assert_cmpint(info.video_streams, ==, 1);
    g_assert_cmpint(info.audio_streams, ==, 1);
    g_assert_cmpuint(info.media_bytes, >, 0);
    g_assert_nonnull(strstr(xgrid_record_last_error(), "resolution"));
    g_assert_cmpint(g_remove(path), ==, 0);
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

static void test_encoders(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-encoders-XXXXXX", &error);
    const XGridRecordEncoderPreference explicit_prefs[] = {
        XGRID_RECORD_ENCODER_SOFTWARE,
        XGRID_RECORD_ENCODER_NVENC,
        XGRID_RECORD_ENCODER_AMF,
        XGRID_RECORD_ENCODER_QSV,
        XGRID_RECORD_ENCODER_VIDEOTOOLBOX,
        XGRID_RECORD_ENCODER_AV1,
    };

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    for (size_t i = 0; i < G_N_ELEMENTS(explicit_prefs); i++) {
        g_autofree char *path = g_strdup_printf(
            "%s/encoder-%zu.%s", directory, i, extension);
        g_assert_true(xgrid_record_start_with_encoder(
            path, 30, 80, explicit_prefs[i]));
        feed_frames(64, 48, 4);
        xgrid_record_queue_drain(xgrid_record_queue_peek());
        g_test_message("preference %s -> %s",
                       xgrid_record_encoder_preference_name(
                           explicit_prefs[i]),
                       xgrid_record_encoder_name());
        xgrid_record_stop();
        g_assert_cmpint(g_remove(path), ==, 0);
    }
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

static void test_skip_due_frame(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-skip-XXXXXX", &error);
    g_autofree char *path = NULL;
    RecordContainerInfo info;

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/skip.%s", directory, extension);

    g_assert_true(xgrid_record_start(path, 30, 80));
    g_assert_true(xgrid_record_wants_frame());
    xgrid_record_skip_frame();
    g_assert_false(xgrid_record_wants_frame());
    g_usleep(40000);
    g_assert_true(xgrid_record_wants_frame());
    feed_frames(64, 48, 60);
    feed_audio(2);
    xgrid_record_stop();
    g_assert_true(validate_container(path, extension, &info));
    g_assert_cmpint(info.video_streams, ==, 1);
    g_assert_cmpint(info.audio_streams, ==, 1);
    g_assert_cmpuint(info.media_bytes, >, 0);
    g_assert_cmpint(g_remove(path), ==, 0);
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

#ifdef XGRID_RECORD_TEST_MP4

typedef struct EncoderCapture {
    size_t samples;
    size_t bytes;
    bool saw_keyframe;
    bool first_keyframe;
} EncoderCapture;

static bool capture_encoder_sample(void *opaque, const uint8_t *data,
                                   size_t size, bool keyframe, char *error,
                                   size_t error_size)
{
    EncoderCapture *capture = opaque;

    (void)data;
    (void)error;
    (void)error_size;
    if (capture->samples == 0) {
        capture->first_keyframe = keyframe;
    }
    capture->samples++;
    capture->bytes += size;
    capture->saw_keyframe |= keyframe;
    return true;
}

static void exercise_encoder(XGridVideoEncoder *encoder, int width,
                             int height, int frames)
{
    uint8_t *rgb = g_malloc((size_t)width * height * 3);
    EncoderCapture capture = { 0 };
    char error[256] = "";

    for (int i = 0; i < frames; i++) {
        fill_frame(rgb, width, height, i);
        g_assert_true(xgrid_video_encoder_encode(
            encoder, rgb, width, width, height, capture_encoder_sample,
            &capture, error, sizeof(error)));
        g_assert_cmpstr(error, ==, "");
    }
    g_assert_true(xgrid_video_encoder_flush(encoder, capture_encoder_sample,
                                            &capture, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "");
    g_assert_cmpuint(capture.samples, >=, 1);
    g_assert_cmpuint(capture.bytes, >, 0);
    g_assert_true(capture.saw_keyframe);
    g_assert_true(capture.first_keyframe);
    g_free(rgb);
}

static void test_encoder_selection(void)
{
    const struct {
        XGridRecordEncoderPreference preference;
        const char *const names[4];
        bool av1;
    } cases[] = {
        { XGRID_RECORD_ENCODER_NVENC, { "h264_nvenc", "x264", NULL, NULL },
          false },
        { XGRID_RECORD_ENCODER_AMF, { "h264_amf", "x264", NULL, NULL },
          false },
        { XGRID_RECORD_ENCODER_QSV, { "h264_qsv", "x264", NULL, NULL },
          false },
        { XGRID_RECORD_ENCODER_VIDEOTOOLBOX,
          { "h264_videotoolbox", "x264", NULL, NULL }, false },
        { XGRID_RECORD_ENCODER_AV1,
          { "av1_nvenc", "av1_amf", "av1_qsv", "x264" }, true },
    };
    char error[256] = "";
    XGridVideoEncoder *encoder = xgrid_video_encoder_open(
        64, 48, 30, 80, XGRID_RECORD_ENCODER_SOFTWARE, error,
        sizeof(error));
    size_t extra_size = 0;
    const uint8_t *extra;

    g_assert_nonnull(encoder);
    g_assert_cmpstr(encoder->info.name, ==, "x264");
    g_assert_false(encoder->info.hardware);
    g_assert_cmpint(encoder->info.codec, ==, XGRID_VIDEO_CODEC_H264);
    xgrid_video_encoder_close(encoder);

    for (size_t i = 0; i < G_N_ELEMENTS(cases); i++) {
        bool matched = false;

        error[0] = '\0';
        encoder = xgrid_video_encoder_open(
            256, 256, 30, 80, cases[i].preference, error, sizeof(error));
        g_assert_nonnull(encoder);
        for (size_t j = 0; j < G_N_ELEMENTS(cases[i].names); j++) {
            if (cases[i].names[j] != NULL &&
                strcmp(encoder->info.name, cases[i].names[j]) == 0) {
                matched = true;
                break;
            }
        }
        g_assert_true(matched);
        g_test_message("selection %s -> %s (%s) error=%s",
                       xgrid_record_encoder_preference_name(
                           cases[i].preference),
                       encoder->info.name,
                       encoder->info.hardware ? "hardware" : "software",
                       error);
        if (encoder->info.hardware) {
            g_assert_cmpint(encoder->info.codec, ==,
                            cases[i].av1 ? XGRID_VIDEO_CODEC_AV1 :
                                           XGRID_VIDEO_CODEC_H264);
            exercise_encoder(encoder, 256, 256, 8);
            extra = xgrid_video_encoder_extradata(encoder, &extra_size);
            g_assert_nonnull(extra);
            g_assert_cmpuint(extra_size, >, 0);
            if (cases[i].av1) {
                g_assert_cmpuint(extra_size, >=, 5);
                g_assert_cmpint(extra[0], ==, 0x81);
            } else {
                g_assert_cmpint(extra[0], ==, 1);
            }
        } else {
            g_assert_cmpstr(encoder->info.name, ==, "x264");
        }
        xgrid_video_encoder_close(encoder);
    }
}

static void test_hardware_preferences(void)
{
    const XGridRecordEncoderPreference prefs[] = {
        XGRID_RECORD_ENCODER_HARDWARE,
        XGRID_RECORD_ENCODER_AV1,
    };
    char error[256] = "";

    for (size_t i = 0; i < G_N_ELEMENTS(prefs); i++) {
        XGridVideoEncoder *encoder = xgrid_video_encoder_open(
            256, 256, 30, 80, prefs[i], error, sizeof(error));

        g_assert_nonnull(encoder);
        g_test_message("open %s -> %s error=%s",
                       xgrid_record_encoder_preference_name(prefs[i]),
                       encoder->info.name, error);
        if (encoder->info.hardware) {
            size_t extra_size = 0;
            const uint8_t *extra;

            exercise_encoder(encoder, 256, 256, 8);
            extra = xgrid_video_encoder_extradata(encoder, &extra_size);
            g_assert_nonnull(extra);
            g_assert_cmpuint(extra_size, >, 0);
        } else {
            g_assert_cmpstr(encoder->info.name, ==, "x264");
            g_assert_cmpint(encoder->info.codec, ==, XGRID_VIDEO_CODEC_H264);
        }
        xgrid_video_encoder_close(encoder);
    }
}

XGridVideoEncoder *xgrid_nvenc_encoder_open(int width, int height, int fps,
                                            int quality, XGridVideoCodec codec,
                                            char *error, size_t error_size);
XGridVideoEncoder *xgrid_amf_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size);
XGridVideoEncoder *xgrid_qsv_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size);
XGridVideoEncoder *xgrid_videotoolbox_encoder_open(int width, int height,
                                                   int fps, int quality,
                                                   XGridVideoCodec codec,
                                                   char *error,
                                                   size_t error_size);

typedef XGridVideoEncoder *(*DirectEncoderOpen)(int width, int height, int fps,
                                                int quality,
                                                XGridVideoCodec codec,
                                                char *error,
                                                size_t error_size);

static void probe_direct_encoder(const char *label, DirectEncoderOpen open,
                                 XGridVideoCodec codec)
{
    char error[256] = "";
    XGridVideoEncoder *encoder =
        open(256, 256, 30, 80, codec, error, sizeof(error));

    g_test_message("direct %s/%s probe: %s error=%s", label,
                   codec == XGRID_VIDEO_CODEC_AV1 ? "av1" : "h264",
                   encoder != NULL ? encoder->info.name : "none", error);
    if (encoder == NULL) {
        return;
    }
    g_assert_true(encoder->info.hardware);
    g_assert_cmpint(encoder->info.codec, ==, codec);
    exercise_encoder(encoder, 256, 256, 8);
    {
        size_t extra_size = 0;
        const uint8_t *extra =
            xgrid_video_encoder_extradata(encoder, &extra_size);

        g_assert_nonnull(extra);
        g_assert_cmpuint(extra_size, >, 0);
        if (codec == XGRID_VIDEO_CODEC_AV1) {
            g_assert_cmpuint(extra_size, >=, 5);
            g_assert_cmpint(extra[0], ==, 0x81);
        } else {
            g_assert_cmpint(extra[0], ==, 1);
        }
    }
    xgrid_video_encoder_close(encoder);
}

static void test_direct_hardware_backends(void)
{
    probe_direct_encoder("nvenc", xgrid_nvenc_encoder_open,
                         XGRID_VIDEO_CODEC_H264);
    probe_direct_encoder("nvenc", xgrid_nvenc_encoder_open,
                         XGRID_VIDEO_CODEC_AV1);
    probe_direct_encoder("amf", xgrid_amf_encoder_open,
                         XGRID_VIDEO_CODEC_H264);
    probe_direct_encoder("amf", xgrid_amf_encoder_open,
                         XGRID_VIDEO_CODEC_AV1);
    probe_direct_encoder("qsv", xgrid_qsv_encoder_open,
                         XGRID_VIDEO_CODEC_H264);
    probe_direct_encoder("qsv", xgrid_qsv_encoder_open,
                         XGRID_VIDEO_CODEC_AV1);
    probe_direct_encoder("videotoolbox", xgrid_videotoolbox_encoder_open,
                         XGRID_VIDEO_CODEC_H264);
    probe_direct_encoder("videotoolbox", xgrid_videotoolbox_encoder_open,
                         XGRID_VIDEO_CODEC_AV1);
}

static void test_av1_av1c(void)
{
    /* Sequence-header OBUs produced by NVENC and libaom for 256x256 4:2:0. */
    static const uint8_t nvenc_obu[] = {
        0x0a, 0x0b, 0x00, 0x00, 0x00, 0x0c, 0x43, 0xfd,
        0xfe, 0x01, 0x0c, 0xc0, 0x20,
    };
    static const uint8_t nvenc_expected[] = {
        0x81, 0x01, 0x0c, 0x00, 0x0a, 0x0b, 0x00, 0x00, 0x00,
        0x0c, 0x43, 0xfd, 0xfe, 0x01, 0x0c, 0xc0, 0x20,
    };
    static const uint8_t aom_obu[] = {
        0x0a, 0x0b, 0x00, 0x00, 0x00, 0x03, 0xbf, 0xff,
        0xf9, 0xb5, 0xf2, 0x00, 0x80,
    };
    static const uint8_t aom_expected[] = {
        0x81, 0x00, 0x0c, 0x00, 0x0a, 0x0b, 0x00, 0x00, 0x00,
        0x03, 0xbf, 0xff, 0xf9, 0xb5, 0xf2, 0x00, 0x80,
    };
    char error[256] = "";
    uint8_t *config = NULL;
    size_t config_size = 0;

    g_assert_true(xgrid_av1_build_av1c(
        nvenc_obu, sizeof(nvenc_obu), &config, &config_size, error,
        sizeof(error)));
    g_assert_cmpuint(config_size, ==, sizeof(nvenc_expected));
    g_assert_cmpmem(config, config_size, nvenc_expected,
                    sizeof(nvenc_expected));
    g_free(config);
    config = NULL;

    /* A bare sequence-header payload gets the same canonical OBU wrapper. */
    g_assert_true(xgrid_av1_build_av1c(
        nvenc_obu + 2, sizeof(nvenc_obu) - 2, &config, &config_size, error,
        sizeof(error)));
    g_assert_cmpuint(config_size, ==, sizeof(nvenc_expected));
    g_assert_cmpmem(config, config_size, nvenc_expected,
                    sizeof(nvenc_expected));
    g_free(config);
    config = NULL;

    g_assert_true(xgrid_av1_build_av1c(
        aom_obu, sizeof(aom_obu), &config, &config_size, error,
        sizeof(error)));
    g_assert_cmpuint(config_size, ==, sizeof(aom_expected));
    g_assert_cmpmem(config, config_size, aom_expected,
                    sizeof(aom_expected));
    g_free(config);
    {
        static const uint8_t bogus[] = { 0x00, 0x00 };

        config = NULL;
        config_size = 0;
        g_assert_false(xgrid_av1_build_av1c(
            bogus, sizeof(bogus), &config, &config_size, error,
            sizeof(error)));
        g_assert_null(config);
        g_assert_cmpuint(config_size, ==, 0);
    }
}

static void test_hardware_sized_recording(void)
{
    const char *extension = xgrid_record_file_extension();
    GError *error = NULL;
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-record-hw-XXXXXX", &error);
    g_autofree char *path = NULL;
    const XGridRecordEncoderPreference prefs[] = {
        XGRID_RECORD_ENCODER_NVENC,
        XGRID_RECORD_ENCODER_AMF,
        XGRID_RECORD_ENCODER_QSV,
        XGRID_RECORD_ENCODER_VIDEOTOOLBOX,
        XGRID_RECORD_ENCODER_AV1,
    };

    g_assert_no_error(error);
    g_assert_nonnull(directory);
    path = g_strdup_printf("%s/hw.%s", directory, extension);
    for (size_t i = 0; i < G_N_ELEMENTS(prefs); i++) {
        RecordContainerInfo info;

        g_assert_true(xgrid_record_start_with_encoder(
            path, 30, 80, prefs[i]));
        feed_frames(256, 256, 40);
        feed_audio(2);
        xgrid_record_queue_drain(xgrid_record_queue_peek());
        g_test_message("256x256 %s preference selected %s",
                       xgrid_record_encoder_preference_name(prefs[i]),
                       xgrid_record_encoder_name());
        xgrid_record_stop();
        g_assert_true(validate_container(path, extension, &info));
        g_assert_cmpint(info.video_streams, ==, 1);
        g_assert_cmpint(info.audio_streams, ==, 1);
        g_assert_cmpuint(info.media_bytes, >, 0);
        g_assert_cmpint(g_remove(path), ==, 0);
    }
    g_assert_cmpint(g_rmdir(directory), ==, 0);
}

#endif

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/record/live", test_live_recording);
    g_test_add_func("/xgrid/record/live-repeat", test_live_recording_repeat);
    g_test_add_func("/xgrid/record/live-capture",
                    test_live_recording_capture);
    g_test_add_func("/xgrid/record/live-resize",
                    test_live_recording_resolution_change);
    g_test_add_func("/xgrid/record/live-capture-resize",
                    test_live_recording_capture_resolution_change);
    g_test_add_func("/xgrid/record/encoders", test_encoders);
    g_test_add_func("/xgrid/record/skip", test_skip_due_frame);
#ifdef XGRID_RECORD_TEST_MP4
    g_test_add_func("/xgrid/record/encoder-selection",
                    test_encoder_selection);
    g_test_add_func("/xgrid/record/hardware-preferences",
                    test_hardware_preferences);
    g_test_add_func("/xgrid/record/hardware-backends",
                    test_direct_hardware_backends);
    g_test_add_func("/xgrid/record/av1-av1c", test_av1_av1c);
    g_test_add_func("/xgrid/record/hardware-sized",
                    test_hardware_sized_recording);
#endif
    return g_test_run();
}
