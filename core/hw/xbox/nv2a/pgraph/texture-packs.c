/*
 * XGrid texture pack identity for the NV2A renderers.
 *
 * The texture is decoded after unswizzling into canonical RGBA8 so the hash is
 * independent of the guest packing and of the host renderer. Only 2D swizzled
 * level-0 images are eligible; cubemaps, volumes, linear textures, depth
 * textures and formats outside the shared decoder are left untouched.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "hw/xbox/nv2a/pgraph/pgraph.h"
#include "hw/xbox/nv2a/pgraph/swizzle.h"
#include "hw/xbox/nv2a/pgraph/texture.h"
#include "hw/xbox/nv2a/pgraph/texture-packs.h"

uint64_t pgraph_texture_pack_identity(const TextureShape *shape,
                                      const uint8_t *texture_data,
                                      const uint8_t *palette_data,
                                      size_t palette_length,
                                      const XGridTextureImage **override_image)
{
    if (override_image != NULL) {
        *override_image = NULL;
    }
    if (shape == NULL || texture_data == NULL || shape->dimensionality != 2 ||
        shape->cubemap || shape->border || shape->depth != 1 ||
        shape->width == 0 || shape->height == 0 || shape->width > 4096 ||
        shape->height > 4096) {
        return 0;
    }
    if (shape->color_format >= ARRAY_SIZE(kelvin_color_format_info_map)) {
        return 0;
    }
    const BasicColorFormatInfo *info =
        &kelvin_color_format_info_map[shape->color_format];
    if (info->linear || info->depth ||
        !xgrid_texture_format_supported(shape->color_format)) {
        return 0;
    }

    XGridTexturePacks *packs = xgrid_texture_packs_global();
    if (!xgrid_texture_packs_active(packs)) {
        return 0;
    }

    const size_t width = shape->width;
    const size_t height = shape->height;
    const size_t rgba_size = width * height * 4;
    uint8_t *rgba = g_try_malloc(rgba_size);
    if (rgba == NULL) {
        return 0;
    }

    bool ok = false;
    const bool compressed =
        shape->color_format == NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT1_A1R5G5B5 ||
        shape->color_format ==
            NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT23_A8R8G8B8 ||
        shape->color_format == NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT45_A8R8G8B8;
    uint8_t *unswizzled = NULL;
    if (compressed) {
        const size_t block_size =
            shape->color_format ==
                    NV097_SET_TEXTURE_FORMAT_COLOR_L_DXT1_A1R5G5B5 ?
                8 :
                16;
        const size_t src_size =
            ((width + 3) / 4) * ((height + 3) / 4) * block_size;
        ok = xgrid_texture_decode_rgba(
            shape->color_format, texture_data, src_size, (uint32_t)width,
            (uint32_t)height, 0, NULL, 0, rgba, rgba_size);
    } else {
        const size_t bpp = info->bytes_per_pixel;
        const size_t true_size = width * height * bpp;
        unswizzled = g_try_malloc(true_size);
        if (unswizzled != NULL) {
            unswizzle_rect(texture_data, (unsigned int)width,
                           (unsigned int)height, unswizzled,
                           (unsigned int)(width * bpp), (unsigned int)bpp);
            const uint32_t palette_entries =
                shape->color_format ==
                        NV097_SET_TEXTURE_FORMAT_COLOR_SZ_I8_A8R8G8B8 ?
                    (uint32_t)(palette_length / 4) :
                    0;
            ok = xgrid_texture_decode_rgba(
                shape->color_format, unswizzled, true_size, (uint32_t)width,
                (uint32_t)height, (uint32_t)(width * bpp), palette_data,
                palette_entries, rgba, rgba_size);
        }
    }
    g_free(unswizzled);
    if (!ok) {
        g_free(rgba);
        return 0;
    }

    const uint64_t hash =
        xgrid_texture_hash_rgba(rgba, (uint32_t)width, (uint32_t)height);
    xgrid_texture_packs_dump(packs, hash, rgba, (uint32_t)width,
                             (uint32_t)height);
    if (override_image != NULL) {
        *override_image = xgrid_texture_packs_find(packs, hash);
    }
    g_free(rgba);
    return hash;
}
