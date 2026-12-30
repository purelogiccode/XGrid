/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - frame hash support.
 */
#include "xgrid2_frame_hash.h"

#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static uint32_t rd_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void hash_set_error(char *error, size_t error_size, const char *text)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", text);
    }
}

bool xgrid2_frame_hash_bmp_file(const char *path, uint32_t *hash,
                                uint32_t *width, uint32_t *height, char *error,
                                size_t error_size)
{
    if (hash != NULL) {
        *hash = 0;
    }
    if (width != NULL) {
        *width = 0;
    }
    if (height != NULL) {
        *height = 0;
    }
    if (path == NULL || path[0] == '\0') {
        hash_set_error(error, error_size, "no frame-capture path was given");
        return false;
    }
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        hash_set_error(error, error_size, "the frame capture could not be opened");
        return false;
    }
    uint8_t header[54];
    if (fread(header, 1, sizeof(header), file) != sizeof(header)) {
        hash_set_error(error, error_size, "the frame capture header is truncated");
        fclose(file);
        return false;
    }
    if (header[0] != 'B' || header[1] != 'M') {
        hash_set_error(error, error_size, "the frame capture is not a BMP");
        fclose(file);
        return false;
    }
    const uint32_t data_offset = rd_u32(header + 10);
    const uint32_t dib_size = rd_u32(header + 14);
    const int32_t signed_width = (int32_t)rd_u32(header + 18);
    const int32_t signed_height = (int32_t)rd_u32(header + 22);
    const uint16_t planes = (uint16_t)(header[26] | ((uint16_t)header[27] << 8));
    const uint16_t bpp = (uint16_t)(header[28] | ((uint16_t)header[29] << 8));
    const uint32_t compression = rd_u32(header + 30);
    if (dib_size < 40 || signed_width <= 0 || signed_height == 0 ||
        planes != 1 || bpp != 32 || compression != 0 ||
        data_offset < sizeof(header) || data_offset > (uint32_t)LONG_MAX) {
        hash_set_error(error, error_size,
                       "the frame capture uses an unsupported BMP layout");
        fclose(file);
        return false;
    }
    const bool top_down = signed_height < 0;
    const int64_t signed_abs_height =
        top_down ? -(int64_t)signed_height : (int64_t)signed_height;
    if (signed_abs_height <= 0 || signed_abs_height > 16384 ||
        signed_width > 16384) {
        hash_set_error(error, error_size,
                       "the frame capture dimensions are out of range");
        fclose(file);
        return false;
    }
    const uint32_t w = (uint32_t)signed_width;
    const uint32_t h = (uint32_t)signed_abs_height;
    const size_t row_bytes = (size_t)w * 4u;
    uint8_t *row = malloc(row_bytes);
    if (row == NULL) {
        hash_set_error(error, error_size, "out of memory");
        fclose(file);
        return false;
    }
    uint32_t fnv = 2166136261u;
    if (top_down && fseek(file, (long)data_offset, SEEK_SET) != 0) {
        hash_set_error(error, error_size, "the frame capture pixels are truncated");
        free(row);
        fclose(file);
        return false;
    }
    for (uint32_t y = 0; y < h; y++) {
        if (!top_down) {
            const uint64_t row_index = (uint64_t)(h - 1u - y);
            const uint64_t offset =
                (uint64_t)data_offset + row_index * (uint64_t)row_bytes;
            if (offset > (uint64_t)LONG_MAX ||
                fseek(file, (long)offset, SEEK_SET) != 0) {
                hash_set_error(error, error_size,
                               "the frame capture pixels are truncated");
                free(row);
                fclose(file);
                return false;
            }
        }
        if (fread(row, 1, row_bytes, file) != row_bytes) {
            hash_set_error(error, error_size,
                           "the frame capture pixels are truncated");
            free(row);
            fclose(file);
            return false;
        }
        for (uint32_t x = 0; x < w; x++) {
            const uint8_t *pixel = row + (size_t)x * 4u;
            /* BMP 32-bit BI_RGB pixels are B, G, R, A. */
            fnv = (fnv ^ pixel[2]) * 16777619u;
            fnv = (fnv ^ pixel[1]) * 16777619u;
            fnv = (fnv ^ pixel[0]) * 16777619u;
        }
    }
    free(row);
    fclose(file);
    if (hash != NULL) {
        *hash = fnv;
    }
    if (width != NULL) {
        *width = w;
    }
    if (height != NULL) {
        *height = h;
    }
    return true;
}
