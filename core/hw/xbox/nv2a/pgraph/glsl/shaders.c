/*
 * Geforce NV2A PGRAPH GLSL Shader Generator
 *
 * Copyright (c) 2025 Matt Borgerson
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

#include "hw/xbox/nv2a/pgraph/pgraph.h"
#include "shaders.h"

ShaderState pgraph_glsl_get_shader_state(PGRAPHState *pg)
{
    pg->program_data_dirty = false; /* fixme */

    ShaderState state;

    // We will hash it, so make sure any padding is zeroed
    memset(&state, 0, sizeof(ShaderState));

    pgraph_glsl_set_vsh_state(pg, &state.vsh);
    pgraph_glsl_set_geom_state(pg, &state.geom);
    pgraph_glsl_set_psh_state(pg, &state.psh);

    return state;
}

bool pgraph_glsl_check_shader_state_dirty(PGRAPHState *pg,
                                          const ShaderState *state)
{
    if (pg->program_data_dirty) {
        return true;
    }

    unsigned int regs[] = {
        NV_PGRAPH_COMBINECTL,      NV_PGRAPH_COMBINESPECFOG0,
        NV_PGRAPH_COMBINESPECFOG1, NV_PGRAPH_CONTROL_0,
        NV_PGRAPH_CONTROL_3,       NV_PGRAPH_CSV0_C,
        NV_PGRAPH_CSV0_D,          NV_PGRAPH_CSV1_A,
        NV_PGRAPH_CSV1_B,          NV_PGRAPH_POINTSIZE,
        NV_PGRAPH_SETUPRASTER,     NV_PGRAPH_SHADERCLIPMODE,
        NV_PGRAPH_SHADERCTL,       NV_PGRAPH_SHADERPROG,
        NV_PGRAPH_SHADOWCTL,       NV_PGRAPH_ZCOMPRESSOCCLUDE,
    };
    for (int i = 0; i < ARRAY_SIZE(regs); i++) {
        if (pgraph_is_reg_dirty(pg, regs[i])) {
            return true;
        }
    }

    int num_stages = pgraph_reg_r(pg, NV_PGRAPH_COMBINECTL) & 0xFF;
    for (int i = 0; i < num_stages; i++) {
        if (pgraph_is_reg_dirty(pg, NV_PGRAPH_COMBINEALPHAI0 + i * 4) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_COMBINEALPHAO0 + i * 4) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_COMBINECOLORI0 + i * 4) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_COMBINECOLORO0 + i * 4)) {
            return true;
        }
    }

    if (pg->uniform_attrs != state->vsh.uniform_attrs ||
        pg->swizzle_attrs != state->vsh.swizzle_attrs ||
        pg->compressed_attrs != state->vsh.compressed_attrs ||
        pg->primitive_mode != state->geom.primitive_mode ||
        pg->surface_scale_factor != state->vsh.surface_scale_factor ||
        pg->surface_shape.zeta_format != state->psh.surface_zeta_format) {
        return true;
    }

    for (int i = 0; i < 4; i++) {
        if (pgraph_is_reg_dirty(pg, NV_PGRAPH_TEXCTL0_0 + i * 4) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_TEXFILTER0 + i * 4) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_TEXFMT0 + i * 4) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_TEXADDRESS0 + i * 4)) {
            return true;
        }
        if (pg->texture_matrix_enable[i] !=
            state->vsh.fixed_function.texture_matrix_enable[i]) {
            return true;
        }
    }

    return false;
}

static bool uniform_dirty_reg_range(PGRAPHState *pg, unsigned int base,
                                    unsigned int stride, unsigned int count)
{
    for (unsigned int i = 0; i < count; i++) {
        if (pgraph_is_reg_dirty(pg, base + i * stride)) {
            return true;
        }
    }
    return false;
}

uint32_t pgraph_glsl_vsh_uniform_used_mask(const int *locs)
{
    uint32_t mask = 0;
    for (int i = 0; i < VshUniform__COUNT; i++) {
        if (locs[i] != -1) {
            mask |= (1u << i);
        }
    }
    return mask;
}

uint32_t pgraph_glsl_psh_uniform_used_mask(const int *locs)
{
    uint32_t mask = 0;
    for (int i = 0; i < PshUniform__COUNT; i++) {
        if (locs[i] != -1) {
            mask |= (1u << i);
        }
    }
    return mask;
}

static bool uniform_inline_values_differ(PGRAPHState *pg,
                                         const VshState *state,
                                         const VshUniformValues *values)
{
    int idx = 0;
    for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
        if (!(state->uniform_attrs & (1u << i))) {
            continue;
        }
        if (memcmp(pg->vertex_attributes[i].inline_value,
                   values->inlineValue[idx], 4 * sizeof(float)) != 0) {
            return true;
        }
        idx++;
    }
    return false;
}

uint32_t pgraph_glsl_vsh_uniform_dirty_mask(PGRAPHState *pg,
                                            const VshState *state,
                                            const VshUniformValues *cache,
                                            uint32_t used)
{
    uint32_t dirty = 0;

    if ((used & (1u << VshUniform_c)) &&
        memcmp(pg->vsh_constants, cache->c, sizeof(pg->vsh_constants)) != 0) {
        dirty |= 1u << VshUniform_c;
    }

    if (used & (1u << VshUniform_clipRange)) {
        float clip[4];
        pgraph_glsl_set_clip_range_uniform_value(pg, clip);
        if (memcmp(clip, cache->clipRange[0], sizeof(clip)) != 0) {
            dirty |= 1u << VshUniform_clipRange;
        }
    }

    if (used & (1u << VshUniform_fogParam)) {
        uint32_t param_0 = pgraph_reg_r(pg, NV_PGRAPH_FOGPARAM0);
        uint32_t param_1 = pgraph_reg_r(pg, NV_PGRAPH_FOGPARAM1);
        float fog[2];
        memcpy(&fog[0], &param_0, sizeof(float));
        memcpy(&fog[1], &param_1, sizeof(float));
        if (memcmp(fog, cache->fogParam[0], sizeof(fog)) != 0) {
            dirty |= 1u << VshUniform_fogParam;
        }
    }

    if ((used & (1u << VshUniform_inlineValue)) &&
        uniform_inline_values_differ(pg, state, cache)) {
        dirty |= 1u << VshUniform_inlineValue;
    }

    if ((used & (1u << VshUniform_lightInfiniteDirection)) &&
        memcmp(pg->light_infinite_direction, cache->lightInfiniteDirection,
               sizeof(pg->light_infinite_direction)) != 0) {
        dirty |= 1u << VshUniform_lightInfiniteDirection;
    }
    if ((used & (1u << VshUniform_lightInfiniteHalfVector)) &&
        memcmp(pg->light_infinite_half_vector,
               cache->lightInfiniteHalfVector,
               sizeof(pg->light_infinite_half_vector)) != 0) {
        dirty |= 1u << VshUniform_lightInfiniteHalfVector;
    }
    if ((used & (1u << VshUniform_lightLocalAttenuation)) &&
        memcmp(pg->light_local_attenuation,
               cache->lightLocalAttenuation,
               sizeof(pg->light_local_attenuation)) != 0) {
        dirty |= 1u << VshUniform_lightLocalAttenuation;
    }
    if ((used & (1u << VshUniform_lightLocalPosition)) &&
        memcmp(pg->light_local_position, cache->lightLocalPosition,
               sizeof(pg->light_local_position)) != 0) {
        dirty |= 1u << VshUniform_lightLocalPosition;
    }
    if ((used & (1u << VshUniform_ltc1)) &&
        memcmp(pg->ltc1, cache->ltc1, sizeof(pg->ltc1)) != 0) {
        dirty |= 1u << VshUniform_ltc1;
    }
    if ((used & (1u << VshUniform_ltctxa)) &&
        memcmp(pg->ltctxa, cache->ltctxa, sizeof(pg->ltctxa)) != 0) {
        dirty |= 1u << VshUniform_ltctxa;
    }
    if ((used & (1u << VshUniform_ltctxb)) &&
        memcmp(pg->ltctxb, cache->ltctxb, sizeof(pg->ltctxb)) != 0) {
        dirty |= 1u << VshUniform_ltctxb;
    }
    if ((used & (1u << VshUniform_pointParams)) &&
        memcmp(pg->point_params, cache->pointParams,
               sizeof(pg->point_params)) != 0) {
        dirty |= 1u << VshUniform_pointParams;
    }
    if ((used & (1u << VshUniform_specularParams)) &&
        memcmp(pg->specular_params, cache->specularParams[0],
               sizeof(vec3)) != 0) {
        dirty |= 1u << VshUniform_specularParams;
    }
    if ((used & (1u << VshUniform_specularParamsBack)) &&
        memcmp(pg->specular_params_back, cache->specularParamsBack[0],
               sizeof(vec3)) != 0) {
        dirty |= 1u << VshUniform_specularParamsBack;
    }
    if (used & (1u << VshUniform_surfaceSize)) {
        unsigned int aa_width = 1, aa_height = 1;
        pgraph_apply_anti_aliasing_factor(pg, &aa_width, &aa_height);
        float size[2] = {
            (float)pg->surface_binding_dim.width / aa_width,
            (float)pg->surface_binding_dim.height / aa_height,
        };
        if (memcmp(size, cache->surfaceSize[0], sizeof(size)) != 0) {
            dirty |= 1u << VshUniform_surfaceSize;
        }
    }
    if ((used & (1u << VshUniform_vshCarryFog)) &&
        memcmp(pg->vsh_carry_fog, cache->vshCarryFog,
               sizeof(pg->vsh_carry_fog)) != 0) {
        dirty |= 1u << VshUniform_vshCarryFog;
    }

    return dirty;
}

uint32_t pgraph_glsl_psh_uniform_dirty_mask(
    PGRAPHState *pg, bool surface_changed, const PshUniformValues *cache,
    uint32_t used, const float texture_scales[NV2A_MAX_TEXTURES])
{
    uint32_t dirty = 0;

    if (used & (1u << PshUniform_consts)) {
        bool changed =
            uniform_dirty_reg_range(pg, NV_PGRAPH_COMBINEFACTOR0, 4, 8) ||
            uniform_dirty_reg_range(pg, NV_PGRAPH_COMBINEFACTOR1, 4, 8) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_SPECFOGFACTOR0) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_SPECFOGFACTOR1);
        if (changed) {
            dirty |= 1u << PshUniform_consts;
        }
    }

    if ((used & (1u << PshUniform_alphaRef)) &&
        pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_0)) {
        dirty |= 1u << PshUniform_alphaRef;
    }

    if (used & (1u << PshUniform_borderColor)) {
        bool changed =
            uniform_dirty_reg_range(pg, NV_PGRAPH_TEXFMT0, 4, 4) ||
            uniform_dirty_reg_range(pg, NV_PGRAPH_BORDERCOLOR0, 4, 4);
        if (changed) {
            dirty |= 1u << PshUniform_borderColor;
        }
    }

    if (used & (1u << PshUniform_bumpMat)) {
        for (int i = 0; i < 3; i++) {
            unsigned int offset = i * 4;
            if (pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT00 + offset) ||
                pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT01 + offset) ||
                pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT10 + offset) ||
                pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT11 + offset)) {
                dirty |= 1u << PshUniform_bumpMat;
                break;
            }
        }
    }
    if (used & (1u << PshUniform_bumpOffset)) {
        for (int i = 0; i < 3; i++) {
            if (pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPOFFSET1 + i * 4)) {
                dirty |= 1u << PshUniform_bumpOffset;
                break;
            }
        }
    }
    if (used & (1u << PshUniform_bumpScale)) {
        for (int i = 0; i < 3; i++) {
            if (pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPSCALE1 + i * 4)) {
                dirty |= 1u << PshUniform_bumpScale;
                break;
            }
        }
    }

    if (used & (1u << PshUniform_clipRange)) {
        float clip[4];
        pgraph_glsl_set_clip_range_uniform_value(pg, clip);
        if (memcmp(clip, cache->clipRange[0], sizeof(clip)) != 0) {
            dirty |= 1u << PshUniform_clipRange;
        }
    }

    if (used & (1u << PshUniform_clipRegion)) {
        bool changed =
            surface_changed ||
            uniform_dirty_reg_range(pg, NV_PGRAPH_WINDOWCLIPX0, 4, 8) ||
            uniform_dirty_reg_range(pg, NV_PGRAPH_WINDOWCLIPY0, 4, 8);
        if (changed) {
            dirty |= 1u << PshUniform_clipRegion;
        }
    }

    if ((used & (1u << PshUniform_colorKey)) &&
        uniform_dirty_reg_range(pg, NV_PGRAPH_COLORKEYCOLOR0, 4, 4)) {
        dirty |= 1u << PshUniform_colorKey;
    }

    if ((used & (1u << PshUniform_colorKeyMask)) &&
        uniform_dirty_reg_range(pg, NV_PGRAPH_TEXFMT0, 4, 4)) {
        dirty |= 1u << PshUniform_colorKeyMask;
    }

    if (used & ((1u << PshUniform_depthFactor) |
                (1u << PshUniform_depthOffset))) {
        bool changed =
            surface_changed ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_0) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_SETUPRASTER) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_ZOFFSETBIAS) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_ZOFFSETFACTOR);
        if (changed) {
            dirty |= used & ((1u << PshUniform_depthFactor) |
                             (1u << PshUniform_depthOffset));
        }
    }

    if ((used & (1u << PshUniform_fogColor)) &&
        pgraph_is_reg_dirty(pg, NV_PGRAPH_FOGCOLOR)) {
        dirty |= 1u << PshUniform_fogColor;
    }

    if ((used & (1u << PshUniform_surfaceScale)) && surface_changed) {
        dirty |= 1u << PshUniform_surfaceScale;
    }

    if (used & (1u << PshUniform_texScale)) {
        if (memcmp(texture_scales, cache->texScale,
                   sizeof(texture_scales[0]) * NV2A_MAX_TEXTURES) != 0) {
            dirty |= 1u << PshUniform_texScale;
        }
    }

    return dirty;
}
