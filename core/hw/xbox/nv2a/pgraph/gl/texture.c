/*
 * Geforce NV2A PGRAPH OpenGL Renderer
 *
 * Copyright (c) 2012 espes
 * Copyright (c) 2015 Jannik Vogel
 * Copyright (c) 2018-2024 Matt Borgerson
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

#include "qemu/osdep.h"
#include "qemu/fast-hash.h"
#include "qemu/error-report.h"
#include "hw/xbox/nv2a/nv2a_int.h"
#include "hw/xbox/nv2a/pgraph/texture-bounds.h"
#include "hw/xbox/nv2a/pgraph/swizzle.h"
#include "hw/xbox/nv2a/pgraph/s3tc.h"
#include "hw/xbox/nv2a/pgraph/texture.h"
#include "hw/xbox/nv2a/pgraph/texture-packs.h"
#include "debug.h"
#include "renderer.h"
#include "xgrid-core/display/xgrid-display.h"

#define TEXTURE_HASH_CHANGE_LIMIT 2

static TextureBinding *generate_texture(
    PGRAPHGLState *r, const TextureShape s, const uint8_t *texture_data,
    const uint8_t *palette_data, const XGridTextureImage *override_image);
static void texture_binding_destroy(PGRAPHGLState *r, gpointer data);

static const GLenum pgraph_gl_texture_targets[PGRAPH_GL_TEXTURE_TARGET_COUNT] = {
    GL_TEXTURE_1D,
    GL_TEXTURE_2D,
    GL_TEXTURE_3D,
    GL_TEXTURE_CUBE_MAP,
};

static int pgraph_gl_texture_target_slot(GLenum target)
{
    for (int i = 0; i < PGRAPH_GL_TEXTURE_TARGET_COUNT; i++) {
        if (pgraph_gl_texture_targets[i] == target) {
            return i;
        }
    }
    return -1;
}

void pgraph_gl_active_texture(PGRAPHGLState *r, unsigned int unit)
{
    assert(unit < NV2A_MAX_TEXTURES);
    if (r->active_texture_unit == unit) {
        return;
    }
    glActiveTexture(GL_TEXTURE0 + unit);
    r->active_texture_unit = unit;
}

void pgraph_gl_bind_texture(PGRAPHGLState *r, GLenum target, GLuint texture)
{
    int slot = pgraph_gl_texture_target_slot(target);
    assert(slot >= 0);
    if (r->bound_textures[r->active_texture_unit][slot] == texture) {
        return;
    }
    glBindTexture(target, texture);
    r->bound_textures[r->active_texture_unit][slot] = texture;
}

void pgraph_gl_forget_texture(PGRAPHGLState *r, GLuint texture)
{
    if (texture == 0) {
        return;
    }
    for (int unit = 0; unit < NV2A_MAX_TEXTURES; unit++) {
        for (int slot = 0; slot < PGRAPH_GL_TEXTURE_TARGET_COUNT; slot++) {
            if (r->bound_textures[unit][slot] == texture) {
                r->bound_textures[unit][slot] = 0;
            }
        }
    }
}

GLuint pgraph_gl_bound_texture(const PGRAPHGLState *r, GLenum target)
{
    int slot = pgraph_gl_texture_target_slot(target);
    assert(slot >= 0);
    return r->bound_textures[r->active_texture_unit][slot];
}

struct pgraph_texture_possibly_dirty_struct {
    hwaddr addr, end;
};

static void mark_textures_possibly_dirty_visitor(Lru *lru, LruNode *node, void *opaque)
{
    struct pgraph_texture_possibly_dirty_struct *test =
        (struct pgraph_texture_possibly_dirty_struct *)opaque;

    struct TextureLruNode *tnode = container_of(node, TextureLruNode, node);
    if (tnode->binding == NULL || tnode->possibly_dirty) {
        return;
    }

    uintptr_t k_tex_addr = tnode->key.texture_vram_offset;
    uintptr_t k_tex_end = k_tex_addr + tnode->key.texture_length - 1;
    bool overlapping = !(test->addr > k_tex_end || k_tex_addr > test->end);

    if (tnode->key.palette_length > 0) {
        uintptr_t k_pal_addr = tnode->key.palette_vram_offset;
        uintptr_t k_pal_end = k_pal_addr + tnode->key.palette_length - 1;
        overlapping |= !(test->addr > k_pal_end || k_pal_addr > test->end);
    }

    tnode->possibly_dirty |= overlapping;
}

void pgraph_gl_mark_textures_possibly_dirty(NV2AState *d,
    hwaddr addr, hwaddr size)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    hwaddr end = TARGET_PAGE_ALIGN(addr + size) - 1;
    addr &= TARGET_PAGE_MASK;
    assert(end <= memory_region_size(d->vram));

    struct pgraph_texture_possibly_dirty_struct test = {
        .addr = addr,
        .end = end,
    };

    lru_visit_active(&r->texture_cache,
                     mark_textures_possibly_dirty_visitor,
                     &test);
}

static bool check_texture_dirty(NV2AState *d, hwaddr addr, hwaddr size)
{
    hwaddr end = TARGET_PAGE_ALIGN(addr + size);
    addr &= TARGET_PAGE_MASK;
    assert(end <= memory_region_size(d->vram));
    return memory_region_test_and_clear_dirty(d->vram, addr, end - addr,
                                              DIRTY_MEMORY_NV2A_TEX);
}

// Check if any of the pages spanned by the a texture are dirty.
static bool check_texture_possibly_dirty(NV2AState *d,
                                         hwaddr texture_vram_offset,
                                         unsigned int length,
                                         hwaddr palette_vram_offset,
                                         unsigned int palette_length)
{
    bool possibly_dirty = false;
    if (check_texture_dirty(d, texture_vram_offset, length)) {
        possibly_dirty = true;
        pgraph_gl_mark_textures_possibly_dirty(d, texture_vram_offset, length);
    }
    if (palette_length && check_texture_dirty(d, palette_vram_offset,
                                                     palette_length)) {
        possibly_dirty = true;
        pgraph_gl_mark_textures_possibly_dirty(d, palette_vram_offset,
                                            palette_length);
    }
    return possibly_dirty;
}

static unsigned int remap_texture_min_filter(const BasicColorFormatInfo *f,
                                             unsigned int min_filter)
{
    if (f->linear) {
        /* somtimes games try to set mipmap min filters on linear textures.
             * this could indicate a bug... */
        switch (min_filter) {
        case NV_PGRAPH_TEXFILTER0_MIN_BOX_NEARESTLOD:
        case NV_PGRAPH_TEXFILTER0_MIN_BOX_TENT_LOD:
            return NV_PGRAPH_TEXFILTER0_MIN_BOX_LOD0;
        case NV_PGRAPH_TEXFILTER0_MIN_TENT_NEARESTLOD:
        case NV_PGRAPH_TEXFILTER0_MIN_TENT_TENT_LOD:
            return NV_PGRAPH_TEXFILTER0_MIN_TENT_LOD0;
        default:
            break;
        }
    }
    return min_filter;
}

static uint32_t host_effective_anisotropy(PGRAPHGLState *r,
                                          unsigned int color_format,
                                          unsigned int filter,
                                          uint32_t guest_max)
{
    uint32_t forced = (uint32_t)xgrid_present_anisotropy();
    static GLfloat max_supported;

    if (!r->supported_extensions.texture_filter_anisotropic || forced <= 1) {
        return guest_max;
    }

    const BasicColorFormatInfo *f = &kelvin_color_format_info_map[color_format];
    unsigned int min_filter = remap_texture_min_filter(
        f, GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIN));
    GLenum gl_min = pgraph_texture_min_filter_gl_map[min_filter];
    if (gl_min != GL_LINEAR_MIPMAP_NEAREST &&
        gl_min != GL_LINEAR_MIPMAP_LINEAR) {
        return guest_max;
    }

    if (max_supported <= 0.0f) {
        max_supported = 1.0f;
        glGetFloatv(GL_MAX_TEXTURE_MAX_ANISOTROPY_EXT, &max_supported);
        if (max_supported < 1.0f) {
            max_supported = 1.0f;
        }
    }
    if (forced > (uint32_t)max_supported) {
        forced = (uint32_t)max_supported;
    }
    return MAX(guest_max, forced);
}

static bool texture_parameters_match(PGRAPHGLState *r,
                                     const TextureBinding *binding,
                                     unsigned int color_format,
                                     unsigned int dimensionality,
                                     unsigned int filter,
                                     unsigned int address,
                                     bool is_bordered,
                                     uint32_t border_color,
                                     uint32_t max_anisotropy)
{
    const BasicColorFormatInfo *f = &kelvin_color_format_info_map[color_format];
    unsigned int min_filter = remap_texture_min_filter(
        f, GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIN));
    unsigned int mag_filter = GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MAG);
    unsigned int lod_bias =
        GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIPMAP_LOD_BIAS);
    unsigned int addru = GET_MASK(address, NV_PGRAPH_TEXADDRESS0_ADDRU);
    unsigned int addrv = GET_MASK(address, NV_PGRAPH_TEXADDRESS0_ADDRV);
    unsigned int addrp = GET_MASK(address, NV_PGRAPH_TEXADDRESS0_ADDRP);

    if (min_filter != binding->min_filter ||
        mag_filter != binding->mag_filter ||
        lod_bias != binding->lod_bias ||
        addru != binding->addru) {
        return false;
    }
    if (dimensionality > 1 && addrv != binding->addrv) {
        return false;
    }
    if (dimensionality > 2 && addrp != binding->addrp) {
        return false;
    }
    if (r->supported_extensions.texture_filter_anisotropic &&
        binding->max_anisotropy != max_anisotropy) {
        return false;
    }

    bool needs_border_color =
        addru == NV_PGRAPH_TEXADDRESS0_ADDRU_BORDER;
    if (dimensionality > 1) {
        needs_border_color = needs_border_color ||
            addrv == NV_PGRAPH_TEXADDRESS0_ADDRU_BORDER;
    }
    if (dimensionality > 2) {
        needs_border_color = needs_border_color ||
            addrp == NV_PGRAPH_TEXADDRESS0_ADDRU_BORDER;
    }

    if (!is_bordered && needs_border_color &&
        (!binding->border_color_set || binding->border_color != border_color)) {
        return false;
    }

    return true;
}

static void apply_texture_parameters(PGRAPHGLState *r,
                                     TextureBinding *binding,
                                     unsigned int color_format,
                                     unsigned int dimensionality,
                                     unsigned int filter,
                                     unsigned int address,
                                     bool is_bordered,
                                     uint32_t border_color,
                                     uint32_t max_anisotropy)
{
    const BasicColorFormatInfo *f = &kelvin_color_format_info_map[color_format];
    unsigned int min_filter = remap_texture_min_filter(
        f, GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIN));
    unsigned int mag_filter = GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MAG);
    unsigned int lod_bias =
        GET_MASK(filter, NV_PGRAPH_TEXFILTER0_MIPMAP_LOD_BIAS);
    unsigned int addru = GET_MASK(address, NV_PGRAPH_TEXADDRESS0_ADDRU);
    unsigned int addrv = GET_MASK(address, NV_PGRAPH_TEXADDRESS0_ADDRV);
    unsigned int addrp = GET_MASK(address, NV_PGRAPH_TEXADDRESS0_ADDRP);

    if (min_filter != binding->min_filter) {
        glTexParameteri(binding->gl_target, GL_TEXTURE_MIN_FILTER,
                        pgraph_texture_min_filter_gl_map[min_filter]);
        binding->min_filter = min_filter;
    }
    if (mag_filter != binding->mag_filter) {
        glTexParameteri(binding->gl_target, GL_TEXTURE_MAG_FILTER,
                        pgraph_texture_mag_filter_gl_map[mag_filter]);
        binding->mag_filter = mag_filter;
    }
    if (lod_bias != binding->lod_bias) {
        binding->lod_bias = lod_bias;
        glTexParameterf(binding->gl_target, GL_TEXTURE_LOD_BIAS,
                        pgraph_convert_lod_bias_to_float(lod_bias));
    }

    /* Texture wrapping */
    assert(addru < ARRAY_SIZE(pgraph_texture_addr_gl_map));
    if (addru != binding->addru) {
        glTexParameteri(binding->gl_target, GL_TEXTURE_WRAP_S,
                        pgraph_texture_addr_gl_map[addru]);
        binding->addru = addru;
    }
    bool needs_border_color = binding->addru == NV_PGRAPH_TEXADDRESS0_ADDRU_BORDER;
    if (dimensionality > 1) {
        if (addrv != binding->addrv) {
            assert(addrv < ARRAY_SIZE(pgraph_texture_addr_gl_map));
            glTexParameteri(binding->gl_target, GL_TEXTURE_WRAP_T,
                            pgraph_texture_addr_gl_map[addrv]);
            binding->addrv = addrv;
        }
        needs_border_color = needs_border_color || binding->addrv == NV_PGRAPH_TEXADDRESS0_ADDRU_BORDER;
    }
    if (dimensionality > 2) {
        if (addrp != binding->addrp) {
            assert(addrp < ARRAY_SIZE(pgraph_texture_addr_gl_map));
            glTexParameteri(binding->gl_target, GL_TEXTURE_WRAP_R,
                            pgraph_texture_addr_gl_map[addrp]);
            binding->addrp = addrp;
        }
        needs_border_color = needs_border_color || binding->addrp == NV_PGRAPH_TEXADDRESS0_ADDRU_BORDER;
    }

    if (r->supported_extensions.texture_filter_anisotropic &&
        binding->max_anisotropy != max_anisotropy) {
        glTexParameterf(binding->gl_target, GL_TEXTURE_MAX_ANISOTROPY_EXT,
                        max_anisotropy);
        binding->max_anisotropy = max_anisotropy;
    }

    if (!is_bordered && needs_border_color) {
        if (!binding->border_color_set || binding->border_color != border_color) {
            /* FIXME: Color channels might be wrong order */
            GLfloat gl_border_color[4];
            pgraph_texture_border_color_to_rgba_float(color_format,
                                                      border_color,
                                                      gl_border_color);
            glTexParameterfv(binding->gl_target, GL_TEXTURE_BORDER_COLOR,
                             gl_border_color);

            binding->border_color_set = true;
            binding->border_color = border_color;
        }
    }
}

static void ensure_texture_state(PGRAPHGLState *r, unsigned int unit,
                                 TextureBinding *binding,
                                 unsigned int color_format,
                                 unsigned int dimensionality,
                                 unsigned int filter,
                                 unsigned int address,
                                 bool is_bordered,
                                 uint32_t border_color,
                                 uint32_t max_anisotropy)
{
    int slot = pgraph_gl_texture_target_slot(binding->gl_target);
    assert(slot >= 0);
    bool bound =
        r->bound_textures[unit][slot] == binding->gl_texture;
    bool params_match = texture_parameters_match(
        r, binding, color_format, dimensionality, filter, address,
        is_bordered, border_color, max_anisotropy);

    if (bound && params_match) {
        return;
    }

    pgraph_gl_active_texture(r, unit);
    if (!bound) {
        pgraph_gl_bind_texture(r, binding->gl_target, binding->gl_texture);
    }
    if (!params_match) {
        apply_texture_parameters(r, binding, color_format, dimensionality,
                                 filter, address, is_bordered, border_color,
                                 max_anisotropy);
    }
}

static void bind_null_texture(PGRAPHGLState *r, unsigned int unit)
{
    bool any_bound = false;
    for (int slot = 0; slot < PGRAPH_GL_TEXTURE_TARGET_COUNT; slot++) {
        if (r->bound_textures[unit][slot] != 0) {
            any_bound = true;
            break;
        }
    }
    if (!any_bound) {
        return;
    }
    pgraph_gl_active_texture(r, unit);
    for (int slot = 0; slot < PGRAPH_GL_TEXTURE_TARGET_COUNT; slot++) {
        if (r->bound_textures[unit][slot] != 0) {
            pgraph_gl_bind_texture(r, pgraph_gl_texture_targets[slot], 0);
        }
    }
}

void pgraph_gl_bind_textures(NV2AState *d)
{
    int i;
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    NV2A_GL_DGROUP_BEGIN("%s", __func__);

    for (i=0; i<NV2A_MAX_TEXTURES; i++) {
        /*
         * Only stages the generated pixel shader actually samples need a
         * binding. An enabled texture on a NONE/PASSTHRU stage has no sampler
         * and would otherwise pay for an upload and bind every draw.
         */
        bool enabled = pgraph_is_texture_enabled(pg, i) &&
                       pgraph_is_texture_stage_active(pg, i);

        if (!enabled) {
            bind_null_texture(r, i);
            continue;
        }

        uint32_t filter = pgraph_reg_r(pg, NV_PGRAPH_TEXFILTER0 + i*4);
        uint32_t address = pgraph_reg_r(pg, NV_PGRAPH_TEXADDRESS0 + i*4);
        uint32_t border_color = pgraph_reg_r(pg, NV_PGRAPH_BORDERCOLOR0 + i*4);
        uint32_t guest_max_anisotropy =
            1 << (GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_TEXCTL0_0 + i*4),
                           NV_PGRAPH_TEXCTL0_0_MAX_ANISOTROPY));

        /* Check for unsupported features */
        if (filter & NV_PGRAPH_TEXFILTER0_ASIGNED) NV2A_UNIMPLEMENTED("NV_PGRAPH_TEXFILTER0_ASIGNED");
        if (filter & NV_PGRAPH_TEXFILTER0_RSIGNED) NV2A_UNIMPLEMENTED("NV_PGRAPH_TEXFILTER0_RSIGNED");
        if (filter & NV_PGRAPH_TEXFILTER0_GSIGNED) NV2A_UNIMPLEMENTED("NV_PGRAPH_TEXFILTER0_GSIGNED");
        if (filter & NV_PGRAPH_TEXFILTER0_BSIGNED) NV2A_UNIMPLEMENTED("NV_PGRAPH_TEXFILTER0_BSIGNED");

        TextureShape state = pgraph_get_texture_shape(pg, i);
        uint32_t max_anisotropy = host_effective_anisotropy(
            r, state.color_format, filter, guest_max_anisotropy);
        BasicColorFormatInfo format = kelvin_color_format_info_map[state.color_format];
        hwaddr texture_vram_offset, palette_vram_offset = 0;
        size_t length, palette_length = 0;

        length = pgraph_get_texture_length(pg, &state);
        texture_vram_offset = pgraph_get_texture_phys_addr(pg, i);
        bool is_indexed = (state.color_format ==
                NV097_SET_TEXTURE_FORMAT_COLOR_SZ_I8_A8R8G8B8);
        if (is_indexed) {
            palette_vram_offset =
                pgraph_get_texture_palette_phys_addr_length(pg, i,
                                                            &palette_length);
        }

        const uint64_t vram_size = memory_region_size(d->vram);
        bool linear_pitch_invalid =
            format.linear &&
            !pgraph_texture_linear_pitch_valid(state.pitch, state.width,
                                               format.bytes_per_pixel);
        bool texture_out_of_range =
            linear_pitch_invalid ||
            !pgraph_texture_range_fits(vram_size, texture_vram_offset, length);
        bool palette_out_of_range =
            is_indexed &&
            !pgraph_texture_range_fits(vram_size, palette_vram_offset,
                                       palette_length);
        if (texture_out_of_range || palette_out_of_range) {
            /*
             * The guest can program a descriptor that runs past top of
             * memory. The hardware silently returns data beyond ToM, but the
             * emulator must not read outside its VRAM allocation. Skip the
             * texture and leave the sampler unbound for this draw.
             */
            warn_report_once("nv2a: skipping invalid or out-of-range "
                             "texture %d "
                             "(offset 0x%" PRIx64 ", length %zu, "
                             "palette 0x%" PRIx64 "/%zu, VRAM %" PRIu64 ")",
                             i, (uint64_t)texture_vram_offset,
                             length, (uint64_t)palette_vram_offset,
                             palette_length, (uint64_t)vram_size);
            bind_null_texture(r, i);
            if (r->texture_binding[i]) {
                texture_binding_destroy(r, r->texture_binding[i]);
                r->texture_binding[i] = NULL;
            }
            pg->texture_dirty[i] = false;
            continue;
        }

        bool possibly_dirty = false;
        bool possibly_dirty_checked = false;

        SurfaceBinding *surface = pgraph_gl_surface_get(d, texture_vram_offset);
        bool surf_to_tex = false;
        if (surface != NULL) {
            surf_to_tex = pgraph_gl_check_surface_to_texture_compatibility(
                    surface, &state);

            if (surf_to_tex && surface->upload_pending) {
                pgraph_gl_upload_surface_data(d, surface, false);
            }
        }

        TextureBinding *tbind = r->texture_binding[i];
        if (!pg->texture_dirty[i] && tbind) {
            bool reusable = false;
            if (surf_to_tex) {
                reusable = tbind->draw_time == surface->draw_time;
            } else if (!surface && !tbind->draw_time) {
                possibly_dirty = check_texture_possibly_dirty(
                        d,
                        texture_vram_offset,
                        length,
                        palette_vram_offset,
                        is_indexed ? palette_length : 0);
                possibly_dirty_checked = true;
                reusable = !possibly_dirty;
            }

            if (reusable) {
                ensure_texture_state(r, i, r->texture_binding[i],
                                     state.color_format, state.dimensionality,
                                     filter, address, state.border,
                                     border_color, max_anisotropy);
                continue;
            }
        }

        if (!surf_to_tex) {
            // FIXME: Restructure to support rendering surfaces to cubemap faces

            // Writeback any surfaces which this texture may index
            hwaddr tex_vram_end = texture_vram_offset + length - 1;
            SurfaceBinding *surf_it;
            QTAILQ_FOREACH(surf_it, &r->surfaces, entry) {
                hwaddr surf_vram_end = surf_it->vram_addr + surf_it->size - 1;
                bool overlapping = !(surf_it->vram_addr >= tex_vram_end
                                     || texture_vram_offset >= surf_vram_end);
                if (overlapping) {
                    pgraph_gl_surface_download_if_dirty(d, surf_it);
                }
            }
        }

        TextureKey key;
        memset(&key, 0, sizeof(TextureKey));
        key.state = state;
        key.texture_vram_offset = texture_vram_offset;
        key.texture_length = length;
        if (is_indexed) {
            key.palette_vram_offset = palette_vram_offset;
            key.palette_length = palette_length;
        }

        // Search for existing texture binding in cache
        uint64_t tex_binding_hash = fast_hash((uint8_t*)&key, sizeof(key));
        LruNode *found = lru_lookup(&r->texture_cache,
                                     tex_binding_hash, &key);
        TextureLruNode *key_out = container_of(found, TextureLruNode, node);
        possibly_dirty |= (key_out->binding == NULL) || key_out->possibly_dirty;

        if (!surf_to_tex && !possibly_dirty_checked) {
            possibly_dirty |= check_texture_possibly_dirty(
                    d,
                    texture_vram_offset,
                    length,
                    palette_vram_offset,
                    is_indexed ? palette_length : 0);
        }

        // Calculate hash of texture data, if necessary.  New bindings start
        // with an unknown hash, and forced GPU-written uploads skip hashing;
        // repeated real content changes stop hashing hot streamed textures.
        void *texture_data = (char*)d->vram_ptr + texture_vram_offset;
        void *palette_data = (char*)d->vram_ptr + palette_vram_offset;

        TextureBinding *existing = key_out->binding;
        uint64_t tex_data_hash = 0;
        bool check_content_hash = false;
        if (existing && !surf_to_tex && !existing->draw_time &&
            possibly_dirty && !existing->skip_content_hash) {
            tex_data_hash = fast_hash(texture_data, length);
            if (is_indexed) {
                tex_data_hash ^= fast_hash(palette_data, palette_length);
            }
            check_content_hash = true;
        }

        bool must_destroy = false;
        uint64_t next_hash = 0;
        uint8_t next_misses = 0;
        bool next_skip = false;
        if (existing && !surf_to_tex) {
            bool needs_regen = existing->draw_time != 0;
            if (!needs_regen && possibly_dirty) {
                needs_regen = existing->skip_content_hash ||
                              !check_content_hash || existing->data_hash == 0 ||
                              existing->data_hash != tex_data_hash;
            }
            if (needs_regen) {
                next_misses = existing->content_hash_misses;
                next_skip = existing->skip_content_hash;
                if (existing->draw_time) {
                    next_misses = 0;
                    next_skip = false;
                } else if (check_content_hash) {
                    if (existing->data_hash != 0 &&
                        existing->data_hash != tex_data_hash) {
                        if (++next_misses >= TEXTURE_HASH_CHANGE_LIMIT) {
                            next_skip = true;
                        }
                    } else {
                        next_misses = 0;
                    }
                    next_hash = tex_data_hash;
                } else {
                    next_misses = 0;
                }
                must_destroy = true;
            } else if (check_content_hash) {
                existing->content_hash_misses = 0;
            }
        }

        if (must_destroy) {
            texture_binding_destroy(r, key_out->binding);
            key_out->binding = NULL;
        }

        if (key_out->binding == NULL) {
            // Must create the texture
            const XGridTextureImage *override_image = NULL;
            (void)pgraph_texture_pack_identity(
                &state, texture_data, palette_data,
                is_indexed ? palette_length : 0, &override_image);
            pgraph_gl_active_texture(r, i);
            key_out->binding = generate_texture(r, state, texture_data,
                                                palette_data, override_image);
            key_out->binding->data_hash = next_hash;
            key_out->binding->content_hash_misses = next_misses;
            key_out->binding->skip_content_hash = next_skip;
            key_out->binding->scale = 1;
        }

        key_out->possibly_dirty = false;
        TextureBinding *binding = key_out->binding;
        binding->refcnt++;

        if (surf_to_tex && binding->draw_time < surface->draw_time) {
            trace_nv2a_pgraph_surface_render_to_texture(
                surface->vram_addr, surface->width, surface->height);
            pgraph_gl_render_surface_to_texture(d, surface, binding, &state, i);
            binding->draw_time = surface->draw_time;
            binding->scale = pg->surface_scale_factor;
        }

        ensure_texture_state(r, i, binding,
                             state.color_format,
                             state.dimensionality,
                             filter,
                             address,
                             state.border,
                             border_color,
                             max_anisotropy);

        if (r->texture_binding[i]) {
            if (r->texture_binding[i]->gl_target != binding->gl_target) {
                pgraph_gl_active_texture(r, i);
                pgraph_gl_bind_texture(
                    r, r->texture_binding[i]->gl_target, 0);
            }
            texture_binding_destroy(r, r->texture_binding[i]);
        }
        r->texture_binding[i] = binding;
        pg->texture_dirty[i] = false;
    }
    NV2A_GL_DGROUP_END();
}

static enum S3TC_DECOMPRESS_FORMAT
gl_internal_format_to_s3tc_enum(GLint gl_internal_format)
{
    switch (gl_internal_format) {
    case GL_COMPRESSED_RGBA_S3TC_DXT1_EXT:
        return S3TC_DECOMPRESS_FORMAT_DXT1;
    case GL_COMPRESSED_RGBA_S3TC_DXT3_EXT:
        return S3TC_DECOMPRESS_FORMAT_DXT3;
    case GL_COMPRESSED_RGBA_S3TC_DXT5_EXT:
        return S3TC_DECOMPRESS_FORMAT_DXT5;
    default:
        g_assert_not_reached();
    }
}

static void upload_gl_texture(PGRAPHGLState *r, GLenum gl_target,
                              const TextureShape s,
                              const uint8_t *texture_data,
                              const uint8_t *palette_data)
{
    ColorFormatInfo f = kelvin_color_format_gl_map[s.color_format];
    bool needs_conversion = pgraph_texture_format_needs_conversion(s.color_format);
    nv2a_profile_inc_counter(NV2A_PROF_TEX_UPLOAD);

    unsigned int adjusted_width = s.width;
    unsigned int adjusted_height = s.height;
    unsigned int adjusted_pitch = s.pitch;
    unsigned int adjusted_depth = s.depth;
    if (!f.linear && s.border) {
        adjusted_width = MAX(16, adjusted_width * 2);
        adjusted_height = MAX(16, adjusted_height * 2);
        adjusted_pitch = adjusted_width * (s.pitch / s.width);
        adjusted_depth = MAX(16, s.depth * 2);
    }

    switch(gl_target) {
    case GL_TEXTURE_1D:
        assert(!"Invalid 1D gl target texture");
        break;
    case GL_TEXTURE_2D:
        if (f.linear) {
            /* Can't handle strides unaligned to pixels */
            assert(s.pitch % f.bytes_per_pixel == 0);

            if (needs_conversion) {
                size_t converted_size = pgraph_texture_converted_size(
                    s, adjusted_width, adjusted_height, 1);
                uint8_t *converted = pgraph_texture_scratch_reserve(
                    &r->texture_upload_scratch, converted_size);
                pgraph_convert_texture_data_into(
                    s, texture_data, palette_data, adjusted_width,
                    adjusted_height, 1, adjusted_pitch, 0, converted, NULL);
                glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
                glTexImage2D(GL_TEXTURE_2D, 0, f.gl_internal_format,
                             adjusted_width, adjusted_height, 0,
                             f.gl_format, f.gl_type, converted);
            } else {
                glPixelStorei(GL_UNPACK_ROW_LENGTH,
                              adjusted_pitch / f.bytes_per_pixel);
                glTexImage2D(GL_TEXTURE_2D, 0, f.gl_internal_format,
                             adjusted_width, adjusted_height, 0,
                             f.gl_format, f.gl_type, texture_data);
            }

            glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
            break;
        }
        /* fallthru */
    case GL_TEXTURE_CUBE_MAP_POSITIVE_X:
    case GL_TEXTURE_CUBE_MAP_NEGATIVE_X:
    case GL_TEXTURE_CUBE_MAP_POSITIVE_Y:
    case GL_TEXTURE_CUBE_MAP_NEGATIVE_Y:
    case GL_TEXTURE_CUBE_MAP_POSITIVE_Z:
    case GL_TEXTURE_CUBE_MAP_NEGATIVE_Z: {

        unsigned int width = adjusted_width, height = adjusted_height;

        int level;
        for (level = 0; level < s.levels; level++) {
            width = MAX(width, 1);
            height = MAX(height, 1);

            if (f.gl_format == 0) { /* compressed */
                 // https://docs.microsoft.com/en-us/windows/win32/direct3d10/d3d10-graphics-programming-guide-resources-block-compression#virtual-size-versus-physical-size
                unsigned int block_size =
                    f.gl_internal_format == GL_COMPRESSED_RGBA_S3TC_DXT1_EXT ?
                        8 : 16;
                unsigned int physical_width = (width + 3) & ~3,
                             physical_height = (height + 3) & ~3;
                size_t converted_size = (size_t)width * height * 4;
                uint8_t *converted = pgraph_texture_scratch_reserve(
                    &r->texture_upload_scratch, converted_size);
                s3tc_decompress_2d_into(
                    gl_internal_format_to_s3tc_enum(f.gl_internal_format),
                    texture_data, width, height, converted);
                unsigned int tex_width = width;
                unsigned int tex_height = height;

                if (s.cubemap && adjusted_width != s.width) {
                    // FIXME: Consider preserving the border.
                    // There does not seem to be a way to reference the border
                    // texels in a cubemap, so they are discarded.
                    glPixelStorei(GL_UNPACK_SKIP_PIXELS, 4);
                    glPixelStorei(GL_UNPACK_SKIP_ROWS, 4);
                    tex_width = s.width;
                    tex_height = s.height;
                    if (physical_width == width) {
                        glPixelStorei(GL_UNPACK_ROW_LENGTH, adjusted_width);
                    }
                }

                glTexImage2D(gl_target, level, GL_RGBA, tex_width, tex_height, 0,
                             GL_RGBA, GL_UNSIGNED_INT_8_8_8_8_REV, converted);
                if (s.cubemap && adjusted_width != s.width) {
                    glPixelStorei(GL_UNPACK_SKIP_PIXELS, 0);
                    glPixelStorei(GL_UNPACK_SKIP_ROWS, 0);
                    if (physical_width == width) {
                        glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
                    }
                }
                texture_data +=
                    physical_width / 4 * physical_height / 4 * block_size;
            } else {
                unsigned int pitch = width * f.bytes_per_pixel;
                size_t unswizzled_size = (size_t)height * pitch;
                uint8_t *pixel_data;
                if (needs_conversion) {
                    size_t unswizzled_aligned = ROUND_UP(unswizzled_size, 4);
                    size_t converted_size = pgraph_texture_converted_size(
                        s, width, height, 1);
                    uint8_t *scratch = pgraph_texture_scratch_reserve(
                        &r->texture_upload_scratch,
                        unswizzled_aligned + converted_size);
                    uint8_t *unswizzled = scratch;
                    uint8_t *converted = scratch + unswizzled_aligned;
                    unswizzle_rect(texture_data, width, height, unswizzled,
                                   pitch, f.bytes_per_pixel);
                    pgraph_convert_texture_data_into(
                        s, unswizzled, palette_data, width, height, 1, pitch,
                        0, converted, NULL);
                    pixel_data = converted;
                } else {
                    uint8_t *unswizzled = pgraph_texture_scratch_reserve(
                        &r->texture_upload_scratch, unswizzled_size);
                    unswizzle_rect(texture_data, width, height, unswizzled,
                                   pitch, f.bytes_per_pixel);
                    pixel_data = unswizzled;
                }
                unsigned int tex_width = width;
                unsigned int tex_height = height;

                if (s.cubemap && adjusted_width != s.width) {
                    // FIXME: Consider preserving the border.
                    // There does not seem to be a way to reference the border
                    // texels in a cubemap, so they are discarded.
                    glPixelStorei(GL_UNPACK_ROW_LENGTH, adjusted_width);
                    tex_width = s.width;
                    tex_height = s.height;
                    pixel_data += 4 * f.bytes_per_pixel + 4 * pitch;
                }

                glTexImage2D(gl_target, level, f.gl_internal_format, tex_width,
                             tex_height, 0, f.gl_format, f.gl_type,
                             pixel_data);
                if (s.cubemap && s.border) {
                    glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
                }

                texture_data += width * height * f.bytes_per_pixel;
            }

            width /= 2;
            height /= 2;
        }

        break;
    }
    case GL_TEXTURE_3D: {

        unsigned int width = adjusted_width;
        unsigned int height = adjusted_height;
        unsigned int depth = adjusted_depth;

        assert(f.linear == false);

        int level;
        for (level = 0; level < s.levels; level++) {
            if (f.gl_format == 0) { /* compressed */
                width = MAX(width, 1);
                height = MAX(height, 1);
                unsigned int physical_width = (width + 3) & ~3,
                             physical_height = (height + 3) & ~3;
                depth = MAX(depth, 1);

                unsigned int block_size;
                if (f.gl_internal_format == GL_COMPRESSED_RGBA_S3TC_DXT1_EXT) {
                    block_size = 8;
                } else {
                    block_size = 16;
                }

                size_t texture_size = physical_width/4 * physical_height/4 * depth * block_size;

                size_t converted_size = (size_t)width * height * depth * 4;
                uint8_t *converted = pgraph_texture_scratch_reserve(
                    &r->texture_upload_scratch, converted_size);
                s3tc_decompress_3d_into(
                    gl_internal_format_to_s3tc_enum(f.gl_internal_format),
                    texture_data, width, height, depth, converted);

                glTexImage3D(gl_target, level,  GL_RGBA8,
                             width, height, depth, 0,
                             GL_RGBA, GL_UNSIGNED_INT_8_8_8_8_REV,
                             converted);

                texture_data += texture_size;
            } else {
                width = MAX(width, 1);
                height = MAX(height, 1);
                depth = MAX(depth, 1);

                unsigned int row_pitch = width * f.bytes_per_pixel;
                unsigned int slice_pitch = row_pitch * height;
                size_t unswizzled_size = (size_t)slice_pitch * depth;
                uint8_t *pixel_data;
                if (needs_conversion) {
                    size_t unswizzled_aligned = ROUND_UP(unswizzled_size, 4);
                    size_t converted_size = pgraph_texture_converted_size(
                        s, width, height, depth);
                    uint8_t *scratch = pgraph_texture_scratch_reserve(
                        &r->texture_upload_scratch,
                        unswizzled_aligned + converted_size);
                    uint8_t *unswizzled = scratch;
                    uint8_t *converted = scratch + unswizzled_aligned;
                    unswizzle_box(texture_data, width, height, depth,
                                  unswizzled, row_pitch, slice_pitch,
                                  f.bytes_per_pixel);
                    pgraph_convert_texture_data_into(
                        s, unswizzled, palette_data, width, height, depth,
                        row_pitch, slice_pitch, converted, NULL);
                    pixel_data = converted;
                } else {
                    uint8_t *unswizzled = pgraph_texture_scratch_reserve(
                        &r->texture_upload_scratch, unswizzled_size);
                    unswizzle_box(texture_data, width, height, depth,
                                  unswizzled, row_pitch, slice_pitch,
                                  f.bytes_per_pixel);
                    pixel_data = unswizzled;
                }

                glTexImage3D(gl_target, level, f.gl_internal_format,
                             width, height, depth, 0,
                             f.gl_format, f.gl_type, pixel_data);

                texture_data += width * height * depth * f.bytes_per_pixel;
            }

            width /= 2;
            height /= 2;
            depth /= 2;
        }
        break;
    }
    default:
        assert(!"Invalid gl target texture type");
        break;
    }
}

static TextureBinding *generate_texture(
    PGRAPHGLState *r, const TextureShape s, const uint8_t *texture_data,
    const uint8_t *palette_data, const XGridTextureImage *override_image)
{
    ColorFormatInfo f = kelvin_color_format_gl_map[s.color_format];

    /* Create a new opengl texture */
    GLuint gl_texture;
    glGenTextures(1, &gl_texture);

    GLenum gl_target = GL_TEXTURE_2D;
    if (override_image != NULL) {
        pgraph_gl_bind_texture(r, gl_target, gl_texture);
        for (uint32_t level = 0; level < override_image->levels; level++) {
            const XGridTextureLevel *layer = &override_image->level[level];
            glTexImage2D(GL_TEXTURE_2D, (GLint)level, GL_RGBA8,
                         (GLsizei)layer->width, (GLsizei)layer->height, 0,
                         GL_RGBA, GL_UNSIGNED_BYTE, layer->pixels);
        }
        glTexParameteri(gl_target, GL_TEXTURE_BASE_LEVEL, 0);
        glTexParameteri(gl_target, GL_TEXTURE_MAX_LEVEL,
                        (GLint)override_image->levels - 1);
        glTexParameteriv(gl_target, GL_TEXTURE_SWIZZLE_RGBA,
                         (const GLint[]){GL_RED, GL_GREEN, GL_BLUE,
                                         GL_ALPHA});
        TextureBinding *ret = (TextureBinding *)g_malloc0(sizeof(TextureBinding));
        ret->gl_target = gl_target;
        ret->gl_texture = gl_texture;
        ret->refcnt = 1;
        ret->min_filter = 0xFFFFFFFF;
        ret->mag_filter = 0xFFFFFFFF;
        ret->lod_bias = 0xFFFFFFFF;
        ret->addru = 0xFFFFFFFF;
        ret->addrv = 0xFFFFFFFF;
        ret->addrp = 0xFFFFFFFF;
        return ret;
    }
    if (s.cubemap) {
        assert(f.linear == false);
        assert(s.dimensionality == 2);
        gl_target = GL_TEXTURE_CUBE_MAP;
    } else {
        if (f.linear) {
            gl_target = GL_TEXTURE_2D;
            assert(s.dimensionality == 2);
        } else {
            switch(s.dimensionality) {
            case 1: gl_target = GL_TEXTURE_1D; break;
            case 2: gl_target = GL_TEXTURE_2D; break;
            case 3: gl_target = GL_TEXTURE_3D; break;
            default:
                NV2A_GL_DPRINTF(true, "Invalid texture dimensionality: %u", (unsigned)s.dimensionality);
                g_assert_not_reached();
            }
        }
    }

    pgraph_gl_bind_texture(r, gl_target, gl_texture);

    NV2A_GL_DLABEL(GL_TEXTURE, gl_texture,
                   "offset: 0x%08lx, format: 0x%02X%s, %d dimensions%s, "
                   "width: %d, height: %d, depth: %d",
                   texture_data - nv2a_current_machine()->vram_ptr,
                   s.color_format, f.linear ? "" : " (SZ)",
                   s.dimensionality, s.cubemap ? " (Cubemap)" : "",
                   s.width, s.height, s.depth);

    if (gl_target == GL_TEXTURE_CUBE_MAP) {
        unsigned int block_size;
        if (f.gl_internal_format == GL_COMPRESSED_RGBA_S3TC_DXT1_EXT) {
            block_size = 8;
        } else {
            block_size = 16;
        }

        size_t length = 0;
        unsigned int w = s.width;
        unsigned int h = s.height;
        if (!f.linear && s.border) {
            w = MAX(16, w * 2);
            h = MAX(16, h * 2);
        }

        int level;
        for (level = 0; level < s.levels; level++) {
            if (f.gl_format == 0) {
                length += w/4 * h/4 * block_size;
            } else {
                length += w * h * f.bytes_per_pixel;
            }

            w /= 2;
            h /= 2;
        }

        length = (length + NV2A_CUBEMAP_FACE_ALIGNMENT - 1) & ~(NV2A_CUBEMAP_FACE_ALIGNMENT - 1);

        upload_gl_texture(r, GL_TEXTURE_CUBE_MAP_POSITIVE_X,
                          s, texture_data + 0 * length, palette_data);
        upload_gl_texture(r, GL_TEXTURE_CUBE_MAP_NEGATIVE_X,
                          s, texture_data + 1 * length, palette_data);
        upload_gl_texture(r, GL_TEXTURE_CUBE_MAP_POSITIVE_Y,
                          s, texture_data + 2 * length, palette_data);
        upload_gl_texture(r, GL_TEXTURE_CUBE_MAP_NEGATIVE_Y,
                          s, texture_data + 3 * length, palette_data);
        upload_gl_texture(r, GL_TEXTURE_CUBE_MAP_POSITIVE_Z,
                          s, texture_data + 4 * length, palette_data);
        upload_gl_texture(r, GL_TEXTURE_CUBE_MAP_NEGATIVE_Z,
                          s, texture_data + 5 * length, palette_data);
    } else {
        upload_gl_texture(r, gl_target, s, texture_data, palette_data);
    }

    /* Linear textures don't support mipmapping */
    if (!f.linear) {
        glTexParameteri(gl_target, GL_TEXTURE_BASE_LEVEL,
            s.min_mipmap_level);
        glTexParameteri(gl_target, GL_TEXTURE_MAX_LEVEL,
            s.levels - 1);
    }

    if (f.gl_swizzle_mask[0] != 0 || f.gl_swizzle_mask[1] != 0
        || f.gl_swizzle_mask[2] != 0 || f.gl_swizzle_mask[3] != 0) {
        glTexParameteriv(gl_target, GL_TEXTURE_SWIZZLE_RGBA,
                         (const GLint *)f.gl_swizzle_mask);
    }

    TextureBinding* ret = (TextureBinding *)g_malloc(sizeof(TextureBinding));
    ret->gl_target = gl_target;
    ret->gl_texture = gl_texture;
    ret->refcnt = 1;
    ret->draw_time = 0;
    ret->data_hash = 0;
    ret->content_hash_misses = 0;
    ret->skip_content_hash = false;
    ret->min_filter = 0xFFFFFFFF;
    ret->mag_filter = 0xFFFFFFFF;
    ret->lod_bias = 0xFFFFFFFF;
    ret->addru = 0xFFFFFFFF;
    ret->addrv = 0xFFFFFFFF;
    ret->addrp = 0xFFFFFFFF;
    ret->max_anisotropy = 0;
    ret->border_color_set = false;
    return ret;
}

static void texture_binding_destroy(PGRAPHGLState *r, gpointer data)
{
    TextureBinding *binding = (TextureBinding *)data;
    assert(binding->refcnt > 0);
    binding->refcnt--;
    if (binding->refcnt == 0) {
        pgraph_gl_forget_texture(r, binding->gl_texture);
        glDeleteTextures(1, &binding->gl_texture);
        g_free(binding);
    }
}

/* functions for texture LRU cache */
static void texture_cache_entry_init(Lru *lru, LruNode *node, const void *key)
{
    TextureLruNode *tnode = container_of(node, TextureLruNode, node);
    memcpy(&tnode->key, key, sizeof(TextureKey));

    tnode->binding = NULL;
    tnode->possibly_dirty = false;
}

static void texture_cache_entry_post_evict(Lru *lru, LruNode *node)
{
    PGRAPHGLState *r = container_of(lru, PGRAPHGLState, texture_cache);
    TextureLruNode *tnode = container_of(node, TextureLruNode, node);
    if (tnode->binding) {
        texture_binding_destroy(r, tnode->binding);
        tnode->binding = NULL;
        tnode->possibly_dirty = false;
    }
}

static bool texture_cache_entry_compare(Lru *lru, LruNode *node,
                                        const void *key)
{
    TextureLruNode *tnode = container_of(node, TextureLruNode, node);
    return memcmp(&tnode->key, key, sizeof(TextureKey));
}

void pgraph_gl_init_textures(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    glActiveTexture(GL_TEXTURE0);
    r->active_texture_unit = 0;
    memset(r->bound_textures, 0, sizeof(r->bound_textures));

    /*
     * Texture rows are tightly packed, or have an explicit unpack row length
     * in pixels. The default 4-byte alignment corrupts narrow 1 BPP uploads
     * such as a 2x2 texture, so read each row at byte alignment.
     */
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);

    const size_t texture_cache_size = 512;
    lru_init(&r->texture_cache);
    r->texture_cache_entries = malloc(texture_cache_size * sizeof(TextureLruNode));
    assert(r->texture_cache_entries != NULL);
    for (int i = 0; i < texture_cache_size; i++) {
        lru_add_free(&r->texture_cache, &r->texture_cache_entries[i].node);
    }

    r->texture_cache.init_node = texture_cache_entry_init;
    r->texture_cache.compare_nodes = texture_cache_entry_compare;
    r->texture_cache.post_node_evict = texture_cache_entry_post_evict;
}

void pgraph_gl_finalize_textures(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        r->texture_binding[i] = NULL;
    }

    lru_flush(&r->texture_cache);
    free(r->texture_cache_entries);

    r->texture_cache_entries = NULL;
    pgraph_texture_scratch_destroy(&r->texture_upload_scratch);
}
