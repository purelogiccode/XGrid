/*
 * Unit tests for NV2A texture conversion, S3TC decode-into and scratch reuse.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/nv2a_int.h"
#include "hw/xbox/nv2a/pgraph/s3tc.h"
#include "hw/xbox/nv2a/pgraph/texture.h"

/* The linked texture.c object retains pgraph helpers that are not under test. */
void *nv_dma_map(NV2AState *d, hwaddr dma_obj_address, hwaddr *len)
{
    (void)d;
    (void)dma_obj_address;
    (void)len;
    g_assert_not_reached();
}

uint64_t memory_region_size(MemoryRegion *mr)
{
    (void)mr;
    g_assert_not_reached();
}

static TextureShape make_shape(unsigned int color_format,
                               unsigned int width, unsigned int height,
                               unsigned int depth)
{
    TextureShape shape;
    memset(&shape, 0, sizeof(shape));
    shape.dimensionality = 2;
    shape.color_format = color_format;
    shape.levels = 1;
    shape.width = width;
    shape.height = height;
    shape.depth = depth;
    shape.pitch = width;
    return shape;
}

static void test_texture_scratch_reuse(void)
{
    TextureScratch scratch = { 0 };

    uint8_t *first = pgraph_texture_scratch_reserve(&scratch, 4096);
    g_assert_nonnull(first);
    g_assert_cmpuint(scratch.capacity, >=, 64 * 1024);

    uint8_t *second = pgraph_texture_scratch_reserve(&scratch, 2048);
    g_assert_true(first == second);

    uint8_t *grown = pgraph_texture_scratch_reserve(&scratch, 200000);
    g_assert_nonnull(grown);
    g_assert_cmpuint(scratch.capacity, >=, 200000);
    memset(grown, 0x5a, 200000);

    pgraph_texture_scratch_destroy(&scratch);
    g_assert_null(scratch.data);
    g_assert_cmpuint(scratch.capacity, ==, 0);
}

static void test_convert_indexed_into(void)
{
    TextureShape shape = make_shape(
        NV097_SET_TEXTURE_FORMAT_COLOR_SZ_I8_A8R8G8B8, 2, 2, 1);
    const uint8_t data[] = {
        0, 1, 0xEE,
        2, 3, 0xEE,
    };
    const uint32_t palette[] = {
        0x11223344, 0x55667788, 0x99AABBCC, 0xDDEEFF00,
    };
    uint32_t dst[4] = { 0 };
    size_t converted_size = 0;

    g_assert_true(pgraph_texture_format_needs_conversion(shape.color_format));
    g_assert_cmpuint(pgraph_texture_converted_size(shape, 2, 2, 1), ==, 16);

    g_assert_true(pgraph_convert_texture_data_into(
                      shape, data, (const uint8_t *)palette, 2, 2, 1, 3, 0,
                      (uint8_t *)dst, &converted_size) == (uint8_t *)dst);
    g_assert_cmpuint(converted_size, ==, 16);
    for (int i = 0; i < 4; i++) {
        g_assert_cmphex(dst[i], ==, palette[i]);
    }

    uint8_t *allocated = pgraph_convert_texture_data(
        shape, data, (const uint8_t *)palette, 2, 2, 1, 3, 0,
        &converted_size);
    g_assert_nonnull(allocated);
    g_assert_cmpuint(converted_size, ==, 16);
    g_assert_cmpint(memcmp(allocated, dst, 16), ==, 0);
    g_free(allocated);
}

static void test_convert_yuy2_formats_into(void)
{
    const uint8_t data[] = { 128, 128, 128, 128 };
    const unsigned int formats[] = {
        NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_CR8YB8CB8YA8,
        NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_YB8CR8YA8CB8,
    };

    for (unsigned int i = 0; i < ARRAY_SIZE(formats); i++) {
        TextureShape shape = make_shape(formats[i], 2, 1, 1);
        uint8_t dst[8];
        memset(dst, 0xAA, sizeof(dst));

        g_assert_true(pgraph_convert_texture_data_into(
            shape, data, NULL, 2, 1, 1, 4, 0, dst, NULL) == dst);
        for (int pixel = 0; pixel < 2; pixel++) {
            g_assert_cmpuint(dst[pixel * 4 + 0], ==, 130);
            g_assert_cmpuint(dst[pixel * 4 + 1], ==, 130);
            g_assert_cmpuint(dst[pixel * 4 + 2], ==, 130);
            g_assert_cmpuint(dst[pixel * 4 + 3], ==, 255);
        }
    }
}

static void test_convert_r6g5b5_into(void)
{
    TextureShape shape = make_shape(
        NV097_SET_TEXTURE_FORMAT_COLOR_SZ_R6G5B5, 2, 1, 1);
    const uint8_t data[] = { 0xFF, 0xFF, 0x00, 0x80 };
    uint8_t dst[9];
    memset(dst, 0xAA, sizeof(dst));

    g_assert_true(pgraph_convert_texture_data_into(
        shape, data, NULL, 2, 1, 1, 4, 0, dst, NULL) == dst);
    g_assert_cmpuint(dst[0], ==, 255);
    g_assert_cmpuint(dst[1], ==, 255);
    g_assert_cmpuint(dst[2], ==, 255);
    g_assert_cmpuint(dst[3], ==, 255);
    g_assert_cmpuint(dst[4], ==, 0x82);
    g_assert_cmpuint(dst[5], ==, 0);
    g_assert_cmpuint(dst[6], ==, 0);
    g_assert_cmpuint(dst[7], ==, 255);
    g_assert_cmpuint(dst[8], ==, 0xAA);
}

static void test_convert_passthrough_returns_null(void)
{
    TextureShape shape = make_shape(
        NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8R8G8B8, 1, 1, 1);
    uint8_t dst[4] = { 1, 2, 3, 4 };
    size_t converted_size = 1234;

    g_assert_false(pgraph_texture_format_needs_conversion(shape.color_format));
    g_assert_null(pgraph_convert_texture_data_into(
        shape, dst, NULL, 1, 1, 1, 4, 0, dst, &converted_size));
    g_assert_cmpuint(converted_size, ==, 1234);
    g_assert_cmpuint(dst[0], ==, 1);
    g_assert_cmpuint(dst[3], ==, 4);
}

static void check_solid_pixels(const uint8_t *pixels, int count,
                               uint8_t r, uint8_t g, uint8_t b, uint8_t a)
{
    for (int i = 0; i < count; i++) {
        g_assert_cmpuint(pixels[i * 4 + 0], ==, r);
        g_assert_cmpuint(pixels[i * 4 + 1], ==, g);
        g_assert_cmpuint(pixels[i * 4 + 2], ==, b);
        g_assert_cmpuint(pixels[i * 4 + 3], ==, a);
    }
}

static void test_s3tc_2d_into(void)
{
    uint8_t dst[4 * 4 * 4 + 16];
    uint8_t *out = dst + 8;
    memset(dst, 0xAA, sizeof(dst));

    /* DXT1: c0=red (0xF800), c1=blue (0x001F), indices all 0. */
    const uint8_t dxt1[8] = { 0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0 };
    s3tc_decompress_2d_into(S3TC_DECOMPRESS_FORMAT_DXT1, dxt1, 4, 4, out);
    check_solid_pixels(out, 16, 255, 0, 0, 255);
    for (int i = 0; i < 8; i++) {
        g_assert_cmpuint(dst[i], ==, 0xAA);
        g_assert_cmpuint(dst[8 + 64 + i], ==, 0xAA);
    }

    /* DXT3: zero alpha nibbles, c0=red, indices all 0. */
    memset(dst, 0xAA, sizeof(dst));
    const uint8_t dxt3[16] = {
        0, 0, 0, 0, 0, 0, 0, 0,
        0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0,
    };
    s3tc_decompress_2d_into(S3TC_DECOMPRESS_FORMAT_DXT3, dxt3, 4, 4, out);
    check_solid_pixels(out, 16, 255, 0, 0, 0);
    g_assert_cmpuint(dst[0], ==, 0xAA);
    g_assert_cmpuint(dst[sizeof(dst) - 1], ==, 0xAA);

    /* DXT5: a0=255, a1=0, first pixel alpha index 1, rest index 0. */
    memset(dst, 0xAA, sizeof(dst));
    const uint8_t dxt5[16] = {
        0xFF, 0x00, 0x01, 0, 0, 0, 0, 0,
        0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0,
    };
    s3tc_decompress_2d_into(S3TC_DECOMPRESS_FORMAT_DXT5, dxt5, 4, 4, out);
    g_assert_cmpuint(out[0], ==, 255);
    g_assert_cmpuint(out[1], ==, 0);
    g_assert_cmpuint(out[2], ==, 0);
    g_assert_cmpuint(out[3], ==, 0);
    check_solid_pixels(out + 4, 15, 255, 0, 0, 255);
    g_assert_cmpuint(dst[0], ==, 0xAA);
    g_assert_cmpuint(dst[sizeof(dst) - 1], ==, 0xAA);

    uint8_t *allocated = s3tc_decompress_2d(S3TC_DECOMPRESS_FORMAT_DXT5,
                                            dxt5, 4, 4);
    g_assert_nonnull(allocated);
    g_assert_cmpint(memcmp(allocated, out, 64), ==, 0);
    g_free(allocated);
}

static void test_s3tc_3d_into(void)
{
    static const uint16_t colors[5] = {
        0xF800, /* red */
        0x07E0, /* green */
        0x001F, /* blue */
        0xFFFF, /* white */
        0x0000, /* black */
    };
    uint8_t blocks[5 * 8];
    for (int z = 0; z < 5; z++) {
        uint8_t *block = blocks + z * 8;
        memset(block, 0, 8);
        block[0] = colors[z] & 0xFF;
        block[1] = colors[z] >> 8;
    }

    uint8_t dst[4 * 4 * 5 * 4 + 16];
    uint8_t *out = dst + 8;
    memset(dst, 0xAA, sizeof(dst));
    s3tc_decompress_3d_into(S3TC_DECOMPRESS_FORMAT_DXT1, blocks, 4, 4, 5,
                            out);
    for (int z = 0; z < 5; z++) {
        uint8_t *slice = out + z * 4 * 4 * 4;
        switch (z) {
        case 0: check_solid_pixels(slice, 16, 255, 0, 0, 255); break;
        case 1: check_solid_pixels(slice, 16, 0, 255, 0, 255); break;
        case 2: check_solid_pixels(slice, 16, 0, 0, 255, 255); break;
        case 3: check_solid_pixels(slice, 16, 255, 255, 255, 255); break;
        default: check_solid_pixels(slice, 16, 0, 0, 0, 255); break;
        }
    }
    for (int i = 0; i < 8; i++) {
        g_assert_cmpuint(dst[i], ==, 0xAA);
        g_assert_cmpuint(dst[8 + 320 + i], ==, 0xAA);
    }
}

static void test_surface_scale_rows(void)
{
    static const unsigned int widths[] = {
        1, 2, 3, 5, 7, 8, 9, 15, 16, 17, 19, 31, 32, 33,
    };

    for (unsigned int bpp = 1; bpp <= 4; bpp++) {
        for (unsigned int factor = 1; factor <= 8; factor++) {
            for (unsigned int wi = 0; wi < ARRAY_SIZE(widths); wi++) {
                unsigned int width = widths[wi];
                size_t src_size = (size_t)width * bpp;
                size_t expanded_size = src_size * factor;
                uint8_t *src_buf = g_malloc(expanded_size + 2);
                uint8_t *dst_buf = g_malloc(expanded_size + 2);
                uint8_t *src = src_buf + 1;
                uint8_t *dst = dst_buf + 1;

                memset(src_buf, 0x3C, expanded_size + 2);
                for (size_t i = 0; i < expanded_size; i++) {
                    src[i] = (uint8_t)(i * 37u + 11u);
                }
                memset(dst_buf, 0xA5, expanded_size + 2);
                pgraph_surface_scale_expand_row(dst, src, width, bpp, factor);
                for (unsigned int x = 0; x < width; x++) {
                    for (unsigned int i = 0; i < factor; i++) {
                        const uint8_t *expanded =
                            dst + (size_t)(x * factor + i) * bpp;
                        const uint8_t *pixel = src + (size_t)x * bpp;
                        for (unsigned int b = 0; b < bpp; b++) {
                            g_assert_cmpuint(expanded[b], ==, pixel[b]);
                        }
                    }
                }
                g_assert_cmpuint(dst_buf[0], ==, 0xA5);
                g_assert_cmpuint(dst_buf[expanded_size + 1], ==, 0xA5);

                memset(dst_buf, 0x5A, expanded_size + 2);
                pgraph_surface_scale_shrink_row(dst, src, width, bpp, factor);
                for (unsigned int x = 0; x < width; x++) {
                    const uint8_t *shrunk = dst + (size_t)x * bpp;
                    const uint8_t *source =
                        src + (size_t)x * factor * bpp;
                    for (unsigned int b = 0; b < bpp; b++) {
                        g_assert_cmpuint(shrunk[b], ==, source[b]);
                    }
                }
                g_assert_cmpuint(dst_buf[0], ==, 0x5A);
                g_assert_cmpuint(dst_buf[src_size + 1], ==, 0x5A);

                g_free(src_buf);
                g_free(dst_buf);
            }
        }
    }
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/nv2a/texture/scratch-reuse", test_texture_scratch_reuse);
    g_test_add_func("/nv2a/texture/convert-indexed",
                    test_convert_indexed_into);
    g_test_add_func("/nv2a/texture/convert-yuy2",
                    test_convert_yuy2_formats_into);
    g_test_add_func("/nv2a/texture/convert-r6g5b5",
                    test_convert_r6g5b5_into);
    g_test_add_func("/nv2a/texture/convert-passthrough",
                    test_convert_passthrough_returns_null);
    g_test_add_func("/nv2a/texture/s3tc-2d-into", test_s3tc_2d_into);
    g_test_add_func("/nv2a/texture/s3tc-3d-into", test_s3tc_3d_into);
    g_test_add_func("/nv2a/texture/surface-scale-rows",
                    test_surface_scale_rows);
    return g_test_run();
}
