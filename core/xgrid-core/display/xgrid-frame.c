/*
 * XGrid frame surface helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-frame.h"

#include <glib.h>
#include <string.h>

static bool xgrid_frame_rgba8_size(const XGridFrameSurface *source,
                                   size_t *out_stride, size_t *out_size)
{
    if (source == NULL || source->memory == NULL || source->width == 0 ||
        source->height == 0 || source->stride == 0) {
        return false;
    }

    switch (source->format) {
    case XGRID_FRAME_FORMAT_BGRA8:
    case XGRID_FRAME_FORMAT_RGBA8:
    case XGRID_FRAME_FORMAT_RGB565:
        break;
    default:
        return false;
    }

    uint64_t stride = (uint64_t)source->width * 4;
    if (stride > SIZE_MAX / source->height) {
        return false;
    }

    *out_stride = (size_t)stride;
    *out_size = (size_t)stride * source->height;
    return true;
}

bool xgrid_frame_convert_rgba8_to(const XGridFrameSurface *source, uint8_t *dst,
                                  size_t dst_size, size_t *size)
{
    size_t out_stride;
    size_t out_size;

    if (dst == NULL || !xgrid_frame_rgba8_size(source, &out_stride, &out_size) ||
        dst_size < out_size) {
        return false;
    }

    const uint32_t width = source->width;
    const uint32_t height = source->height;

    switch (source->format) {
    case XGRID_FRAME_FORMAT_BGRA8:
        for (uint32_t y = 0; y < height; y++) {
            const uint8_t *line =
                (const uint8_t *)source->memory + (size_t)y * source->stride;
            uint8_t *out = dst + (size_t)y * out_stride;
#if G_BYTE_ORDER == G_LITTLE_ENDIAN
            for (uint32_t x = 0; x < width; x++) {
                uint32_t pixel;
                memcpy(&pixel, line + (size_t)x * 4, sizeof(pixel));
                pixel = ((pixel & 0x000000FFu) << 16) |
                        (pixel & 0x0000FF00u) |
                        ((pixel & 0x00FF0000u) >> 16) | 0xFF000000u;
                memcpy(out + (size_t)x * 4, &pixel, sizeof(pixel));
            }
#else
            for (uint32_t x = 0; x < width; x++) {
                out[x * 4 + 0] = line[x * 4 + 2];
                out[x * 4 + 1] = line[x * 4 + 1];
                out[x * 4 + 2] = line[x * 4 + 0];
                out[x * 4 + 3] = 255;
            }
#endif
        }
        break;
    case XGRID_FRAME_FORMAT_RGBA8:
        for (uint32_t y = 0; y < height; y++) {
            const uint8_t *line =
                (const uint8_t *)source->memory + (size_t)y * source->stride;
            uint8_t *out = dst + (size_t)y * out_stride;
#if G_BYTE_ORDER == G_LITTLE_ENDIAN
            for (uint32_t x = 0; x < width; x++) {
                uint32_t pixel;
                memcpy(&pixel, line + (size_t)x * 4, sizeof(pixel));
                pixel = (pixel & 0x00FFFFFFu) | 0xFF000000u;
                memcpy(out + (size_t)x * 4, &pixel, sizeof(pixel));
            }
#else
            for (uint32_t x = 0; x < width; x++) {
                out[x * 4 + 0] = line[x * 4 + 0];
                out[x * 4 + 1] = line[x * 4 + 1];
                out[x * 4 + 2] = line[x * 4 + 2];
                out[x * 4 + 3] = 255;
            }
#endif
        }
        break;
    case XGRID_FRAME_FORMAT_RGB565:
        for (uint32_t y = 0; y < height; y++) {
            const uint8_t *line =
                (const uint8_t *)source->memory + (size_t)y * source->stride;
            uint8_t *out = dst + (size_t)y * out_stride;
            for (uint32_t x = 0; x < width; x++) {
                uint16_t value;
                memcpy(&value, line + (size_t)x * 2, sizeof(value));
                uint8_t r = (value >> 11) & 0x1f;
                uint8_t g = (value >> 5) & 0x3f;
                uint8_t b = value & 0x1f;
                out[x * 4 + 0] = (uint8_t)((r << 3) | (r >> 2));
                out[x * 4 + 1] = (uint8_t)((g << 2) | (g >> 4));
                out[x * 4 + 2] = (uint8_t)((b << 3) | (b >> 2));
                out[x * 4 + 3] = 255;
            }
        }
        break;
    }

    if (size != NULL) {
        *size = out_size;
    }
    return true;
}

uint8_t *xgrid_frame_copy_rgba8(const XGridFrameSurface *source, size_t *size)
{
    size_t out_stride;
    size_t out_size;

    if (!xgrid_frame_rgba8_size(source, &out_stride, &out_size)) {
        return NULL;
    }

    uint8_t *out = g_malloc(out_size);
    if (!xgrid_frame_convert_rgba8_to(source, out, out_size, size)) {
        g_free(out);
        return NULL;
    }
    return out;
}
