/*
 * xbased native core - shared XGrid texture pack module tests.
 *
 * Exercises Xbox format decoding, the canonical texture hash and PNG/DDS
 * replacement loading through the module compiled into Core2.
 */
#include "xgrid-texture-packs.h"

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#include "stb_image_write.h"

static int failures;

#define CHECK(expr)                                                          \
    do {                                                                     \
        if (!(expr)) {                                                       \
            fprintf(stderr, "%s:%d: check failed: %s\n", __FILE__, __LINE__, \
                    #expr);                                                  \
            failures++;                                                      \
        }                                                                    \
    } while (0)

static void write_file(const char *path, const void *data, size_t size)
{
    FILE *file = fopen(path, "wb");
    CHECK(file != NULL);
    if (file != NULL) {
        CHECK(fwrite(data, 1, size, file) == size);
        fclose(file);
    }
}

static void put_u32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static const char *temp_path(const char *suffix, char *out, size_t out_size)
{
    const char *tmp = getenv("TMP");
    if (!tmp || !tmp[0]) {
        tmp = getenv("TEMP");
    }
    if (!tmp || !tmp[0]) {
        tmp = ".";
    }
    snprintf(out, out_size, "%s/texpack_test_%d%s", tmp, (int)getpid(), suffix);
    return out;
}

static void test_decode_and_hash(void)
{
    const uint8_t argb[] = { 0x11, 0x22, 0x33, 0x44 };
    uint8_t rgba[4] = { 0 };
    CHECK(xgrid_texture_format_supported(0x06));
    CHECK(xgrid_texture_decode_rgba(0x06, argb, sizeof(argb), 1, 1, 4, NULL, 0,
                                    rgba, sizeof(rgba)));
    CHECK(rgba[0] == 0x33 && rgba[1] == 0x22 && rgba[2] == 0x11 &&
          rgba[3] == 0x44);
    CHECK(xgrid_texture_hash_rgba(rgba, 1, 1) != 0);
    CHECK(!xgrid_texture_format_supported(0x27));
    CHECK(!xgrid_texture_decode_rgba(0x06, argb, 3, 1, 1, 4, NULL, 0, rgba,
                                     sizeof(rgba)));
}

static void test_png_and_dds_image_load(void)
{
    const uint8_t pixels[] = {
        0x10, 0x20, 0x30, 0xFF, 0xF0, 0xE0, 0xD0, 0xFF,
    };
    char png_path[1024];
    temp_path(".png", png_path, sizeof(png_path));
    CHECK(stbi_write_png(png_path, 2, 1, 4, pixels, 2 * 4) != 0);

    char why[128] = "";
    XGridTextureImage *image =
        xgrid_texture_image_load(png_path, why, sizeof(why));
    CHECK(image != NULL);
    if (image != NULL) {
        CHECK(image->width == 2 && image->height == 1 && image->levels == 2);
        CHECK(memcmp(image->level[0].pixels, pixels, sizeof(pixels)) == 0);
        xgrid_texture_image_free(image);
    }
    remove(png_path);

    uint8_t dds[128 + 4] = { 0 };
    memcpy(dds, "DDS ", 4);
    put_u32le(dds + 4, 124);
    put_u32le(dds + 12, 1); /* height */
    put_u32le(dds + 16, 1); /* width */
    put_u32le(dds + 76, 32);
    put_u32le(dds + 80, 0x41);
    put_u32le(dds + 88, 32);
    put_u32le(dds + 92, 0x000000FFu);
    put_u32le(dds + 96, 0x0000FF00u);
    put_u32le(dds + 100, 0x00FF0000u);
    put_u32le(dds + 104, 0xFF000000u);
    dds[128] = 0xFF; /* red channel from the 0x000000FF mask */
    dds[131] = 0xFF; /* alpha channel from the 0xFF000000 mask */
    char dds_path[1024];
    temp_path(".dds", dds_path, sizeof(dds_path));
    write_file(dds_path, dds, sizeof(dds));
    image = xgrid_texture_image_load(dds_path, why, sizeof(why));
    CHECK(image != NULL);
    if (image != NULL) {
        CHECK(image->width == 1 && image->height == 1);
        CHECK(image->level[0].pixels[0] == 0xFF);
        CHECK(image->level[0].pixels[1] == 0x00);
        CHECK(image->level[0].pixels[2] == 0x00);
        CHECK(image->level[0].pixels[3] == 0xFF);
        xgrid_texture_image_free(image);
    }
    remove(dds_path);

    char bad_path[1024];
    temp_path(".bad", bad_path, sizeof(bad_path));
    const char bad[] = "not an image";
    write_file(bad_path, bad, sizeof(bad));
    CHECK(xgrid_texture_image_load(bad_path, why, sizeof(why)) == NULL);
    remove(bad_path);
}

int main(void)
{
    test_decode_and_hash();
    test_png_and_dds_image_load();
    if (failures != 0) {
        fprintf(stderr, "texpack_test: %d failure(s)\n", failures);
        return 1;
    }
    printf("PASS texpack_test\n");
    return 0;
}
