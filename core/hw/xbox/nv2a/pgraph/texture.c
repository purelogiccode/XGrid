/*
 * QEMU Geforce NV2A implementation
 *
 * Copyright (c) 2012 espes
 * Copyright (c) 2015 Jannik Vogel
 * Copyright (c) 2018-2025 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include "hw/xbox/nv2a/nv2a_int.h"
#include "texture-bounds.h"
#include "texture.h"
#include "util.h"

#if defined(__SSE2__) || defined(_M_X64) || \
    (defined(_M_IX86_FP) && _M_IX86_FP >= 2)
#include <emmintrin.h>
#define PGRAPH_SURFACE_SCALE_SSE2 1
#endif

const BasicColorFormatInfo kelvin_color_format_info_map[66] = {
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_Y8] = { 1, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_AY8] = { 1, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A1R5G5B5] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_X1R5G5B5] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A4R4G4B4] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_R5G6B5] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8R8G8B8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_X8R8G8B8] = { 4, false },

    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_I8_A8R8G8B8] = { 1, false },

    [NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT1_A1R5G5B5] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT23_A8R8G8B8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT45_A8R8G8B8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A1R5G5B5] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_R5G6B5] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8R8G8B8] = { 4, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_Y8] = { 1, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_G8B8] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8] = { 1, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8Y8] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_AY8] = { 1, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_X1R5G5B5] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A4R4G4B4] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_X8R8G8B8] = { 4, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8] = { 1, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8Y8] = { 2, true },

    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_R6G5B5] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_G8B8] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_R8B8] = { 2, false },

    [NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_CR8YB8CB8YA8] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_YB8CR8YA8CB8] = { 2, true },

    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_DEPTH_Y16_FIXED] = { 2, false, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_DEPTH_X8_Y24_FIXED] = { 4, true,
                                                                     true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_DEPTH_X8_Y24_FLOAT] = { 4, true,
                                                                     true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_DEPTH_Y16_FIXED] = { 2, true,
                                                                  true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_DEPTH_Y16_FLOAT] = { 2, true,
                                                                  true },

    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_Y16] = { 2, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_YB_16_YA_16] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_Y16] = { 2, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_YB16YA16] = { 4, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8B8G8R8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_B8G8R8A8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_R8G8B8A8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8B8G8R8] = { 4, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_B8G8R8A8] = { 4, true },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_R8G8B8A8] = { 4, true },
};

hwaddr pgraph_get_texture_phys_addr(PGRAPHState *pg, int texture_idx)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    int i = texture_idx;

    uint32_t fmt = pgraph_reg_r(pg, NV_PGRAPH_TEXFMT0 + i*4);
    unsigned int dma_select =
        GET_MASK(fmt, NV_PGRAPH_TEXFMT0_CONTEXT_DMA);

    hwaddr offset = pgraph_reg_r(pg, NV_PGRAPH_TEXOFFSET0 + i*4);

    hwaddr dma_len;
    uint8_t *texture_data;
    if (dma_select) {
        texture_data = (uint8_t*)nv_dma_map(d, pg->dma_b, &dma_len);
    } else {
        texture_data = (uint8_t*)nv_dma_map(d, pg->dma_a, &dma_len);
    }
    if (offset >= dma_len) {
        warn_report_once("nv2a: texture %d offset 0x%" PRIx64
                         " is outside its DMA region", i, (uint64_t)offset);
        return memory_region_size(d->vram);
    }
    assert(offset < dma_len);
    texture_data += offset;

    return texture_data - d->vram_ptr;
}

hwaddr pgraph_get_texture_palette_phys_addr_length(PGRAPHState *pg, int texture_idx, size_t *length)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    int i = texture_idx;

    uint32_t palette = pgraph_reg_r(pg, NV_PGRAPH_TEXPALETTE0 + i*4);
    bool palette_dma_select =
        GET_MASK(palette, NV_PGRAPH_TEXPALETTE0_CONTEXT_DMA);
    unsigned int palette_length_index =
        GET_MASK(palette, NV_PGRAPH_TEXPALETTE0_LENGTH);
    unsigned int palette_offset =
        palette & NV_PGRAPH_TEXPALETTE0_OFFSET;

    unsigned int palette_length = 0;
    switch (palette_length_index) {
    case NV_PGRAPH_TEXPALETTE0_LENGTH_256: palette_length = 256; break;
    case NV_PGRAPH_TEXPALETTE0_LENGTH_128: palette_length = 128; break;
    case NV_PGRAPH_TEXPALETTE0_LENGTH_64: palette_length = 64; break;
    case NV_PGRAPH_TEXPALETTE0_LENGTH_32: palette_length = 32; break;
    default: assert(!"Invalid palette length"); break;
    }
    if (length) {
        *length = palette_length * 4;
    }

    hwaddr palette_dma_len;
    uint8_t *palette_data;
    if (palette_dma_select) {
        palette_data = (uint8_t*)nv_dma_map(d, pg->dma_b, &palette_dma_len);
    } else {
        palette_data = (uint8_t*)nv_dma_map(d, pg->dma_a, &palette_dma_len);
    }
    if (palette_offset >= palette_dma_len) {
        warn_report_once("nv2a: texture %d palette offset 0x%" PRIx64
                         " is outside its DMA region", i,
                         (uint64_t)palette_offset);
        return memory_region_size(d->vram);
    }
    assert(palette_offset < palette_dma_len);
    palette_data += palette_offset;

    return palette_data - d->vram_ptr;
}

size_t pgraph_get_texture_length(PGRAPHState *pg, TextureShape *shape)
{
    BasicColorFormatInfo f = kelvin_color_format_info_map[shape->color_format];
    size_t length = 0;

    if (f.linear) {
        if (shape->dimensionality != 2 || shape->cubemap) {
            return 0;
        }
        return pgraph_texture_linear_length(shape->width, shape->height,
                                            shape->pitch,
                                            f.bytes_per_pixel);
    }

    if (shape->dimensionality < 2) {
        return 0;
    }

    unsigned int w = shape->width, h = shape->height;
    unsigned int d = shape->dimensionality >= 3 ? shape->depth : 1;
    if (shape->border) {
        w = MAX(16, w * 2);
        h = MAX(16, h * 2);
        if (shape->dimensionality >= 3) {
            d = MAX(16, d * 2);
        }
    }

    if (!pgraph_is_texture_format_compressed(pg, shape->color_format)) {
        for (int level = 0; level < (int)shape->levels; level++) {
            w = MAX(w, 1);
            h = MAX(h, 1);
            if (shape->dimensionality >= 3) {
                d = MAX(d, 1);
            }
            length += (size_t)w * h * d * f.bytes_per_pixel;
            w /= 2;
            h /= 2;
            if (shape->dimensionality >= 3) {
                d /= 2;
            }
        }
    } else {
        /* Compressed textures are a bit different */
        unsigned int block_size =
            shape->color_format ==
                    NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT1_A1R5G5B5 ?
                8 : 16;
        for (int level = 0; level < (int)shape->levels; level++) {
            w = MAX(w, 1);
            h = MAX(h, 1);
            unsigned int phys_w = (w + 3) & ~3,
                         phys_h = (h + 3) & ~3;
            if (shape->dimensionality >= 3) {
                d = MAX(d, 1);
                length += (size_t)phys_w / 4 * phys_h / 4 * d * block_size;
                d /= 2;
            } else {
                length += (size_t)phys_w / 4 * phys_h / 4 * block_size;
            }
            w /= 2;
            h /= 2;
        }
    }

    if (shape->cubemap) {
        length = (length + NV2A_CUBEMAP_FACE_ALIGNMENT - 1) &
                 ~(NV2A_CUBEMAP_FACE_ALIGNMENT - 1);
        length *= 6;
    }

    return length;
}

TextureShape pgraph_get_texture_shape(PGRAPHState *pg, int texture_idx)
{
    int i = texture_idx;

    uint32_t ctl_0 = pgraph_reg_r(pg, NV_PGRAPH_TEXCTL0_0 + i*4);
    uint32_t ctl_1 = pgraph_reg_r(pg, NV_PGRAPH_TEXCTL1_0 + i*4);
    uint32_t fmt = pgraph_reg_r(pg, NV_PGRAPH_TEXFMT0 + i*4);

#if DEBUG_NV2A
    uint32_t filter = pgraph_reg_r(pg, NV_PGRAPH_TEXFILTER0 + i*4);
    uint32_t address = pgraph_reg_r(pg, NV_PGRAPH_TEXADDRESS0 + i*4);
#endif

    unsigned int min_mipmap_level =
        GET_MASK(ctl_0, NV_PGRAPH_TEXCTL0_0_MIN_LOD_CLAMP);
    unsigned int max_mipmap_level =
        GET_MASK(ctl_0, NV_PGRAPH_TEXCTL0_0_MAX_LOD_CLAMP);

    unsigned int pitch =
        GET_MASK(ctl_1, NV_PGRAPH_TEXCTL1_0_IMAGE_PITCH);

    bool cubemap =
        GET_MASK(fmt, NV_PGRAPH_TEXFMT0_CUBEMAPENABLE);
    unsigned int dimensionality =
        GET_MASK(fmt, NV_PGRAPH_TEXFMT0_DIMENSIONALITY);

    int tex_mode = (pgraph_reg_r(pg, NV_PGRAPH_SHADERPROG) >> (texture_idx * 5)) & 0x1F;
    if (tex_mode == 0x02) {
        assert(pgraph_is_texture_enabled(pg, texture_idx));
        // assert(state.dimensionality == 3);

        // OVERRIDE
        // dimensionality = 3;
    }

    unsigned int color_format = GET_MASK(fmt, NV_PGRAPH_TEXFMT0_COLOR);
    unsigned int levels = GET_MASK(fmt, NV_PGRAPH_TEXFMT0_MIPMAP_LEVELS);
    unsigned int log_width = GET_MASK(fmt, NV_PGRAPH_TEXFMT0_BASE_SIZE_U);
    unsigned int log_height = GET_MASK(fmt, NV_PGRAPH_TEXFMT0_BASE_SIZE_V);
    unsigned int log_depth = GET_MASK(fmt, NV_PGRAPH_TEXFMT0_BASE_SIZE_P);

    unsigned int rect_width =
        GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_TEXIMAGERECT0 + i*4),
                 NV_PGRAPH_TEXIMAGERECT0_WIDTH);
    unsigned int rect_height =
        GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_TEXIMAGERECT0 + i*4),
                 NV_PGRAPH_TEXIMAGERECT0_HEIGHT);
#if DEBUG_NV2A
    unsigned int lod_bias =
        GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIPMAP_LOD_BIAS);
#endif
    unsigned int border_source = GET_MASK(fmt,
                                          NV_PGRAPH_TEXFMT0_BORDER_SOURCE);

    NV2A_DPRINTF(" texture %d is format 0x%x, "
                    "off 0x%" HWADDR_PRIx " (r %d, %d or %d, %d, %d; %d%s),"
                    " filter %x %x, levels %d-%d %d bias %d\n",
                 i, color_format, address,
                 rect_width, rect_height,
                 1 << log_width, 1 << log_height, 1 << log_depth,
                 pitch,
                 cubemap ? "; cubemap" : "",
                 GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIN),
                 GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MAG),
                 min_mipmap_level, max_mipmap_level, levels,
                 lod_bias);

    assert(color_format < ARRAY_SIZE(kelvin_color_format_info_map));
    BasicColorFormatInfo f = kelvin_color_format_info_map[color_format];
    if (f.bytes_per_pixel == 0) {
        warn_report_once("nv2a: unimplemented texture color format 0x%x; "
                         "using A8R8G8B8", color_format);
        color_format = NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8R8G8B8;
        f = kelvin_color_format_info_map[color_format];
    }

    if (f.linear && (dimensionality != 2 || cubemap)) {
        warn_report_once("nv2a: linear texture %d has unsupported "
                         "dimensionality/cubemap; treating it as 2D", i);
        dimensionality = 2;
        cubemap = false;
    }
    if (cubemap && dimensionality != 2) {
        warn_report_once("nv2a: cubemap texture %d is not 2D; ignoring the "
                         "cubemap flag", i);
        cubemap = false;
    }

    unsigned int width, height, depth;
    if (f.linear) {
        width = rect_width;
        height = rect_height;
        depth = 1;
    } else {
        width = 1 << log_width;
        height = 1 << log_height;
        depth = 1 << log_depth;
        pitch = 0;

        levels = MIN(levels, max_mipmap_level + 1);

        /* Discard mipmap levels that would be smaller than 1x1.
         * FIXME: Is this actually needed?
         *
         * >> Level 0: 32 x 4
         *    Level 1: 16 x 2
         *    Level 2: 8 x 1
         *    Level 3: 4 x 1
         *    Level 4: 2 x 1
         *    Level 5: 1 x 1
         */
        levels = MIN(levels, MAX(log_width, log_height) + 1);
        if (levels == 0) {
            warn_report_once("nv2a: texture %d has zero mipmap levels; "
                             "using one", i);
            levels = 1;
        }

        if (dimensionality == 3) {
            /* FIXME: What about 3D mipmaps? */
            if (log_width < 2 || log_height < 2) {
                /* Base level is smaller than 4x4... */
                levels = 1;
            } else {
                levels = MIN(levels, MIN(log_width, log_height) - 1);
            }
        }
        min_mipmap_level = MIN(levels-1, min_mipmap_level);
        max_mipmap_level = MIN(levels-1, max_mipmap_level);
    }

    TextureShape shape;

    // We will hash it, so make sure any padding is zero
    memset(&shape, 0, sizeof(shape));

    shape.cubemap = cubemap;
    shape.dimensionality = dimensionality;
    shape.color_format = color_format;
    shape.levels = levels;
    shape.width = width;
    shape.height = height;
    shape.depth = depth;
    shape.min_mipmap_level = min_mipmap_level;
    shape.max_mipmap_level = max_mipmap_level;
    shape.pitch = pitch;
    shape.border = border_source != NV_PGRAPH_TEXFMT0_BORDER_SOURCE_COLOR;
    return shape;
}

bool pgraph_texture_format_needs_conversion(unsigned int color_format)
{
    return color_format == NV097_SET_TEXTURE_FORMAT_COLOR_SZ_I8_A8R8G8B8 ||
           color_format ==
               NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_CR8YB8CB8YA8 ||
           color_format ==
               NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_YB8CR8YA8CB8 ||
           color_format == NV097_SET_TEXTURE_FORMAT_COLOR_SZ_R6G5B5;
}

size_t pgraph_texture_converted_size(const TextureShape s,
                                     unsigned int width,
                                     unsigned int height,
                                     unsigned int depth)
{
    if (!pgraph_texture_format_needs_conversion(s.color_format)) {
        return 0;
    }
    return (size_t)width * height * depth * 4;
}

uint8_t *pgraph_texture_scratch_reserve(TextureScratch *scratch, size_t size)
{
    if (size > scratch->capacity) {
        size_t new_capacity = MAX(size, (size_t)64 * 1024);
        if (scratch->capacity > 0) {
            new_capacity = MAX(new_capacity,
                               scratch->capacity + scratch->capacity / 2);
        }
        scratch->data = g_realloc(scratch->data, new_capacity);
        scratch->capacity = new_capacity;
    }
    return scratch->data;
}

void pgraph_texture_scratch_destroy(TextureScratch *scratch)
{
    g_free(scratch->data);
    scratch->data = NULL;
    scratch->capacity = 0;
}

static void surface_scale_expand_row_scalar(uint8_t *out, const uint8_t *in,
                                            unsigned int width,
                                            unsigned int bytes_per_pixel,
                                            unsigned int factor)
{
    switch (bytes_per_pixel) {
    case 4:
        for (unsigned int x = 0; x < width; x++) {
            uint32_t pixel;
            memcpy(&pixel, in, sizeof(pixel));
            in += sizeof(pixel);
            for (unsigned int i = 0; i < factor; i++) {
                memcpy(out, &pixel, sizeof(pixel));
                out += sizeof(pixel);
            }
        }
        break;
    case 2:
        for (unsigned int x = 0; x < width; x++) {
            uint16_t pixel;
            memcpy(&pixel, in, sizeof(pixel));
            in += sizeof(pixel);
            for (unsigned int i = 0; i < factor; i++) {
                memcpy(out, &pixel, sizeof(pixel));
                out += sizeof(pixel);
            }
        }
        break;
    case 1:
        for (unsigned int x = 0; x < width; x++) {
            uint8_t pixel = *in++;
            memset(out, pixel, factor);
            out += factor;
        }
        break;
    default:
        for (unsigned int x = 0; x < width; x++) {
            for (unsigned int i = 0; i < factor; i++) {
                memcpy(out, in, bytes_per_pixel);
                out += bytes_per_pixel;
            }
            in += bytes_per_pixel;
        }
        break;
    }
}

void pgraph_surface_scale_expand_row(uint8_t *out, const uint8_t *in,
                                     unsigned int width,
                                     unsigned int bytes_per_pixel,
                                     unsigned int factor)
{
    assert(factor >= 1);
    if (factor == 1) {
        memcpy(out, in, (size_t)width * bytes_per_pixel);
        return;
    }

#ifdef PGRAPH_SURFACE_SCALE_SSE2
    unsigned int x = 0;

    if (bytes_per_pixel == 4 && factor == 2) {
        for (; x + 4 <= width; x += 4) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi32(v, v));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi32(v, v));
            in += 16;
            out += 32;
        }
    } else if (bytes_per_pixel == 4 && factor == 4) {
        for (; x + 4 <= width; x += 4) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i lo = _mm_unpacklo_epi32(v, v);
            __m128i hi = _mm_unpackhi_epi32(v, v);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi32(lo, lo));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi32(lo, lo));
            _mm_storeu_si128((__m128i *)(void *)(out + 32),
                             _mm_unpacklo_epi32(hi, hi));
            _mm_storeu_si128((__m128i *)(void *)(out + 48),
                             _mm_unpackhi_epi32(hi, hi));
            in += 16;
            out += 64;
        }
    } else if (bytes_per_pixel == 4 && factor == 8) {
        for (; x + 4 <= width; x += 4) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i lo = _mm_unpacklo_epi32(v, v);
            __m128i hi = _mm_unpackhi_epi32(v, v);
            __m128i q0 = _mm_unpacklo_epi32(lo, lo);
            __m128i q1 = _mm_unpackhi_epi32(lo, lo);
            __m128i q2 = _mm_unpacklo_epi32(hi, hi);
            __m128i q3 = _mm_unpackhi_epi32(hi, hi);
            _mm_storeu_si128((__m128i *)(void *)out, q0);
            _mm_storeu_si128((__m128i *)(void *)(out + 16), q0);
            _mm_storeu_si128((__m128i *)(void *)(out + 32), q1);
            _mm_storeu_si128((__m128i *)(void *)(out + 48), q1);
            _mm_storeu_si128((__m128i *)(void *)(out + 64), q2);
            _mm_storeu_si128((__m128i *)(void *)(out + 80), q2);
            _mm_storeu_si128((__m128i *)(void *)(out + 96), q3);
            _mm_storeu_si128((__m128i *)(void *)(out + 112), q3);
            in += 16;
            out += 128;
        }
    } else if (bytes_per_pixel == 2 && factor == 2) {
        for (; x + 8 <= width; x += 8) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi16(v, v));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi16(v, v));
            in += 16;
            out += 32;
        }
    } else if (bytes_per_pixel == 2 && factor == 4) {
        for (; x + 8 <= width; x += 8) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i lo = _mm_unpacklo_epi16(v, v);
            __m128i hi = _mm_unpackhi_epi16(v, v);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi16(lo, lo));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi16(lo, lo));
            _mm_storeu_si128((__m128i *)(void *)(out + 32),
                             _mm_unpacklo_epi16(hi, hi));
            _mm_storeu_si128((__m128i *)(void *)(out + 48),
                             _mm_unpackhi_epi16(hi, hi));
            in += 16;
            out += 64;
        }
    } else if (bytes_per_pixel == 2 && factor == 8) {
        for (; x + 8 <= width; x += 8) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i lo = _mm_unpacklo_epi16(v, v);
            __m128i hi = _mm_unpackhi_epi16(v, v);
            __m128i q0 = _mm_unpacklo_epi16(lo, lo);
            __m128i q1 = _mm_unpackhi_epi16(lo, lo);
            __m128i q2 = _mm_unpacklo_epi16(hi, hi);
            __m128i q3 = _mm_unpackhi_epi16(hi, hi);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi16(q0, q0));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi16(q0, q0));
            _mm_storeu_si128((__m128i *)(void *)(out + 32),
                             _mm_unpacklo_epi16(q1, q1));
            _mm_storeu_si128((__m128i *)(void *)(out + 48),
                             _mm_unpackhi_epi16(q1, q1));
            _mm_storeu_si128((__m128i *)(void *)(out + 64),
                             _mm_unpacklo_epi16(q2, q2));
            _mm_storeu_si128((__m128i *)(void *)(out + 80),
                             _mm_unpackhi_epi16(q2, q2));
            _mm_storeu_si128((__m128i *)(void *)(out + 96),
                             _mm_unpacklo_epi16(q3, q3));
            _mm_storeu_si128((__m128i *)(void *)(out + 112),
                             _mm_unpackhi_epi16(q3, q3));
            in += 16;
            out += 128;
        }
    } else if (bytes_per_pixel == 1 && factor == 2) {
        for (; x + 16 <= width; x += 16) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi8(v, v));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi8(v, v));
            in += 16;
            out += 32;
        }
    } else if (bytes_per_pixel == 1 && factor == 4) {
        for (; x + 16 <= width; x += 16) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i lo = _mm_unpacklo_epi8(v, v);
            __m128i hi = _mm_unpackhi_epi8(v, v);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi8(lo, lo));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi8(lo, lo));
            _mm_storeu_si128((__m128i *)(void *)(out + 32),
                             _mm_unpacklo_epi8(hi, hi));
            _mm_storeu_si128((__m128i *)(void *)(out + 48),
                             _mm_unpackhi_epi8(hi, hi));
            in += 16;
            out += 64;
        }
    } else if (bytes_per_pixel == 1 && factor == 8) {
        for (; x + 16 <= width; x += 16) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i lo = _mm_unpacklo_epi8(v, v);
            __m128i hi = _mm_unpackhi_epi8(v, v);
            __m128i q0 = _mm_unpacklo_epi8(lo, lo);
            __m128i q1 = _mm_unpackhi_epi8(lo, lo);
            __m128i q2 = _mm_unpacklo_epi8(hi, hi);
            __m128i q3 = _mm_unpackhi_epi8(hi, hi);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi32(q0, q0));
            _mm_storeu_si128((__m128i *)(void *)(out + 16),
                             _mm_unpackhi_epi32(q0, q0));
            _mm_storeu_si128((__m128i *)(void *)(out + 32),
                             _mm_unpacklo_epi32(q1, q1));
            _mm_storeu_si128((__m128i *)(void *)(out + 48),
                             _mm_unpackhi_epi32(q1, q1));
            _mm_storeu_si128((__m128i *)(void *)(out + 64),
                             _mm_unpacklo_epi32(q2, q2));
            _mm_storeu_si128((__m128i *)(void *)(out + 80),
                             _mm_unpackhi_epi32(q2, q2));
            _mm_storeu_si128((__m128i *)(void *)(out + 96),
                             _mm_unpacklo_epi32(q3, q3));
            _mm_storeu_si128((__m128i *)(void *)(out + 112),
                             _mm_unpackhi_epi32(q3, q3));
            in += 16;
            out += 128;
        }
    } else {
        surface_scale_expand_row_scalar(out, in, width, bytes_per_pixel,
                                        factor);
        return;
    }

    if (x < width) {
        surface_scale_expand_row_scalar(out, in, width - x,
                                        bytes_per_pixel, factor);
    }
#else
    surface_scale_expand_row_scalar(out, in, width, bytes_per_pixel, factor);
#endif
}

static void surface_scale_shrink_row_scalar(uint8_t *out, const uint8_t *in,
                                            unsigned int width,
                                            unsigned int bytes_per_pixel,
                                            unsigned int factor)
{
    switch (bytes_per_pixel) {
    case 4:
        for (unsigned int x = 0; x < width; x++) {
            uint32_t pixel;
            memcpy(&pixel, in, sizeof(pixel));
            memcpy(out, &pixel, sizeof(pixel));
            in += 4 * factor;
            out += sizeof(pixel);
        }
        break;
    case 2:
        for (unsigned int x = 0; x < width; x++) {
            uint16_t pixel;
            memcpy(&pixel, in, sizeof(pixel));
            memcpy(out, &pixel, sizeof(pixel));
            in += 2 * factor;
            out += sizeof(pixel);
        }
        break;
    default:
        for (unsigned int x = 0; x < width; x++) {
            memcpy(out, in, bytes_per_pixel);
            in += bytes_per_pixel * factor;
            out += bytes_per_pixel;
        }
        break;
    }
}

void pgraph_surface_scale_shrink_row(uint8_t *out, const uint8_t *in,
                                     unsigned int width,
                                     unsigned int bytes_per_pixel,
                                     unsigned int factor)
{
    assert(factor >= 1);
    if (factor == 1) {
        memcpy(out, in, (size_t)width * bytes_per_pixel);
        return;
    }

#ifdef PGRAPH_SURFACE_SCALE_SSE2
    unsigned int x = 0;

    if (bytes_per_pixel == 4 && factor == 2) {
        for (; x + 4 <= width; x += 4) {
            __m128i v0 = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i v1 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 16));
            __m128i a = _mm_shuffle_epi32(v0, _MM_SHUFFLE(2, 0, 2, 0));
            __m128i b = _mm_shuffle_epi32(v1, _MM_SHUFFLE(2, 0, 2, 0));
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi64(a, b));
            in += 32;
            out += 16;
        }
    } else if (bytes_per_pixel == 4 && factor == 4) {
        for (; x + 4 <= width; x += 4) {
            __m128i v0 = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i v1 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 16));
            __m128i v2 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 32));
            __m128i v3 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 48));
            __m128i a = _mm_unpacklo_epi32(v0, v1);
            __m128i b = _mm_unpacklo_epi32(v2, v3);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi64(a, b));
            in += 64;
            out += 16;
        }
    } else if (bytes_per_pixel == 4 && factor == 8) {
        for (; x + 4 <= width; x += 4) {
            __m128i v0 = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i v2 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 32));
            __m128i v4 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 64));
            __m128i v6 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 96));
            __m128i a = _mm_unpacklo_epi32(v0, v2);
            __m128i b = _mm_unpacklo_epi32(v4, v6);
            _mm_storeu_si128((__m128i *)(void *)out,
                             _mm_unpacklo_epi64(a, b));
            in += 128;
            out += 16;
        }
    } else if (bytes_per_pixel == 2 && factor == 2) {
        for (; x + 4 <= width; x += 4) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            v = _mm_shufflelo_epi16(v, _MM_SHUFFLE(2, 0, 2, 0));
            v = _mm_shufflehi_epi16(v, _MM_SHUFFLE(2, 0, 2, 0));
            v = _mm_shuffle_epi32(v, _MM_SHUFFLE(2, 0, 2, 0));
            _mm_storel_epi64((__m128i *)(void *)out, v);
            in += 16;
            out += 8;
        }
    } else if (bytes_per_pixel == 2 && factor == 4) {
        for (; x + 4 <= width; x += 4) {
            __m128i v0 = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i v1 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 16));
            __m128i a = _mm_shuffle_epi32(v0, _MM_SHUFFLE(2, 0, 2, 0));
            __m128i b = _mm_shuffle_epi32(v1, _MM_SHUFFLE(2, 0, 2, 0));
            __m128i t = _mm_unpacklo_epi64(a, b);
            t = _mm_shufflelo_epi16(t, _MM_SHUFFLE(2, 0, 2, 0));
            t = _mm_shufflehi_epi16(t, _MM_SHUFFLE(2, 0, 2, 0));
            t = _mm_shuffle_epi32(t, _MM_SHUFFLE(2, 0, 2, 0));
            _mm_storel_epi64((__m128i *)(void *)out, t);
            in += 32;
            out += 8;
        }
    } else if (bytes_per_pixel == 2 && factor == 8) {
        for (; x + 4 <= width; x += 4) {
            __m128i v0 = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i v1 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 16));
            __m128i v2 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 32));
            __m128i v3 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 48));
            __m128i a = _mm_unpacklo_epi16(v0, v1);
            __m128i b = _mm_unpacklo_epi16(v2, v3);
            __m128i t = _mm_unpacklo_epi32(a, b);
            _mm_storel_epi64((__m128i *)(void *)out, t);
            in += 64;
            out += 8;
        }
    } else if (bytes_per_pixel == 1 && factor == 2) {
        for (; x + 8 <= width; x += 8) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            v = _mm_and_si128(v, _mm_set1_epi16(0x00FF));
            v = _mm_packus_epi16(v, _mm_setzero_si128());
            _mm_storel_epi64((__m128i *)(void *)out, v);
            in += 16;
            out += 8;
        }
    } else if (bytes_per_pixel == 1 && factor == 4) {
        for (; x + 4 <= width; x += 4) {
            __m128i v = _mm_loadu_si128((const __m128i *)(const void *)in);
            v = _mm_and_si128(v, _mm_set1_epi32(0x000000FF));
            v = _mm_packs_epi32(v, _mm_setzero_si128());
            v = _mm_packus_epi16(v, _mm_setzero_si128());
            uint32_t packed = (uint32_t)_mm_cvtsi128_si32(v);
            memcpy(out, &packed, sizeof(packed));
            in += 16;
            out += 4;
        }
    } else if (bytes_per_pixel == 1 && factor == 8) {
        for (; x + 4 <= width; x += 4) {
            __m128i v0 = _mm_loadu_si128((const __m128i *)(const void *)in);
            __m128i v1 =
                _mm_loadu_si128((const __m128i *)(const void *)(in + 16));
            __m128i a = _mm_and_si128(v0, _mm_set1_epi32(0x000000FF));
            __m128i b = _mm_and_si128(v1, _mm_set1_epi32(0x000000FF));
            a = _mm_shuffle_epi32(a, _MM_SHUFFLE(2, 0, 2, 0));
            b = _mm_shuffle_epi32(b, _MM_SHUFFLE(2, 0, 2, 0));
            __m128i v = _mm_unpacklo_epi64(a, b);
            v = _mm_packs_epi32(v, _mm_setzero_si128());
            v = _mm_packus_epi16(v, _mm_setzero_si128());
            uint32_t packed = (uint32_t)_mm_cvtsi128_si32(v);
            memcpy(out, &packed, sizeof(packed));
            in += 32;
            out += 4;
        }
    } else {
        surface_scale_shrink_row_scalar(out, in, width, bytes_per_pixel,
                                        factor);
        return;
    }

    if (x < width) {
        surface_scale_shrink_row_scalar(out, in, width - x, bytes_per_pixel,
                                        factor);
    }
#else
    surface_scale_shrink_row_scalar(out, in, width, bytes_per_pixel, factor);
#endif
}

uint8_t *pgraph_convert_texture_data_into(
    const TextureShape s, const uint8_t *data, const uint8_t *palette_data,
    unsigned int width, unsigned int height, unsigned int depth,
    unsigned int row_pitch, unsigned int slice_pitch, uint8_t *dst,
    size_t *converted_size)
{
    if (!pgraph_texture_format_needs_conversion(s.color_format)) {
        return NULL;
    }
    assert(dst != NULL);

    size_t size = pgraph_texture_converted_size(s, width, height, depth);

    if (s.color_format == NV097_SET_TEXTURE_FORMAT_COLOR_SZ_I8_A8R8G8B8) {
        uint32_t *dst32 = (uint32_t *)dst;
        for (unsigned int z = 0; z < depth; z++) {
            const uint8_t *src = data + (size_t)z * slice_pitch;
            for (unsigned int y = 0; y < height; y++) {
                const uint8_t *src_row = src + (size_t)y * row_pitch;
                for (unsigned int x = 0; x < width; x++) {
                    uint8_t index = src_row[x];
                    *dst32++ = *(const uint32_t *)(palette_data + index * 4);
                }
            }
        }
    } else if (s.color_format ==
                   NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_CR8YB8CB8YA8 ||
               s.color_format ==
                   NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_YB8CR8YA8CB8) {
        // TODO: Investigate whether a non-1 depth is possible.
        // Generally the hardware asserts when attempting to use volumetric
        // textures in linear formats.
        assert(depth == 1); /* FIXME */
        // FIXME: only valid if control0 register allows for colorspace
        // conversion
        bool is_yuy2 =
            s.color_format ==
            NV097_SET_TEXTURE_FORMAT_COLOR_LC_IMAGE_CR8YB8CB8YA8;
        for (unsigned int y = 0; y < height; y++) {
            const uint8_t *line = data + (size_t)y * row_pitch;
            uint8_t *pixel = dst + (size_t)y * width * 4;
            unsigned int x = 0;
            for (; x + 1 < width; x += 2) {
                const uint8_t *pair = line + x * 2;
                int c0, c1, d, e;
                if (is_yuy2) {
                    c0 = (int)pair[0] - 16;
                    d = (int)pair[1] - 128;
                    c1 = (int)pair[2] - 16;
                    e = (int)pair[3] - 128;
                } else {
                    d = (int)pair[0] - 128;
                    c0 = (int)pair[1] - 16;
                    e = (int)pair[2] - 128;
                    c1 = (int)pair[3] - 16;
                }
                int r0 = 298 * c0 + 409 * e + 128;
                int g0 = 298 * c0 - 100 * d - 208 * e + 128;
                int b0 = 298 * c0 + 516 * d + 128;
                int r1 = 298 * c1 + 409 * e + 128;
                int g1 = 298 * c1 - 100 * d - 208 * e + 128;
                int b1 = 298 * c1 + 516 * d + 128;
                pixel[0] = cliptobyte(r0 >> 8);
                pixel[1] = cliptobyte(g0 >> 8);
                pixel[2] = cliptobyte(b0 >> 8);
                pixel[3] = 255;
                pixel[4] = cliptobyte(r1 >> 8);
                pixel[5] = cliptobyte(g1 >> 8);
                pixel[6] = cliptobyte(b1 >> 8);
                pixel[7] = 255;
                pixel += 8;
            }
            if (x < width) {
                if (is_yuy2) {
                    convert_yuy2_to_rgb(line, x, &pixel[0], &pixel[1],
                                        &pixel[2]);
                } else {
                    convert_uyvy_to_rgb(line, x, &pixel[0], &pixel[1],
                                        &pixel[2]);
                }
                pixel[3] = 255;
            }
        }
    } else {
        assert(depth == 1); /* FIXME */
        for (unsigned int y = 0; y < height; y++) {
            const uint8_t *src_row = data + (size_t)y * row_pitch;
            uint8_t *dst_row = dst + (size_t)y * width * 4;
            for (unsigned int x = 0; x < width; x++) {
                uint16_t rgb655 =
                    *(const uint16_t *)(src_row + x * 2);
                uint8_t *pixel = &dst_row[x * 4];
                uint8_t r6 = (rgb655 >> 10) & 0x3F;
                uint8_t g5 = (rgb655 >> 5) & 0x1F;
                uint8_t b5 = rgb655 & 0x1F;
                pixel[0] = (r6 << 2) | (r6 >> 4);
                pixel[1] = (g5 << 3) | (g5 >> 2);
                pixel[2] = (b5 << 3) | (b5 >> 2);
                pixel[3] = 0xFF;
            }
        }
    }

    if (converted_size) {
        *converted_size = size;
    }
    return dst;
}

uint8_t *pgraph_convert_texture_data(const TextureShape s, const uint8_t *data,
                                     const uint8_t *palette_data,
                                     unsigned int width, unsigned int height,
                                     unsigned int depth, unsigned int row_pitch,
                                     unsigned int slice_pitch,
                                     size_t *converted_size)
{
    if (!pgraph_texture_format_needs_conversion(s.color_format)) {
        return NULL;
    }
    size_t size = pgraph_texture_converted_size(s, width, height, depth);
    uint8_t *converted_data = g_malloc(size);
    return pgraph_convert_texture_data_into(
        s, data, palette_data, width, height, depth, row_pitch, slice_pitch,
        converted_data, converted_size);
}
