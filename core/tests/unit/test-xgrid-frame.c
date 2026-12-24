/*
 * XGrid frame surface tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-frame-sink.h"
#include "../../xgrid-core/display/xgrid-frame.h"

static XGridFrameSurface make_surface(uint32_t format, uint32_t width,
                                      uint32_t height, uint32_t stride,
                                      void *memory)
{
    XGridFrameSurface surface;

    xgrid_frame_surface_init(&surface);
    surface.kind = XGRID_FRAME_KIND_MEMORY;
    surface.format = format;
    surface.width = width;
    surface.height = height;
    surface.stride = stride;
    surface.memory = memory;
    surface.size = (size_t)stride * height;
    return surface;
}

static void test_bgra8(void)
{
    uint8_t pixels[] = {
        10, 20, 30, 40, 50, 60, 70, 80,
    };
    const uint8_t expected[] = {
        30, 20, 10, 255, 70, 60, 50, 255,
    };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_BGRA8, 2, 1, 8, pixels);
    size_t size = 0;

    uint8_t *rgba = xgrid_frame_copy_rgba8(&surface, &size);

    g_assert_nonnull(rgba);
    g_assert_cmpuint(size, ==, sizeof(expected));
    g_assert_cmpmem(rgba, size, expected, sizeof(expected));
    g_free(rgba);
}

static void test_rgba8_is_opaque(void)
{
    uint8_t pixels[] = { 1, 2, 3, 0, 4, 5, 6, 7 };
    const uint8_t expected[] = { 1, 2, 3, 255, 4, 5, 6, 255 };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_RGBA8, 2, 1, 8, pixels);
    size_t size = 0;

    uint8_t *rgba = xgrid_frame_copy_rgba8(&surface, &size);

    g_assert_nonnull(rgba);
    g_assert_cmpmem(rgba, size, expected, sizeof(expected));
    g_free(rgba);
}

static void test_rgb565(void)
{
    /* Red, green and blue in R5G6B5 order. */
    uint16_t pixels[] = { 0xf800, 0x07e0, 0x001f };
    const uint8_t expected[] = {
        255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255,
    };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_RGB565, 3, 1, 6, pixels);
    size_t size = 0;

    uint8_t *rgba = xgrid_frame_copy_rgba8(&surface, &size);

    g_assert_nonnull(rgba);
    g_assert_cmpmem(rgba, size, expected, sizeof(expected));
    g_free(rgba);
}

static void test_stride_padding(void)
{
    uint8_t pixels[] = {
        0x00, 0xf8, 0x00, 0x00, /* red, then two padding bytes */
        0x1f, 0x00, 0x00, 0x00, /* blue, then two padding bytes */
    };
    const uint8_t expected[] = {
        255, 0, 0, 255, 0, 0, 255, 255,
    };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_RGB565, 1, 2, 4, pixels);
    size_t size = 0;

    uint8_t *rgba = xgrid_frame_copy_rgba8(&surface, &size);

    g_assert_nonnull(rgba);
    g_assert_cmpmem(rgba, size, expected, sizeof(expected));
    g_free(rgba);
}

static void test_reusable_destination(void)
{
    uint8_t pixels[] = { 10, 20, 30, 40, 50, 60, 70, 80 };
    const uint8_t expected[] = { 30, 20, 10, 255, 70, 60, 50, 255 };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_BGRA8, 2, 1, 8, pixels);
    uint8_t out[sizeof(expected)] = { 0 };
    size_t size = 0;

    g_assert_true(
        xgrid_frame_convert_rgba8_to(&surface, out, sizeof(out), &size));
    g_assert_cmpuint(size, ==, sizeof(expected));
    g_assert_cmpmem(out, size, expected, sizeof(expected));

    surface.width = 3;
    surface.stride = 12;
    g_assert_false(xgrid_frame_convert_rgba8_to(&surface, out, sizeof(out),
                                                NULL));
}

static void test_unsupported(void)
{
    uint8_t pixels[] = { 1, 2, 3, 4 };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_UNKNOWN, 1, 1, 4, pixels);
    size_t size = 123;

    g_assert_null(xgrid_frame_copy_rgba8(&surface, &size));
    g_assert_cmpuint(size, ==, 123);
    g_assert_null(xgrid_frame_copy_rgba8(NULL, &size));
}

static int sink_poll_count;
static int sink_release_count;
static uint8_t sink_pixels[2 * 2 * 3];

static const uint8_t *sink_capture_acquire(void *opaque)
{
    return opaque == sink_pixels ? sink_pixels : NULL;
}

static void sink_capture_release(void *opaque)
{
    g_assert_true(opaque == sink_pixels);
    sink_release_count++;
}

static bool sink_capture(void *opaque, const XGridFrameSurface *frame,
                         bool flip, XGridFrameCapture *capture, int *width,
                         int *height)
{
    (void)opaque;
    (void)frame;
    (void)flip;

    if (capture == NULL) {
        return false;
    }
    capture->opaque = sink_pixels;
    capture->acquire = sink_capture_acquire;
    capture->release = sink_capture_release;
    *width = 2;
    *height = 2;
    return true;
}

static void sink_poll(void *opaque)
{
    (void)opaque;
    sink_poll_count++;
}

static void test_sink_capture_dispatch(void)
{
    XGridFrameSink sink = {
        .version = XGRID_FRAME_SINK_VERSION,
        .capture = sink_capture,
        .capture_poll = sink_poll,
    };
    XGridFrameSurface surface;
    XGridFrameCapture capture;
    int width = 0;
    int height = 0;

    xgrid_frame_surface_init(&surface);
    surface.kind = XGRID_FRAME_KIND_MEMORY;
    sink_poll_count = 0;
    sink_release_count = 0;

    xgrid_frame_sink_register(&sink);
    g_assert_true(xgrid_frame_sink_capture(&surface, false, &capture,
                                           &width, &height));
    g_assert_cmpint(width, ==, 2);
    g_assert_cmpint(height, ==, 2);
    g_assert_true(xgrid_frame_capture_valid(&capture));
    g_assert_true(capture.acquire(capture.opaque) == sink_pixels);
    capture.release(capture.opaque);
    g_assert_cmpint(sink_release_count, ==, 1);

    xgrid_frame_sink_capture_poll();
    g_assert_cmpint(sink_poll_count, ==, 1);

    xgrid_frame_sink_register(NULL);
    g_assert_false(xgrid_frame_sink_capture(&surface, false, &capture, &width,
                                            &height));
    g_assert_cmpint(width, ==, 0);
    g_assert_cmpint(height, ==, 0);
    g_assert_false(xgrid_frame_capture_valid(&capture));
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/frame/bgra8", test_bgra8);
    g_test_add_func("/xgrid/frame/rgba8-opaque", test_rgba8_is_opaque);
    g_test_add_func("/xgrid/frame/rgb565", test_rgb565);
    g_test_add_func("/xgrid/frame/stride-padding", test_stride_padding);
    g_test_add_func("/xgrid/frame/reusable-destination",
                    test_reusable_destination);
    g_test_add_func("/xgrid/frame/unsupported", test_unsupported);
    g_test_add_func("/xgrid/frame/sink-capture", test_sink_capture_dispatch);

    return g_test_run();
}
