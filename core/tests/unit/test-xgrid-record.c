/*
 * XGrid recording container tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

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

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/record/live", test_live_recording);
    g_test_add_func("/xgrid/record/live-capture",
                    test_live_recording_capture);
    g_test_add_func("/xgrid/record/live-resize",
                    test_live_recording_resolution_change);
    g_test_add_func("/xgrid/record/live-capture-resize",
                    test_live_recording_capture_resolution_change);
    return g_test_run();
}
