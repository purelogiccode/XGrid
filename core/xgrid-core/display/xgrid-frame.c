/*
 * XGrid frame surface helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-frame.h"

#include <glib.h>
#include <string.h>

#if (defined(__SSE2__) || defined(_M_X64) || \
     (defined(_M_IX86_FP) && _M_IX86_FP >= 2)) && \
    G_BYTE_ORDER == G_LITTLE_ENDIAN
#include <emmintrin.h>
#define XGRID_FRAME_SSE2 1
#endif

static bool xgrid_frame_rgba8_size(const XGridFrameSurface *source,
                                   size_t *out_stride, size_t *out_size)
{
    if (source == NULL || source->memory == NULL || source->width == 0 ||
        source->height == 0 || source->stride == 0) {
        return false;
    }

    uint32_t bytes_per_pixel;
    switch (source->format) {
    case XGRID_FRAME_FORMAT_BGRA8:
    case XGRID_FRAME_FORMAT_RGBA8:
        bytes_per_pixel = 4;
        break;
    case XGRID_FRAME_FORMAT_RGB565:
        bytes_per_pixel = 2;
        break;
    default:
        return false;
    }

    uint64_t row_bytes = (uint64_t)source->width * bytes_per_pixel;
    if (source->stride < row_bytes) {
        return false;
    }

    uint64_t last_row_end = row_bytes;
    if (source->height > 1) {
        if ((uint64_t)source->stride >
            (UINT64_MAX - row_bytes) / (uint64_t)(source->height - 1)) {
            return false;
        }
        last_row_end =
            (uint64_t)(source->height - 1) * source->stride + row_bytes;
    }
    if (last_row_end > source->size) {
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

#ifdef XGRID_FRAME_SSE2
static inline __m128i xgrid_frame_swap_rb_epi32(__m128i v)
{
    const __m128i rb_mask = _mm_set1_epi32(0x00FF00FF);
    const __m128i g_mask = _mm_set1_epi32(0x0000FF00);
    __m128i rb = _mm_and_si128(v, rb_mask);
    __m128i g = _mm_and_si128(v, g_mask);

    return _mm_or_si128(
        g, _mm_or_si128(_mm_srli_epi32(rb, 16), _mm_slli_epi32(rb, 16)));
}
#endif

static void xgrid_frame_row_bgra8_to_rgba8(uint8_t *dst, const uint8_t *src,
                                           uint32_t width)
{
    uint32_t x = 0;

#ifdef XGRID_FRAME_SSE2
    const __m128i alpha = _mm_set1_epi32((int)0xFF000000u);

    for (; x + 4 <= width; x += 4) {
        size_t offset = (size_t)x * 4;
        __m128i v = _mm_loadu_si128(
            (const __m128i *)(const void *)(src + offset));
        __m128i out = _mm_or_si128(xgrid_frame_swap_rb_epi32(v), alpha);

        _mm_storeu_si128((__m128i *)(void *)(dst + offset), out);
    }
#endif
    for (; x < width; x++) {
        size_t offset = (size_t)x * 4;

        dst[offset + 0] = src[offset + 2];
        dst[offset + 1] = src[offset + 1];
        dst[offset + 2] = src[offset + 0];
        dst[offset + 3] = 255;
    }
}

static void xgrid_frame_row_rgba8_opaque(uint8_t *dst, const uint8_t *src,
                                         uint32_t width)
{
    uint32_t x = 0;

#ifdef XGRID_FRAME_SSE2
    const __m128i alpha = _mm_set1_epi32((int)0xFF000000u);

    for (; x + 4 <= width; x += 4) {
        size_t offset = (size_t)x * 4;
        __m128i v = _mm_loadu_si128(
            (const __m128i *)(const void *)(src + offset));

        _mm_storeu_si128((__m128i *)(void *)(dst + offset),
                         _mm_or_si128(v, alpha));
    }
#endif
    for (; x < width; x++) {
        size_t offset = (size_t)x * 4;

        dst[offset + 0] = src[offset + 0];
        dst[offset + 1] = src[offset + 1];
        dst[offset + 2] = src[offset + 2];
        dst[offset + 3] = 255;
    }
}

void xgrid_frame_row_rgba8_to_bgra8(uint8_t *dst, const uint8_t *src,
                                    uint32_t width)
{
    uint32_t x = 0;

    if (dst == NULL || src == NULL || width == 0) {
        return;
    }

#ifdef XGRID_FRAME_SSE2
    const __m128i alpha = _mm_set1_epi32((int)0xFF000000u);

    for (; x + 4 <= width; x += 4) {
        size_t offset = (size_t)x * 4;
        __m128i v = _mm_loadu_si128(
            (const __m128i *)(const void *)(src + offset));
        __m128i out = _mm_or_si128(xgrid_frame_swap_rb_epi32(v),
                                   _mm_and_si128(v, alpha));

        _mm_storeu_si128((__m128i *)(void *)(dst + offset), out);
    }
#endif
    for (; x < width; x++) {
        size_t offset = (size_t)x * 4;

        dst[offset + 0] = src[offset + 2];
        dst[offset + 1] = src[offset + 1];
        dst[offset + 2] = src[offset + 0];
        dst[offset + 3] = src[offset + 3];
    }
}

static void xgrid_frame_row_rgb565_to_rgba8(uint8_t *dst, const uint8_t *src,
                                            uint32_t width)
{
    uint32_t x = 0;

#ifdef XGRID_FRAME_SSE2
    const __m128i zero = _mm_setzero_si128();
    const __m128i mask5 = _mm_set1_epi32(0x1F);
    const __m128i mask6 = _mm_set1_epi32(0x3F);
    const __m128i alpha = _mm_set1_epi32((int)0xFF000000u);

    for (; x + 4 <= width; x += 4) {
        __m128i packed = _mm_loadl_epi64(
            (const __m128i *)(const void *)(src + (size_t)x * 2));
        __m128i v = _mm_unpacklo_epi16(packed, zero);
        __m128i r = _mm_and_si128(_mm_srli_epi32(v, 11), mask5);
        __m128i g = _mm_and_si128(_mm_srli_epi32(v, 5), mask6);
        __m128i b = _mm_and_si128(v, mask5);
        __m128i r8 = _mm_or_si128(_mm_slli_epi32(r, 3),
                                  _mm_srli_epi32(r, 2));
        __m128i g8 = _mm_or_si128(_mm_slli_epi32(g, 2),
                                  _mm_srli_epi32(g, 4));
        __m128i b8 = _mm_or_si128(_mm_slli_epi32(b, 3),
                                  _mm_srli_epi32(b, 2));
        __m128i out = _mm_or_si128(
            r8, _mm_or_si128(_mm_slli_epi32(g8, 8),
                             _mm_or_si128(_mm_slli_epi32(b8, 16), alpha)));

        _mm_storeu_si128((__m128i *)(void *)(dst + (size_t)x * 4), out);
    }
#endif
    for (; x < width; x++) {
        uint16_t value;
        uint8_t r;
        uint8_t g;
        uint8_t b;
        uint8_t *out = dst + (size_t)x * 4;

        memcpy(&value, src + (size_t)x * 2, sizeof(value));
        r = (value >> 11) & 0x1f;
        g = (value >> 5) & 0x3f;
        b = value & 0x1f;
        out[0] = (uint8_t)((r << 3) | (r >> 2));
        out[1] = (uint8_t)((g << 2) | (g >> 4));
        out[2] = (uint8_t)((b << 3) | (b >> 2));
        out[3] = 255;
    }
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
    const uint8_t *memory = (const uint8_t *)source->memory;

    switch (source->format) {
    case XGRID_FRAME_FORMAT_BGRA8:
        for (uint32_t y = 0; y < height; y++) {
            xgrid_frame_row_bgra8_to_rgba8(
                dst + (size_t)y * out_stride,
                memory + (size_t)y * source->stride, width);
        }
        break;
    case XGRID_FRAME_FORMAT_RGBA8:
        for (uint32_t y = 0; y < height; y++) {
            xgrid_frame_row_rgba8_opaque(
                dst + (size_t)y * out_stride,
                memory + (size_t)y * source->stride, width);
        }
        break;
    case XGRID_FRAME_FORMAT_RGB565:
        for (uint32_t y = 0; y < height; y++) {
            xgrid_frame_row_rgb565_to_rgba8(
                dst + (size_t)y * out_stride,
                memory + (size_t)y * source->stride, width);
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