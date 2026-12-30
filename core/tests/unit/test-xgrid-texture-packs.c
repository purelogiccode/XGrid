/*
 * XGrid texture pack tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Covers canonical Xbox format decoding, the RGBA texture identity hash, PNG
 * and DDS replacement loading with mip generation, selection-file priority and
 * texture dumping.
 */

#include "qemu/osdep.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/textures/xgrid-texture-packs.h"
#include "stb_image_write.h"

static void put_u16le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void put_u32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static void assert_rgba(const uint8_t *p, uint8_t r, uint8_t g, uint8_t b,
                        uint8_t a)
{
    g_assert_cmphex(p[0], ==, r);
    g_assert_cmphex(p[1], ==, g);
    g_assert_cmphex(p[2], ==, b);
    g_assert_cmphex(p[3], ==, a);
}

static void test_decode_formats(void)
{
    uint8_t rgba[64];
    const uint8_t argb[] = { 0x11, 0x22, 0x33, 0x44 };
    g_assert_true(xgrid_texture_decode_rgba(0x06, argb, sizeof(argb), 1, 1, 4,
                                            NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x33, 0x22, 0x11, 0x44);

    const uint8_t xrgb[] = { 0x11, 0x22, 0x33, 0x44 };
    g_assert_true(xgrid_texture_decode_rgba(0x07, xrgb, sizeof(xrgb), 1, 1, 4,
                                            NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x33, 0x22, 0x11, 0xFF);

    const uint8_t abgr[] = { 0x33, 0x22, 0x11, 0x44 };
    g_assert_true(xgrid_texture_decode_rgba(0x3A, abgr, sizeof(abgr), 1, 1, 4,
                                            NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x33, 0x22, 0x11, 0x44);

    const uint8_t bgra[] = { 0x44, 0x33, 0x22, 0x11 };
    g_assert_true(xgrid_texture_decode_rgba(0x3B, bgra, sizeof(bgra), 1, 1, 4,
                                            NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x33, 0x22, 0x11, 0x44);

    const uint8_t rgba_order[] = { 0x44, 0x11, 0x22, 0x33 };
    g_assert_true(xgrid_texture_decode_rgba(
        0x3C, rgba_order, sizeof(rgba_order), 1, 1, 4, NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x33, 0x22, 0x11, 0x44);

    const uint8_t l8[] = { 0x80 };
    g_assert_true(xgrid_texture_decode_rgba(0x00, l8, sizeof(l8), 1, 1, 1, NULL,
                                            0, rgba, 4));
    assert_rgba(rgba, 0x80, 0x80, 0x80, 0xFF);
    g_assert_true(xgrid_texture_decode_rgba(0x13, l8, sizeof(l8), 1, 1, 1, NULL,
                                            0, rgba, 4));
    assert_rgba(rgba, 0x80, 0x80, 0x80, 0xFF);

    const uint8_t al8[] = { 0x40 };
    g_assert_true(xgrid_texture_decode_rgba(0x01, al8, sizeof(al8), 1, 1, 1,
                                            NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x40, 0x40, 0x40, 0x40);

    const uint8_t a8[] = { 0x7F };
    g_assert_true(xgrid_texture_decode_rgba(0x19, a8, sizeof(a8), 1, 1, 1, NULL,
                                            0, rgba, 4));
    assert_rgba(rgba, 0xFF, 0xFF, 0xFF, 0x7F);

    const uint8_t a8y8[] = { 0x90, 0x20 };
    g_assert_true(xgrid_texture_decode_rgba(0x1A, a8y8, sizeof(a8y8), 1, 1, 2,
                                            NULL, 0, rgba, 4));
    assert_rgba(rgba, 0x90, 0x90, 0x90, 0x20);

    const uint8_t rgb565[] = { 0x00, 0xF8 };
    g_assert_true(xgrid_texture_decode_rgba(0x05, rgb565, sizeof(rgb565), 1, 1,
                                            2, NULL, 0, rgba, 4));
    assert_rgba(rgba, 0xFF, 0, 0, 0xFF);

    const uint8_t argb1555[] = { 0x00, 0xFC };
    g_assert_true(xgrid_texture_decode_rgba(0x02, argb1555, sizeof(argb1555), 1,
                                            1, 2, NULL, 0, rgba, 4));
    assert_rgba(rgba, 0xFF, 0, 0, 0xFF);
    const uint8_t argb1555_blue[] = { 0x1F, 0x00 };
    g_assert_true(xgrid_texture_decode_rgba(
        0x02, argb1555_blue, sizeof(argb1555_blue), 1, 1, 2, NULL, 0, rgba, 4));
    assert_rgba(rgba, 0, 0, 0xFF, 0);

    const uint8_t argb4444[] = { 0xDC, 0xFE };
    g_assert_true(xgrid_texture_decode_rgba(0x04, argb4444, sizeof(argb4444), 1,
                                            1, 2, NULL, 0, rgba, 4));
    assert_rgba(rgba, 0xEE, 0xDD, 0xCC, 0xFF);

    const uint8_t indices[] = { 0, 1 };
    const uint8_t palette[8] = { 1, 2, 3, 4, 5, 6, 7, 8 };
    g_assert_true(xgrid_texture_decode_rgba(0x0B, indices, sizeof(indices), 2,
                                            1, 2, palette, 2, rgba, 8));
    assert_rgba(&rgba[0], 3, 2, 1, 4);
    assert_rgba(&rgba[4], 7, 6, 5, 8);

    uint8_t dxt1[8] = {
        0x1F, 0x00, /* c0 = blue, c0 < c1: transparent mode */
        0x00, 0xF8, /* c1 = red */
        0xE4, 0x00, 0x00, 0x00, /* indices 0,1,2,3 */
    };
    g_assert_true(xgrid_texture_decode_rgba(0x0C, dxt1, sizeof(dxt1), 4, 4, 0,
                                            NULL, 0, rgba, 16 * 4));
    assert_rgba(&rgba[0], 0, 0, 0xFF, 0xFF);
    assert_rgba(&rgba[4], 0xFF, 0, 0, 0xFF);
    assert_rgba(&rgba[8], 0x80, 0, 0x80, 0xFF);
    assert_rgba(&rgba[12], 0, 0, 0, 0);

    uint8_t dxt5[16];
    memset(dxt5, 0, sizeof(dxt5));
    dxt5[0] = 0xFF; /* a0 */
    dxt5[1] = 0x00; /* a1 */
    uint64_t alpha_bits = UINT64_C(0x111111111111); /* every index 1 -> a1 */
    for (int i = 0; i < 6; i++) {
        dxt5[2 + i] = (uint8_t)(alpha_bits >> (8 * i));
    }
    put_u16le(dxt5 + 8, 0xFFFF);
    put_u16le(dxt5 + 10, 0xFFFF);
    memset(dxt5 + 12, 0, 4);
    g_assert_true(xgrid_texture_decode_rgba(0x0F, dxt5, sizeof(dxt5), 4, 4, 0,
                                            NULL, 0, rgba, 16 * 4));
    assert_rgba(&rgba[0], 0xFF, 0xFF, 0xFF, 0x00);

    g_assert_false(xgrid_texture_format_supported(0x27));
    g_assert_false(xgrid_texture_decode_rgba(0x0C, dxt1, 4, 4, 4, 0, NULL, 0,
                                             rgba, sizeof(rgba)));
    g_assert_false(
        xgrid_texture_decode_rgba(0x06, argb, 3, 1, 1, 4, NULL, 0, rgba, 4));
    g_assert_false(xgrid_texture_decode_rgba(0x0B, indices, sizeof(indices), 2,
                                             1, 2, NULL, 0, rgba, 8));
}

static void test_hash(void)
{
    const uint8_t pixels[] = { 1, 2, 3, 4, 5, 6, 7, 8 };
    const uint64_t hash = xgrid_texture_hash_rgba(pixels, 2, 1);
    g_assert_cmphex(hash, ==, UINT64_C(0x81bb92773bfef04b));
    char hex[17];
    xgrid_texture_hash_hex(hash, hex);
    g_assert_cmpstr(hex, ==, "81bb92773bfef04b");
}

static bool write_file(const char *path, const void *data, size_t size)
{
    return g_file_set_contents(path, (const char *)data, (gssize)size, NULL);
}

static void write_png(const char *path, const uint8_t *rgba, int width,
                      int height)
{
    g_assert_true(stbi_write_png(path, width, height, 4, rgba, width * 4) != 0);
}

static void build_dds_rgba(uint8_t *dds, uint32_t width, uint32_t height,
                           const uint8_t *pixels)
{
    memset(dds, 0, 128);
    memcpy(dds, "DDS ", 4);
    put_u32le(dds + 4, 124);
    put_u32le(dds + 12, height);
    put_u32le(dds + 16, width);
    put_u32le(dds + 20, width * 4);
    put_u32le(dds + 28, 1);
    put_u32le(dds + 76, 32);
    put_u32le(dds + 80, 0x41); /* DDPF_RGB | DDPF_ALPHAPIXELS */
    put_u32le(dds + 88, 32);
    put_u32le(dds + 92, 0x000000FF);
    put_u32le(dds + 96, 0x0000FF00);
    put_u32le(dds + 100, 0x00FF0000);
    put_u32le(dds + 104, 0xFF000000);
    memcpy(dds + 128, pixels, (size_t)width * height * 4);
}

static void test_image_load(void)
{
    char *root = g_dir_make_tmp("xgrid-texture-packs-XXXXXX", NULL);
    g_assert_nonnull(root);
    const uint8_t pixels[] = {
        0x10, 0x20, 0x30, 0xFF, 0xF0, 0xE0, 0xD0, 0xFF,
        0x00, 0x00, 0x00, 0x00, 0x40, 0x50, 0x60, 0x80,
    };
    char *png_path = g_build_filename(root, "test.png", NULL);
    char *dds_path = g_build_filename(root, "test.dds", NULL);
    char *bad_path = g_build_filename(root, "bad.png", NULL);
    write_png(png_path, pixels, 2, 2);

    char why[256];
    XGridTextureImage *image =
        xgrid_texture_image_load(png_path, why, sizeof(why));
    g_assert_nonnull(image);
    g_assert_cmpuint(image->width, ==, 2);
    g_assert_cmpuint(image->height, ==, 2);
    g_assert_cmpuint(image->levels, ==, 2);
    g_assert_cmpuint(memcmp(image->level[0].pixels, pixels, 16), ==, 0);
    g_assert_cmpuint(image->level[1].width, ==, 1);
    g_assert_cmpuint(image->level[1].height, ==, 1);
    g_assert_cmpuint(image->level[1].pixels[0], ==, 0x50);
    xgrid_texture_image_free(image);

    uint8_t dds[128 + 16];
    build_dds_rgba(dds, 2, 2, pixels);
    g_assert_true(write_file(dds_path, dds, sizeof(dds)));
    image = xgrid_texture_image_load(dds_path, why, sizeof(why));
    g_assert_nonnull(image);
    g_assert_cmpuint(image->width, ==, 2);
    g_assert_cmpuint(image->levels, ==, 2);
    g_assert_cmpuint(memcmp(image->level[0].pixels, pixels, 16), ==, 0);
    xgrid_texture_image_free(image);

    uint8_t dxt_dds[128 + 8] = { 0 };
    memcpy(dxt_dds, "DDS ", 4);
    put_u32le(dxt_dds + 4, 124);
    put_u32le(dxt_dds + 12, 4);
    put_u32le(dxt_dds + 16, 4);
    put_u32le(dxt_dds + 76, 32);
    put_u32le(dxt_dds + 80, 0x4); /* DDPF_FOURCC */
    memcpy(dxt_dds + 84, "DXT1", 4);
    put_u16le(dxt_dds + 128, 0xF800);
    put_u16le(dxt_dds + 130, 0x001F);
    g_assert_true(write_file(dds_path, dxt_dds, sizeof(dxt_dds)));
    image = xgrid_texture_image_load(dds_path, why, sizeof(why));
    g_assert_nonnull(image);
    g_assert_cmpuint(image->width, ==, 4);
    g_assert_cmpuint(image->levels, ==, 3);
    assert_rgba(image->level[0].pixels, 0xFF, 0, 0, 0xFF);
    xgrid_texture_image_free(image);

    const uint8_t not_image[] = "not an image";
    g_assert_true(write_file(bad_path, not_image, sizeof(not_image)));
    image = xgrid_texture_image_load(bad_path, why, sizeof(why));
    g_assert_null(image);
    g_assert_true(strstr(why, "PNG") != NULL || strstr(why, "image") != NULL);
    image = xgrid_texture_image_load(png_path, NULL, 0);
    g_assert_nonnull(image);
    xgrid_texture_image_free(image);

    g_remove(png_path);
    g_remove(dds_path);
    g_remove(bad_path);
    g_free(png_path);
    g_free(dds_path);
    g_free(bad_path);
    g_rmdir(root);
    g_free(root);
}

static void test_packs_lookup_and_dump(void)
{
    char *root = g_dir_make_tmp("xgrid-texture-packs-XXXXXX", NULL);
    g_assert_nonnull(root);
    char *pack_a = g_build_filename(root, "pack-a", NULL);
    char *pack_b = g_build_filename(root, "pack-b", NULL);
    char *dumps = g_build_filename(root, "dumps", NULL);
    char *selection = g_build_filename(root, "selection.txt", NULL);
    g_assert_cmpint(g_mkdir_with_parents(pack_a, 0700), ==, 0);
    g_assert_cmpint(g_mkdir_with_parents(pack_b, 0700), ==, 0);

    const uint8_t red[4] = { 0xFF, 0, 0, 0xFF };
    const uint8_t blue[4] = { 0, 0, 0xFF, 0xFF };
    const uint8_t green[4] = { 0, 0xFF, 0, 0xFF };
    const uint64_t shared_hash = xgrid_texture_hash_rgba(red, 1, 1);
    const uint64_t other_hash = xgrid_texture_hash_rgba(green, 1, 1);
    char shared_name[32];
    char other_name[32];
    char shared_hex[17];
    char other_hex[17];
    xgrid_texture_hash_hex(shared_hash, shared_hex);
    xgrid_texture_hash_hex(other_hash, other_hex);
    snprintf(shared_name, sizeof(shared_name), "%s.png", shared_hex);
    snprintf(other_name, sizeof(other_name), "%s.dds", other_hex);

    char *path = g_build_filename(pack_a, shared_name, NULL);
    write_png(path, red, 1, 1);
    g_free(path);
    path = g_build_filename(pack_b, shared_name, NULL);
    write_png(path, blue, 1, 1);
    g_free(path);

    uint8_t dds[128 + 4];
    build_dds_rgba(dds, 1, 1, green);
    path = g_build_filename(pack_b, other_name, NULL);
    g_assert_true(write_file(path, dds, sizeof(dds)));
    g_free(path);

    /* A damaged file is indexed but rejected lazily with a warning. */
    const uint64_t bad_hash = UINT64_C(0x123456789abcdef0);
    path = g_build_filename(pack_b, "123456789abcdef0.png", NULL);
    const uint8_t bad_bytes[] = "broken";
    g_assert_true(write_file(path, bad_bytes, sizeof(bad_bytes)));
    g_free(path);

    char manifest[4096];
    snprintf(manifest, sizeof(manifest), "%s\n%s\n", pack_a, pack_b);
    g_assert_true(write_file(selection, manifest, strlen(manifest)));

    XGridTexturePacks *packs = xgrid_texture_packs_new(selection, dumps);
    g_assert_nonnull(packs);
    g_assert_true(xgrid_texture_packs_active(packs));
    g_assert_cmpuint(xgrid_texture_packs_source_count(packs), ==, 2);
    g_assert_cmpuint(xgrid_texture_packs_entry_count(packs), ==, 3);

    const XGridTextureImage *image =
        xgrid_texture_packs_find(packs, shared_hash);
    g_assert_nonnull(image);
    assert_rgba(image->level[0].pixels, 0xFF, 0, 0, 0xFF); /* pack-a wins */
    g_assert_true(xgrid_texture_packs_find(packs, shared_hash) == image);

    image = xgrid_texture_packs_find(packs, other_hash);
    g_assert_nonnull(image);
    assert_rgba(image->level[0].pixels, 0, 0xFF, 0, 0xFF);

    g_assert_null(xgrid_texture_packs_find(packs, bad_hash));
    g_assert_null(xgrid_texture_packs_find(packs, bad_hash));

    xgrid_texture_packs_dump(packs, shared_hash, red, 1, 1);
    char *dump_path = g_build_filename(dumps, shared_name, NULL);
    g_assert_true(g_file_test(dump_path, G_FILE_TEST_IS_REGULAR));
    g_assert_true(g_remove(dump_path) == 0);
    xgrid_texture_packs_dump(packs, shared_hash, red, 1, 1);
    g_assert_false(g_file_test(dump_path, G_FILE_TEST_IS_REGULAR));
    g_free(dump_path);

    xgrid_texture_packs_free(packs);

    /* A selection without a dump directory still indexes replacements. */
    packs = xgrid_texture_packs_new(selection, NULL);
    g_assert_nonnull(packs);
    g_assert_cmpuint(xgrid_texture_packs_entry_count(packs), ==, 3);
    xgrid_texture_packs_free(packs);

    path = g_build_filename(pack_a, shared_name, NULL);
    g_remove(path);
    g_free(path);
    path = g_build_filename(pack_b, shared_name, NULL);
    g_remove(path);
    g_free(path);
    path = g_build_filename(pack_b, other_name, NULL);
    g_remove(path);
    g_free(path);
    path = g_build_filename(pack_b, "123456789abcdef0.png", NULL);
    g_remove(path);
    g_free(path);
    g_remove(selection);
    g_rmdir(dumps);
    g_rmdir(pack_a);
    g_rmdir(pack_b);
    g_rmdir(root);
    g_free(pack_a);
    g_free(pack_b);
    g_free(dumps);
    g_free(selection);
    g_free(root);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/texture-packs/decode-formats", test_decode_formats);
    g_test_add_func("/xgrid/texture-packs/hash", test_hash);
    g_test_add_func("/xgrid/texture-packs/image-load", test_image_load);
    g_test_add_func("/xgrid/texture-packs/packs-lookup-dump",
                    test_packs_lookup_and_dump);
    return g_test_run();
}
