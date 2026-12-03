/*
 * XGrid frame surface helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-frame.h"

#include <glib.h>
#include <string.h>

uint8_t *xgrid_frame_copy_rgba8(const XGridFrameSurface *source, size_t *size)
{
    if (source == NULL || source->memory == NULL || source->width == 0 ||
        source->height == 0 || source->stride == 0) {
        return NULL;
    }

    const uint32_t width = source->width;
    const uint32_t height = source->height;
    const size_t out_stride = (size_t)width * 4;
    const size_t out_size = out_stride * height;
    uint8_t *out = g_malloc(out_size);

    switch (source->format) {
    case XGRID_FRAME_FORMAT_BGRA8:
        for (uint32_t y = 0; y < height; y++) {
            const uint8_t *line =
                (const uint8_t *)source->memory + (size_t)y * source->stride;
            uint8_t *dst = out + (size_t)y * out_stride;
            for (uint32_t x = 0; x < width; x++) {
                dst[x * 4 + 0] = line[x * 4 + 2];
                dst[x * 4 + 1] = line[x * 4 + 1];
                dst[x * 4 + 2] = line[x * 4 + 0];
                dst[x * 4 + 3] = 255;
            }
        }
        break;
    case XGRID_FRAME_FORMAT_RGBA8:
        for (uint32_t y = 0; y < height; y++) {
            const uint8_t *line =
                (const uint8_t *)source->memory + (size_t)y * source->stride;
            uint8_t *dst = out + (size_t)y * out_stride;
            for (uint32_t x = 0; x < width; x++) {
                dst[x * 4 + 0] = line[x * 4 + 0];
                dst[x * 4 + 1] = line[x * 4 + 1];
                dst[x * 4 + 2] = line[x * 4 + 2];
                dst[x * 4 + 3] = 255;
            }
        }
        break;
    case XGRID_FRAME_FORMAT_RGB565:
        for (uint32_t y = 0; y < height; y++) {
            const uint8_t *line =
                (const uint8_t *)source->memory + (size_t)y * source->stride;
            uint8_t *dst = out + (size_t)y * out_stride;
            for (uint32_t x = 0; x < width; x++) {
                uint16_t value;
                memcpy(&value, line + x * 2, sizeof(value));
                uint8_t r = (value >> 11) & 0x1f;
                uint8_t g = (value >> 5) & 0x3f;
                uint8_t b = value & 0x1f;
                dst[x * 4 + 0] = (uint8_t)((r << 3) | (r >> 2));
                dst[x * 4 + 1] = (uint8_t)((g << 2) | (g >> 4));
                dst[x * 4 + 2] = (uint8_t)((b << 3) | (b >> 2));
                dst[x * 4 + 3] = 255;
            }
        }
        break;
    default:
        g_free(out);
        return NULL;
    }

    if (size != NULL) {
        *size = out_size;
    }
    return out;
}
