/*
 * XGrid frame surface tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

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

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/frame/bgra8", test_bgra8);
    g_test_add_func("/xgrid/frame/rgba8-opaque", test_rgba8_is_opaque);
    g_test_add_func("/xgrid/frame/rgb565", test_rgb565);
    g_test_add_func("/xgrid/frame/stride-padding", test_stride_padding);
    g_test_add_func("/xgrid/frame/unsupported", test_unsupported);

    return g_test_run();
}
