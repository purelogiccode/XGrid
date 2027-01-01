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

static void test_wide_rows(void)
{
    static const uint32_t formats[] = {
        XGRID_FRAME_FORMAT_BGRA8,
        XGRID_FRAME_FORMAT_RGBA8,
        XGRID_FRAME_FORMAT_RGB565,
    };

    for (uint32_t width = 1; width <= 19; width++) {
        for (uint32_t height = 1; height <= 3; height++) {
            for (size_t f = 0; f < G_N_ELEMENTS(formats); f++) {
                uint32_t format = formats[f];
                uint32_t bpp = format == XGRID_FRAME_FORMAT_RGB565 ? 2 : 4;
                uint32_t stride = width * bpp + 12;
                size_t source_size = (size_t)stride * height;
                size_t output_size = (size_t)width * 4 * height;
                uint8_t *source = g_malloc(source_size);
                uint8_t *output = g_malloc(output_size);
                XGridFrameSurface surface;
                size_t size = 0;

                for (size_t i = 0; i < source_size; i++) {
                    source[i] = (uint8_t)(i * 37u + f * 11u + width);
                }
                memset(output, 0xa5, output_size);
                surface = make_surface(format, width, height, stride, source);
                g_assert_true(xgrid_frame_convert_rgba8_to(
                    &surface, output, output_size, &size));
                g_assert_cmpuint(size, ==, output_size);

                for (uint32_t y = 0; y < height; y++) {
                    for (uint32_t x = 0; x < width; x++) {
                        const uint8_t *src = source + (size_t)y * stride +
                                             (size_t)x * bpp;
                        const uint8_t *out = output +
                                             ((size_t)y * width + x) * 4;
                        uint8_t r, g, b;

                        if (format == XGRID_FRAME_FORMAT_BGRA8) {
                            r = src[2];
                            g = src[1];
                            b = src[0];
                        } else if (format == XGRID_FRAME_FORMAT_RGBA8) {
                            r = src[0];
                            g = src[1];
                            b = src[2];
                        } else {
                            uint16_t value;
                            uint8_t r5, g6, b5;

                            memcpy(&value, src, sizeof(value));
                            r5 = (value >> 11) & 0x1f;
                            g6 = (value >> 5) & 0x3f;
                            b5 = value & 0x1f;
                            r = (uint8_t)((r5 << 3) | (r5 >> 2));
                            g = (uint8_t)((g6 << 2) | (g6 >> 4));
                            b = (uint8_t)((b5 << 3) | (b5 >> 2));
                        }
                        g_assert_cmpuint(out[0], ==, r);
                        g_assert_cmpuint(out[1], ==, g);
                        g_assert_cmpuint(out[2], ==, b);
                        g_assert_cmpuint(out[3], ==, 255);
                    }
                }

                g_free(output);
                g_free(source);
            }
        }
    }
}

static void test_rgba_row_to_bgra(void)
{
    uint8_t input[19 * 4 + 1];
    uint8_t output[19 * 4 + 1];

    for (uint32_t i = 0; i < sizeof(input); i++) {
        input[i] = (uint8_t)(i * 29u + 7u);
    }
    memset(output, 0x5a, sizeof(output));
    for (uint32_t width = 1; width <= 19; width++) {
        xgrid_frame_row_rgba8_to_bgra8(output + 1, input + 1, width);
        for (uint32_t x = 0; x < width; x++) {
            g_assert_cmpuint(output[1 + x * 4 + 0], ==,
                             input[1 + x * 4 + 2]);
            g_assert_cmpuint(output[1 + x * 4 + 1], ==,
                             input[1 + x * 4 + 1]);
            g_assert_cmpuint(output[1 + x * 4 + 2], ==,
                             input[1 + x * 4 + 0]);
            g_assert_cmpuint(output[1 + x * 4 + 3], ==,
                             input[1 + x * 4 + 3]);
        }
    }
    xgrid_frame_row_rgba8_to_bgra8(NULL, input, 1);
    xgrid_frame_row_rgba8_to_bgra8(output, NULL, 1);
    xgrid_frame_row_rgba8_to_bgra8(output, input, 0);
}

static void test_rejects_undersized_surfaces(void)
{
    uint8_t pixels[16] = { 0 };
    uint8_t out[64] = { 0 };
    XGridFrameSurface surface =
        make_surface(XGRID_FRAME_FORMAT_BGRA8, 4, 1, 12, pixels);
    surface.size = 12;
    g_assert_null(xgrid_frame_copy_rgba8(&surface, NULL));
    g_assert_false(xgrid_frame_convert_rgba8_to(&surface, out, sizeof(out),
                                                NULL));

    surface = make_surface(XGRID_FRAME_FORMAT_BGRA8, 2, 2, 8, pixels);
    surface.size = 12;
    g_assert_false(xgrid_frame_convert_rgba8_to(&surface, out, sizeof(out),
                                                NULL));

    surface = make_surface(XGRID_FRAME_FORMAT_RGB565, 3, 1, 4, pixels);
    surface.size = 4;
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
    g_test_add_func("/xgrid/frame/undersized-surfaces",
                    test_rejects_undersized_surfaces);
    g_test_add_func("/xgrid/frame/unsupported", test_unsupported);
    g_test_add_func("/xgrid/frame/wide-rows", test_wide_rows);
    g_test_add_func("/xgrid/frame/rgba-row-to-bgra", test_rgba_row_to_bgra);
    g_test_add_func("/xgrid/frame/sink-capture", test_sink_capture_dispatch);

    return g_test_run();
}
