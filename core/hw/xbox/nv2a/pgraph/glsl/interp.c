/*
 * Geforce NV2A PGRAPH GLSL Shader Generator
 *
 * Copyright (c) 2026 XGrid contributors
 *
 * SPDX-License-Identifier: LGPL-2.1-or-later
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2.1 of the License, or (at your option) any later version.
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
#include "hw/xbox/nv2a/pgraph/pgraph.h"
#include "interp.h"
#include "vsh-prog.h"

/* Decoded vertex shader program input word mux values. */
enum {
    INTERP_MUX_R,
    INTERP_MUX_V,
    INTERP_MUX_C,
};

static const bool interp_ilu_force_scalar[] = {
    [ILU_NOP] = false, [ILU_MOV] = false, [ILU_RCP] = true, [ILU_RCC] = true,
    [ILU_RSQ] = true,  [ILU_EXP] = true,  [ILU_LOG] = true, [ILU_LIT] = false,
};

static int interp_convert_c_register(int c_reg)
{
    int r = ((((c_reg >> 5) & 7) - 3) * 32) + (c_reg & 31);
    return r + VSH_D3DSCM_CORRECTION;
}

static uint32_t interp_encode_swizzle(const uint32_t *token,
                                      VshFieldName first_field,
                                      bool force_scalar)
{
    uint8_t x = vsh_get_field(token, first_field);
    uint8_t y, z, w;
    if (force_scalar) {
        y = z = w = x;
    } else {
        y = vsh_get_field(token, first_field + 1);
        z = vsh_get_field(token, first_field + 2);
        w = vsh_get_field(token, first_field + 3);
    }
    return ((uint32_t)x & 3u) | (((uint32_t)y & 3u) << 2) |
           (((uint32_t)z & 3u) << 4) | (((uint32_t)w & 3u) << 6);
}

static uint32_t interp_encode_input(const uint32_t *token,
                                    VshFieldName mux_field,
                                    VshFieldName neg_field, int reg_value,
                                    bool force_scalar)
{
    uint8_t mux = vsh_get_field(token, mux_field);
    uint32_t index = 0;

    switch (mux) {
    case PARAM_R:
        index = reg_value;
        break;
    case PARAM_V:
        index = vsh_get_field(token, FLD_V);
        break;
    case PARAM_C:
        index = interp_convert_c_register(vsh_get_field(token, FLD_CONST));
        break;
    default:
        index = 0;
        break;
    }

    uint32_t swizzle =
        interp_encode_swizzle(token, neg_field + 1, force_scalar);
    uint32_t word =
        ((uint32_t)mux & INTERP_IN_MUX_MASK) |
        ((index << INTERP_IN_INDEX_SHIFT) & INTERP_IN_INDEX_MASK) |
        ((swizzle << INTERP_IN_SWIZZLE_SHIFT) & INTERP_IN_SWIZZLE_MASK);
    if (vsh_get_field(token, neg_field)) {
        word |= INTERP_IN_FLAG_NEG;
    }
    if (mux == PARAM_C && vsh_get_field(token, FLD_A0X)) {
        word |= INTERP_IN_FLAG_REL;
    }
    return word;
}

static bool interp_encode_step(const uint32_t *token, uint32_t *words)
{
    memset(words, 0, PGRAPH_INTERP_VSH_STEP_WORDS * sizeof(uint32_t));

    uint8_t mac = vsh_get_field(token, FLD_MAC);
    uint8_t ilu = vsh_get_field(token, FLD_ILU);
    if (mac > MAC_ARL || ilu > ILU_LIT) {
        return false;
    }

    bool mac_use_temp = mac != MAC_NOP && ilu != ILU_NOP;
    bool force_scalar = ilu != ILU_NOP && interp_ilu_force_scalar[ilu];

    uint32_t mac_in_a = interp_encode_input(
        token, FLD_A_MUX, FLD_A_NEG, vsh_get_field(token, FLD_A_R), false);
    uint32_t mac_in_b = interp_encode_input(
        token, FLD_B_MUX, FLD_B_NEG, vsh_get_field(token, FLD_B_R), false);
    int c_reg = (vsh_get_field(token, FLD_C_R_HIGH) << 2) |
                vsh_get_field(token, FLD_C_R_LOW);
    uint32_t in_c =
        interp_encode_input(token, FLD_C_MUX, FLD_C_NEG, c_reg, force_scalar);

    uint8_t out_mux = vsh_get_field(token, FLD_OUT_MUX);
    uint8_t out_orb = vsh_get_field(token, FLD_OUT_ORB);
    uint32_t out_mask = vsh_get_field(token, FLD_OUT_O_MASK);
    int out_reg = vsh_get_field(token, FLD_OUT_ADDRESS) & 0xF;

    bool mac_direct_valid = false;
    bool mac_direct_defer = false;
    uint32_t mac_direct_desc = 0;
    bool mac_r_valid = false;
    uint32_t mac_r_desc = 0;

    if (mac != MAC_NOP) {
        if (out_mux == OMUX_MAC && out_mask != 0) {
            if (out_orb == OUTPUT_C || mac == MAC_ARL) {
                return false;
            }
            if (!(out_reg == 0 || out_reg == 3 || out_reg == 4 ||
                  out_reg == 5 || out_reg == 6 || out_reg == 7 ||
                  out_reg == 8 || (out_reg >= 9 && out_reg <= 12))) {
                return false;
            }
            mac_direct_valid = true;
            mac_direct_desc = (uint32_t)out_reg | (out_mask << 4);
        }

        uint32_t rmask = vsh_get_field(token, FLD_OUT_MAC_MASK);
        int rreg = vsh_get_field(token, FLD_OUT_R);
        if (mac_use_temp && rreg == 1) {
            rmask = 0;
        }
        if (mac != MAC_ARL && rmask != 0) {
            if (rreg > 12) {
                return false;
            }
            mac_r_valid = true;
            mac_r_desc = (uint32_t)rreg | (rmask << 4);
        }
        if (mac_direct_valid && out_reg == 0 && (mac_use_temp || rmask != 0)) {
            mac_direct_defer = true;
        }
    }

    bool ilu_direct_valid = false;
    bool ilu_direct_defer = false;
    uint32_t ilu_direct_desc = 0;
    bool ilu_r_valid = false;
    uint32_t ilu_r_desc = 0;

    if (ilu != ILU_NOP) {
        if (out_mux == OMUX_ILU && out_mask != 0) {
            if (out_orb == OUTPUT_C) {
                return false;
            }
            if (!(out_reg == 0 || out_reg == 3 || out_reg == 4 ||
                  out_reg == 5 || out_reg == 6 || out_reg == 7 ||
                  out_reg == 8 || (out_reg >= 9 && out_reg <= 12))) {
                return false;
            }
            ilu_direct_valid = true;
            ilu_direct_desc = (uint32_t)out_reg | (out_mask << 4);
        }

        uint32_t irmask = vsh_get_field(token, FLD_OUT_ILU_MASK);
        int irreg = mac != MAC_NOP ? 1 : vsh_get_field(token, FLD_OUT_R);
        if (irmask != 0) {
            if (irreg > 12) {
                return false;
            }
            ilu_r_valid = true;
            ilu_r_desc = (uint32_t)irreg | (irmask << 4);
        }
        if (ilu_direct_valid && out_reg == 0 && irmask != 0) {
            ilu_direct_defer = true;
        }
    }

    words[INTERP_STEP_WORD_OPCODES] =
        (uint32_t)mac | ((uint32_t)ilu << INTERP_STEP_ILU_OP_SHIFT);
    if (mac_use_temp) {
        words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_MAC_PAIRED;
    }
    if (mac_direct_valid) {
        words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_MAC_OUT_VALID;
        if (mac_direct_defer) {
            words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_MAC_OUT_DEFER;
        }
    }
    if (mac_r_valid) {
        words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_MAC_REG_VALID;
    }
    if (ilu_direct_valid) {
        words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_ILU_OUT_VALID;
        if (ilu_direct_defer) {
            words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_ILU_OUT_DEFER;
        }
    }
    if (ilu_r_valid) {
        words[INTERP_STEP_WORD_OPCODES] |= INTERP_STEP_FLAG_ILU_REG_VALID;
    }

    words[INTERP_STEP_WORD_IN_A] = mac_in_a;
    words[INTERP_STEP_WORD_IN_B] = mac_in_b;
    words[INTERP_STEP_WORD_IN_C] = in_c;
    words[INTERP_STEP_WORD_MAC_OUT] = mac_direct_desc;
    words[INTERP_STEP_WORD_MAC_REG] = mac_r_desc;
    words[INTERP_STEP_WORD_ILU_OUT] = ilu_direct_desc;
    words[INTERP_STEP_WORD_ILU_REG] = ilu_r_desc;
    return true;
}

static bool interp_psh_input_reg_ok(uint8_t input)
{
    uint8_t reg = input & 0xF;
    return !(reg == 6 || reg == 7);
}

static bool interp_psh_output_reg_ok(uint8_t reg)
{
    return reg == 0 || reg == 4 || reg == 5 || (reg >= 8 && reg <= 13);
}

static bool interp_check_psh(const PshState *psh)
{
    uint32_t num_stages = psh->combiner_control & 0xFFu;
    if (num_stages > 8) {
        return false;
    }

    if (psh->z_perspective) {
        return false;
    }

    if (!(psh->final_inputs_0 || psh->final_inputs_1)) {
        return false;
    }

    switch (psh->depth_format) {
    case DEPTH_FORMAT_D24:
    case DEPTH_FORMAT_D16:
    case DEPTH_FORMAT_F24:
    case DEPTH_FORMAT_F16:
        break;
    default:
        return false;
    }

    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        unsigned int mode = (psh->shader_stage_program >> (5 * i)) & 0x1F;
        switch (mode) {
        case PS_TEXTUREMODES_NONE:
            break;
        case PS_TEXTUREMODES_PROJECT2D:
            if (psh->dim_tex[i] != 2 || psh->shadow_map[i] ||
                psh->tex_cubemap[i] ||
                psh->tex_encoding[i] != TEX_ENCODING_DEFAULT ||
                psh->conv_tex[i] != CONVOLUTION_FILTER_DISABLED) {
                return false;
            }
            break;
        case PS_TEXTUREMODES_PASSTHRU:
            if (psh->border_logical_size[i][0] != 0.0f) {
                return false;
            }
            break;
        case PS_TEXTUREMODES_CLIPPLANE:
            break;
        default:
            return false;
        }

        if (psh->colorkey_mode[i] < COLOR_KEY_NONE ||
            psh->colorkey_mode[i] > COLOR_KEY_DISCARD) {
            return false;
        }
        for (int c = 0; c < 4; c++) {
            if (psh->tex_swizzle[i][c] > PSH_TEX_SWIZZLE_ZERO) {
                return false;
            }
        }
    }

    int stages = psh->combiner_control & 0xFF;
    for (int i = 0; i < stages; i++) {
        uint32_t inputs[2] = { psh->rgb_inputs[i], psh->alpha_inputs[i] };
        for (int j = 0; j < 2; j++) {
            for (int b = 0; b < 4; b++) {
                uint8_t word = (inputs[j] >> (8 * b)) & 0xFF;
                if (!interp_psh_input_reg_ok(word)) {
                    return false;
                }
            }
        }
        uint32_t outputs[2] = { psh->rgb_outputs[i], psh->alpha_outputs[i] };
        for (int j = 0; j < 2; j++) {
            uint32_t v = outputs[j];
            if (!interp_psh_output_reg_ok(v & 0xF) ||
                !interp_psh_output_reg_ok((v >> 4) & 0xF) ||
                !interp_psh_output_reg_ok((v >> 8) & 0xF)) {
                return false;
            }
            uint32_t flags = v >> 12;
            uint32_t mapping = flags & 0x38;
            if (mapping != PS_COMBINEROUTPUT_IDENTITY &&
                mapping != PS_COMBINEROUTPUT_BIAS &&
                mapping != PS_COMBINEROUTPUT_SHIFTLEFT_1 &&
                mapping != PS_COMBINEROUTPUT_SHIFTLEFT_1_BIAS &&
                mapping != PS_COMBINEROUTPUT_SHIFTLEFT_2 &&
                mapping != PS_COMBINEROUTPUT_SHIFTRIGHT_1) {
                return false;
            }
            if (j == 1 && (flags & 3) != 0) {
                /* Alpha dot products are not valid GLSL and are not used by
                 * hardware. */
                return false;
            }
        }
    }

    uint32_t final0 = psh->final_inputs_0;
    uint32_t final1 = psh->final_inputs_1;
    for (int b = 0; b < 4; b++) {
        if (!interp_psh_input_reg_ok((final0 >> (8 * b)) & 0xFF)) {
            return false;
        }
    }
    for (int b = 1; b < 4; b++) {
        uint8_t word = (final1 >> (8 * b)) & 0xFF;
        if (!interp_psh_input_reg_ok(word)) {
            return false;
        }
    }
    uint8_t final_e = (final1 >> 24) & 0xFF;
    uint8_t final_f = (final1 >> 16) & 0xFF;
    if ((final_e & 0xF) == 15 || (final_f & 0xF) == 15) {
        return false;
    }

    if (psh->alpha_func < ALPHA_FUNC_NEVER ||
        psh->alpha_func > ALPHA_FUNC_ALWAYS) {
        return false;
    }

    return true;
}

bool pgraph_glsl_interp_can_use(const ShaderState *state)
{
    const VshState *vsh = &state->vsh;
    const GeomState *geom = &state->geom;
    const PshState *psh = &state->psh;

    if (vsh->is_fixed_function) {
        return false;
    }
    if (vsh->compressed_attrs != 0) {
        return false;
    }
    if (vsh->uniform_attrs & vsh->swizzle_attrs) {
        return false;
    }
    if (vsh->uniform_attrs & vsh->compressed_attrs) {
        return false;
    }
    if (vsh->swizzle_attrs & vsh->compressed_attrs) {
        return false;
    }
    if (!(vsh->smooth_shading && geom->smooth_shading && psh->smooth_shading)) {
        /* Without the geometry shader the provoking vertex used for flat
         * shading cannot be matched on every driver. */
        return false;
    }
    if (vsh->z_perspective || geom->z_perspective || psh->z_perspective) {
        return false;
    }
    if (vsh->fog_enable && (vsh->fog_mode == FOG_MODE_ERROR2 ||
                            vsh->fog_mode == FOG_MODE_ERROR6)) {
        return false;
    }
    if (vsh->programmable.program_length <= 0 ||
        vsh->programmable.program_length > NV2A_MAX_TRANSFORM_PROGRAM_LENGTH) {
        return false;
    }
    if (geom->polygon_front_mode != geom->polygon_back_mode ||
        geom->polygon_front_mode != POLY_MODE_FILL) {
        return false;
    }
    switch (geom->primitive_mode) {
    case PRIM_TYPE_POINTS:
    case PRIM_TYPE_LINES:
    case PRIM_TYPE_LINE_LOOP:
    case PRIM_TYPE_LINE_STRIP:
    case PRIM_TYPE_TRIANGLES:
    case PRIM_TYPE_TRIANGLE_STRIP:
    case PRIM_TYPE_TRIANGLE_FAN:
    case PRIM_TYPE_POLYGON:
        break;
    default:
        return false;
    }

    for (int i = 0; i < vsh->programmable.program_length; i++) {
        uint32_t words[PGRAPH_INTERP_VSH_STEP_WORDS];
        if (!interp_encode_step(vsh->programmable.program_data[i], words)) {
            return false;
        }
    }

    if (!interp_check_psh(psh)) {
        return false;
    }
    return true;
}

bool pgraph_glsl_interp_build_config(const ShaderState *state,
                                     bool use_push_constants, uint32_t *config,
                                     size_t config_words)
{
    (void)use_push_constants;
    if (config_words < PGRAPH_INTERP_CFG_WORDS ||
        !pgraph_glsl_interp_can_use(state)) {
        return false;
    }

    const VshState *vsh = &state->vsh;
    const PshState *psh = &state->psh;
    memset(config, 0, PGRAPH_INTERP_CFG_WORDS * sizeof(uint32_t));

    uint32_t vflags = 0;
    if (vsh->fog_enable) {
        vflags |= INTERP_VSH_FLAG_FOG_ENABLE;
        vflags |= ((uint32_t)vsh->fog_mode) << INTERP_VSH_FOG_MODE_SHIFT;
    }
    if (vsh->specular_enable) {
        vflags |= INTERP_VSH_FLAG_SPECULAR_ENABLE;
    }
    if (vsh->ignore_specular_alpha) {
        vflags |= INTERP_VSH_FLAG_IGNORE_SPEC_ALPHA;
    }
    if (vsh->point_params_enable) {
        vflags |= INTERP_VSH_FLAG_POINT_PARAMS;
    }
    config[INTERP_CFG_VSH_FLAGS] = vflags;
    config[INTERP_CFG_VSH_SURFACE_SCALE] = vsh->surface_scale_factor;
    memcpy(&config[INTERP_CFG_VSH_POINT_SIZE], &vsh->point_size, sizeof(float));
    config[INTERP_CFG_VSH_UNIFORM_ATTRS] = vsh->uniform_attrs;
    config[INTERP_CFG_VSH_SWIZZLE_ATTRS] = vsh->swizzle_attrs;
    config[INTERP_CFG_VSH_PROGRAM_LENGTH] = vsh->programmable.program_length;

    for (int i = 0; i < vsh->programmable.program_length; i++) {
        uint32_t *step = &config[PGRAPH_INTERP_CFG_VSH_STEPS_AT +
                                 i * PGRAPH_INTERP_VSH_STEP_WORDS];
        if (!interp_encode_step(vsh->programmable.program_data[i], step)) {
            return false;
        }
    }

    uint32_t pflags = 0;
    if (psh->alpha_test) {
        pflags |= INTERP_PSH_FLAG_ALPHA_TEST;
    }
    pflags |= ((uint32_t)psh->alpha_func << INTERP_PSH_ALPHA_FUNC_SHIFT) &
              INTERP_PSH_ALPHA_FUNC_MASK;
    if (psh->depth_clipping) {
        pflags |= INTERP_PSH_FLAG_DEPTH_CLIPPING;
    }
    if (psh->window_clip_exclusive) {
        pflags |= INTERP_PSH_FLAG_WINDOW_CLIP_EXCLUSIVE;
    }
    if (psh->light_two_side) {
        pflags |= INTERP_PSH_FLAG_LIGHT_TWO_SIDE;
    }
    if (psh->point_sprite) {
        pflags |= INTERP_PSH_FLAG_POINT_SPRITE;
    }
    if (psh->z_perspective) {
        pflags |= INTERP_PSH_FLAG_Z_PERSPECTIVE;
    }
    config[INTERP_CFG_PSH_FLAGS] = pflags;
    config[INTERP_CFG_PSH_COMBINER_CTL] = psh->combiner_control;
    config[INTERP_CFG_PSH_STAGE_PROG] = psh->shader_stage_program;
    config[INTERP_CFG_PSH_FINAL_INPUTS_0] = psh->final_inputs_0;
    config[INTERP_CFG_PSH_FINAL_INPUTS_1] = psh->final_inputs_1;
    config[INTERP_CFG_PSH_DEPTH_FORMAT] = (uint32_t)psh->depth_format;

    uint32_t compare = 0;
    for (int i = 0; i < 4; i++) {
        for (int j = 0; j < 4; j++) {
            if (psh->compare_mode[i][j]) {
                compare |= 1u << (4 * i + j);
            }
        }
    }
    config[INTERP_CFG_PSH_COMPARE_MODE] = compare;

    for (int i = 0; i < 8; i++) {
        config[INTERP_CFG_PSH_RGB_INPUTS + i] = psh->rgb_inputs[i];
        config[INTERP_CFG_PSH_RGB_OUTPUTS + i] = psh->rgb_outputs[i];
        config[INTERP_CFG_PSH_ALPHA_INPUTS + i] = psh->alpha_inputs[i];
        config[INTERP_CFG_PSH_ALPHA_OUTPUTS + i] = psh->alpha_outputs[i];
    }

    for (int i = 0; i < 4; i++) {
        uint32_t sf = 0;
        if (psh->rect_tex[i]) {
            sf |= INTERP_STAGE_FLAG_RECT_TEX;
        }
        if (psh->alphakill[i]) {
            sf |= INTERP_STAGE_FLAG_ALPHAKILL;
        }
        sf |= ((uint32_t)psh->colorkey_mode[i] << INTERP_STAGE_COLORKEY_SHIFT) &
              INTERP_STAGE_COLORKEY_MASK;
        if (psh->clamp_ogl[i][0]) {
            sf |= INTERP_STAGE_FLAG_CLAMP_OGL_U;
        }
        if (psh->clamp_ogl[i][1]) {
            sf |= INTERP_STAGE_FLAG_CLAMP_OGL_V;
        }
        if (psh->clamp_ogl[i][2]) {
            sf |= INTERP_STAGE_FLAG_CLAMP_OGL_P;
        }
        if (psh->mag_linear[i]) {
            sf |= INTERP_STAGE_FLAG_MAG_LINEAR;
        }
        if (psh->min_linear[i]) {
            sf |= INTERP_STAGE_FLAG_MIN_LINEAR;
        }
        config[INTERP_CFG_PSH_STAGE_FLAGS + i] = sf;

        uint32_t swz = 0;
        for (int c = 0; c < 4; c++) {
            swz |= ((uint32_t)psh->tex_swizzle[i][c] & 0xFu) << (4 * c);
        }
        config[INTERP_CFG_PSH_TEX_SWIZZLE + i] = swz;

        for (int c = 0; c < 3; c++) {
            memcpy(&config[INTERP_CFG_PSH_BORDER_LOGICAL + i * 3 + c],
                   &psh->border_logical_size[i][c], sizeof(float));
            memcpy(&config[INTERP_CFG_PSH_BORDER_INV + i * 3 + c],
                   &psh->border_inv_real_size[i][c], sizeof(float));
        }
    }

    return true;
}

static void interp_append_uniforms(MString *out, const UniformInfo *infos,
                                   size_t count, const char *block_name,
                                   int binding, bool skip_inline_if_push,
                                   bool use_push_constants)
{
    mstring_append_fmt(out, "layout(binding = %d, std140) uniform %s {\n",
                       binding, block_name);
    for (size_t i = 0; i < count; i++) {
        const UniformInfo *info = &infos[i];
        if (skip_inline_if_push && use_push_constants && info->name &&
            strcmp(info->name, "inlineValue") == 0) {
            continue;
        }
        const char *type_str = uniform_element_type_to_str[info->type];
        if (info->count == 1) {
            mstring_append_fmt(out, "    %s %s;\n", type_str, info->name);
        } else {
            mstring_append_fmt(out, "    %s %s[%zd];\n", type_str, info->name,
                               info->count);
        }
    }
    mstring_append(out, "};\n\n");
}

MString *pgraph_glsl_gen_interp_vsh(const GenInterpGlslOptions *opts)
{
    MString *out = mstring_new();
    mstring_append_fmt(out, "#version 450\n\n");

    mstring_append_fmt(
        out,
        "layout(binding = %d, std430) readonly buffer InterpVshConfig {\n"
        "    uint u[%d];\n"
        "};\n\n",
        opts->config_binding, PGRAPH_INTERP_CFG_WORDS);

    interp_append_uniforms(out, VshUniformInfo, VshUniform__COUNT,
                           "VshUniforms", opts->vsh_ubo_binding, true,
                           opts->use_push_constants);
    if (opts->use_push_constants) {
        mstring_append(out, "layout(push_constant) uniform PushConstants {\n"
                            "    vec4 inlineValue[16];\n"
                            "};\n\n");
    }

    mstring_append(out, "#define FLOAT_MAX uintBitsToFloat(0x7F7FFFFFu)\n"
                        "vec4 oPos = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oD0 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oD1 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oB0 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oB1 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oPts = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oFog = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oT0 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oT1 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oT2 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "vec4 oT3 = vec4(0.0, 0.0, 0.0, 1.0);\n"
                        "\n"
                        "float clampAwayZeroInf(float t) {\n"
                        "  if (t > 0.0 || floatBitsToUint(t) == 0u) {\n"
                        "    t = clamp(t, uintBitsToFloat(0x1F800000u), "
                        "uintBitsToFloat(0x5F800000u));\n"
                        "  } else {\n"
                        "    t = clamp(t, uintBitsToFloat(0xDF800000u), "
                        "uintBitsToFloat(0x9F800000u));\n"
                        "  }\n"
                        "  return t;\n"
                        "}\n"
                        "\n"
                        "vec4 NaNToOne(vec4 src) {\n"
                        "  return mix(src, vec4(1.0), isnan(src));\n"
                        "}\n"
                        "vec4 NaNToValue(vec4 src, float replacement) {\n"
                        "  return mix(src, vec4(replacement), isnan(src));\n"
                        "}\n"
                        "\n"
                        "vec2 roundScreenCoords(vec2 pos) {\n"
                        "  return trunc(pos * 16.0f) / 16.0f;\n"
                        "}\n"
                        "\n");

    pgraph_glsl_append_vsh_prog_helpers(out);

    pgraph_glsl_get_vtx_header(out, true, opts->smooth_shading, false, false,
                               false);
    mstring_append(out, "\n");

    for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
        mstring_append_fmt(out, "layout(location = %d) in vec4 in_v%d;\n", i,
                           i);
    }
    mstring_append(out, "\n");

    mstring_append_fmt(out, "vec4 interp_mask(vec4 d, uint m, vec4 v)\n"
                            "{\n"
                            "    return vec4((m & 8u) != 0u ? v.x : d.x,\n"
                            "                (m & 4u) != 0u ? v.y : d.y,\n"
                            "                (m & 2u) != 0u ? v.z : d.z,\n"
                            "                (m & 1u) != 0u ? v.w : d.w);\n"
                            "}\n"
                            "\n"
                            "vec4 interp_attr(uint i)\n"
                            "{\n"
                            "    switch (i & 15u) {\n");
    for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
        mstring_append_fmt(out, "    case %du: return in_v%d;\n", i, i);
    }
    mstring_append(out, "    default: return vec4(0.0);\n"
                        "    }\n"
                        "}\n"
                        "\n"
                        "vec4 interp_reg(uint r)\n"
                        "{\n"
                        "    switch (r & 15u) {\n");
    for (int i = 0; i < 12; i++) {
        mstring_append_fmt(out, "    case %du: return R%d;\n", i, i);
    }
    mstring_append(out, "    case 12u: return oPos;\n"
                        "    default: return vec4(0.0);\n"
                        "    }\n"
                        "}\n"
                        "\n"
                        "void interp_wr_reg(uint r, uint m, vec4 v)\n"
                        "{\n"
                        "    if (m == 0u) return;\n"
                        "    switch (r & 15u) {\n");
    for (int i = 0; i < 12; i++) {
        mstring_append_fmt(
            out, "    case %du: R%d = interp_mask(R%d, m, v); break;\n", i, i,
            i);
    }
    mstring_append(out, "    case 12u: oPos = interp_mask(oPos, m, v); break;\n"
                        "    default: break;\n"
                        "    }\n"
                        "}\n"
                        "\n"
                        "void interp_wr_out(uint r, uint m, vec4 v)\n"
                        "{\n"
                        "    if (m == 0u) return;\n"
                        "    switch (r & 15u) {\n"
                        "    case 0u: oPos = interp_mask(oPos, m, v); break;\n"
                        "    case 3u: oD0 = interp_mask(oD0, m, v); break;\n"
                        "    case 4u: oD1 = interp_mask(oD1, m, v); break;\n"
                        "    case 5u: oFog.x = v.x; break;\n"
                        "    case 6u: oPts = interp_mask(oPts, m, v); break;\n"
                        "    case 7u: oB0 = interp_mask(oB0, m, v); break;\n"
                        "    case 8u: oB1 = interp_mask(oB1, m, v); break;\n"
                        "    case 9u: oT0 = interp_mask(oT0, m, v); break;\n"
                        "    case 10u: oT1 = interp_mask(oT1, m, v); break;\n"
                        "    case 11u: oT2 = interp_mask(oT2, m, v); break;\n"
                        "    case 12u: oT3 = interp_mask(oT3, m, v); break;\n"
                        "    default: break;\n"
                        "    }\n"
                        "}\n"
                        "\n");
    mstring_append_fmt(out,
                       "vec4 interp_read_in(uint w)\n"
                       "{\n"
                       "    uint mux = (w >> %u) & %uu;\n"
                       "    uint idx = (w >> %u) & 0xFFu;\n"
                       "    uint sw = (w >> %u) & 0xFFu;\n"
                       "    vec4 v = vec4(0.0);\n"
                       "    if (mux == 1u) {\n"
                       "        v = interp_reg(idx);\n"
                       "    } else if (mux == 2u) {\n"
                       "        v = interp_attr(idx);\n"
                       "    } else if (mux == 3u) {\n"
                       "        int ci = int(idx);\n"
                       "        if ((w & %uu) != 0u) {\n"
                       "            ci += A0;\n"
                       "        }\n"
                       "        v = _read_const(ci);\n"
                       "    }\n"
                       "    v = vec4(v[sw & 3u], v[(sw >> 2) & 3u],\n"
                       "             v[(sw >> 4) & 3u], v[(sw >> 6) & 3u]);\n"
                       "    if ((w & %uu) != 0u) {\n"
                       "        v = _NEG(v);\n"
                       "    }\n"
                       "    return v;\n"
                       "}\n"
                       "\n",
                       INTERP_IN_MUX_SHIFT, INTERP_IN_MUX_MASK,
                       INTERP_IN_INDEX_SHIFT, INTERP_IN_SWIZZLE_SHIFT,
                       INTERP_IN_FLAG_REL, INTERP_IN_FLAG_NEG);

    mstring_append_fmt(
        out,
        "vec4 interp_mac_op(uint op, vec4 a, vec4 b, vec4 c)\n"
        "{\n"
        "    switch (op & 31u) {\n"
        "    case 1u: return _MOV(a);\n"
        "    case 2u: return _MUL(a, b);\n"
        "    case 3u: return _ADD(a, c);\n"
        "    case 4u: return _MAD(a, b, c);\n"
        "    case 5u: return _DP3(a, b);\n"
        "    case 6u: return _DPH(a, b);\n"
        "    case 7u: return _DP4(a, b);\n"
        "    case 8u: return _DST(a, b);\n"
        "    case 9u: return _MIN(a, b);\n"
        "    case 10u: return _MAX(a, b);\n"
        "    case 11u: return _SLT(a, b);\n"
        "    case 12u: return _SGE(a, b);\n"
        "    default: return vec4(0.0);\n"
        "    }\n"
        "}\n"
        "\n"
        "vec4 interp_ilu_op(uint op, vec4 c)\n"
        "{\n"
        "    switch (op & 31u) {\n"
        "    case 1u: return _MOV(c);\n"
        "    case 2u: return _RCP(c.x);\n"
        "    case 3u: return _RCC(c.x);\n"
        "    case 4u: return _RSQ(c.x);\n"
        "    case 5u: return _EXP(c.x);\n"
        "    case 6u: return _LOG(c.x);\n"
        "    case 7u: return _LIT(c);\n"
        "    default: return vec4(0.0);\n"
        "    }\n"
        "}\n"
        "\n"
        "void main()\n"
        "{\n"
        "    uint steps = min(u[%u], %uu);\n"
        "    uint uniform_attrs = u[%u];\n"
        "    uint swizzle_attrs = u[%u];\n"
        "    uint inline_idx = 0u;\n",
        INTERP_CFG_VSH_PROGRAM_LENGTH, (unsigned)PGRAPH_INTERP_MAX_STEPS,
        INTERP_CFG_VSH_UNIFORM_ATTRS, INTERP_CFG_VSH_SWIZZLE_ATTRS);

    for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
        mstring_append_fmt(out, "    vec4 v%d = vec4(0.0);\n", i);
        mstring_append_fmt(out,
                           "    if ((uniform_attrs & %uu) != 0u) {\n"
                           "        v%d = inlineValue[inline_idx];\n"
                           "        inline_idx++;\n"
                           "    } else {\n"
                           "        v%d = in_v%d;\n"
                           "        if ((swizzle_attrs & %uu) != 0u) {\n"
                           "            v%d = v%d.bgra;\n"
                           "        }\n"
                           "    }\n",
                           1u << i, i, i, i, 1u << i, i, i);
    }

    mstring_append_fmt(
        out,
        "\n"
        "    oFog = vshCarryFog;\n"
        "    for (uint si = 0u; si < steps; si++) {\n"
        "        uint b = %uu + si * %uu;\n"
        "        uint w0 = u[b + 0u];\n"
        "        uint mac_op = w0 & 31u;\n"
        "        uint ilu_op = (w0 >> %u) & 31u;\n"
        "        vec4 ma = interp_read_in(u[b + %u]);\n"
        "        vec4 mb = interp_read_in(u[b + %u]);\n"
        "        vec4 mc = interp_read_in(u[b + %u]);\n"
        "        vec4 mac_res = vec4(0.0);\n"
        "        vec4 ilu_res = vec4(0.0);\n"
        "        int arl_val = 0;\n"
        "        bool is_arl = mac_op == 13u;\n"
        "        if (mac_op != 0u) {\n"
        "            if (is_arl) arl_val = _ARL(ma.x);\n"
        "            else mac_res = interp_mac_op(mac_op, ma, mb, mc);\n"
        "        }\n"
        "        if (ilu_op != 0u) {\n"
        "            ilu_res = interp_ilu_op(ilu_op, mc);\n"
        "        }\n"
        "        uint mac_out = u[b + %u];\n"
        "        uint mac_reg = u[b + %u];\n"
        "        uint ilu_out = u[b + %u];\n"
        "        uint ilu_reg = u[b + %u];\n"
        "        bool paired = (w0 & %uu) != 0u;\n"
        "        if (paired) {\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) == 0u)\n"
        "                interp_wr_out(mac_out & 15u, (mac_out >> 4) & 15u, "
        "mac_res);\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) == 0u)\n"
        "                interp_wr_out(ilu_out & 15u, (ilu_out >> 4) & 15u, "
        "ilu_res);\n"
        "            if ((w0 & %uu) != 0u)\n"
        "                interp_wr_reg(ilu_reg & 15u, (ilu_reg >> 4) & 15u, "
        "ilu_res);\n"
        "            if (is_arl) A0 = arl_val;\n"
        "            else if ((w0 & %uu) != 0u)\n"
        "                interp_wr_reg(mac_reg & 15u, (mac_reg >> 4) & 15u, "
        "mac_res);\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) != 0u)\n"
        "                interp_wr_out(mac_out & 15u, (mac_out >> 4) & 15u, "
        "mac_res);\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) != 0u)\n"
        "                interp_wr_out(ilu_out & 15u, (ilu_out >> 4) & 15u, "
        "ilu_res);\n"
        "        } else {\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) == 0u)\n"
        "                interp_wr_out(mac_out & 15u, (mac_out >> 4) & 15u, "
        "mac_res);\n"
        "            if (is_arl) A0 = arl_val;\n"
        "            else if ((w0 & %uu) != 0u)\n"
        "                interp_wr_reg(mac_reg & 15u, (mac_reg >> 4) & 15u, "
        "mac_res);\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) != 0u)\n"
        "                interp_wr_out(mac_out & 15u, (mac_out >> 4) & 15u, "
        "mac_res);\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) == 0u)\n"
        "                interp_wr_out(ilu_out & 15u, (ilu_out >> 4) & 15u, "
        "ilu_res);\n"
        "            if ((w0 & %uu) != 0u)\n"
        "                interp_wr_reg(ilu_reg & 15u, (ilu_reg >> 4) & 15u, "
        "ilu_res);\n"
        "            if ((w0 & %uu) != 0u && (w0 & %uu) != 0u)\n"
        "                interp_wr_out(ilu_out & 15u, (ilu_out >> 4) & 15u, "
        "ilu_res);\n"
        "        }\n"
        "    }\n",
        (unsigned)PGRAPH_INTERP_CFG_VSH_STEPS_AT,
        (unsigned)PGRAPH_INTERP_VSH_STEP_WORDS, INTERP_STEP_ILU_OP_SHIFT,
        INTERP_STEP_WORD_IN_A, INTERP_STEP_WORD_IN_B, INTERP_STEP_WORD_IN_C,
        INTERP_STEP_WORD_MAC_OUT, INTERP_STEP_WORD_MAC_REG,
        INTERP_STEP_WORD_ILU_OUT, INTERP_STEP_WORD_ILU_REG,
        INTERP_STEP_FLAG_MAC_PAIRED, INTERP_STEP_FLAG_MAC_OUT_VALID,
        INTERP_STEP_FLAG_MAC_OUT_DEFER, INTERP_STEP_FLAG_ILU_OUT_VALID,
        INTERP_STEP_FLAG_ILU_OUT_DEFER, INTERP_STEP_FLAG_ILU_REG_VALID,
        INTERP_STEP_FLAG_MAC_REG_VALID, INTERP_STEP_FLAG_MAC_OUT_VALID,
        INTERP_STEP_FLAG_MAC_OUT_DEFER, INTERP_STEP_FLAG_ILU_OUT_VALID,
        INTERP_STEP_FLAG_ILU_OUT_DEFER, INTERP_STEP_FLAG_MAC_OUT_VALID,
        INTERP_STEP_FLAG_MAC_OUT_DEFER, INTERP_STEP_FLAG_MAC_REG_VALID,
        INTERP_STEP_FLAG_MAC_OUT_VALID, INTERP_STEP_FLAG_MAC_OUT_DEFER,
        INTERP_STEP_FLAG_ILU_OUT_VALID, INTERP_STEP_FLAG_ILU_OUT_DEFER,
        INTERP_STEP_FLAG_ILU_REG_VALID, INTERP_STEP_FLAG_ILU_OUT_VALID,
        INTERP_STEP_FLAG_ILU_OUT_DEFER);

    mstring_append_fmt(
        out,
        "\n"
        "    uint vflags = u[%u];\n"
        "    if ((vflags & %uu) == 0u) {\n"
        "        float ps = uintBitsToFloat(u[%u]);\n"
        "        oPts.x = ps <= 0.0 ? 1.0 : ps;\n"
        "    }\n"
        "    if ((vflags & %uu) == 0u) {\n"
        "        oFog = vec4(1.0);\n"
        "    } else {\n"
        "        float fogDistance = oFog.x;\n"
        "        uint fm = (vflags >> %u) & 7u;\n"
        "        float fogFactor = 0.0;\n"
        "        float inf_result = 0.0;\n"
        "        float nan_result = 0.0;\n"
        "        if (fm == 0u || fm == 4u) {\n"
        "            fogFactor = fogParam.x + fogDistance * fogParam.y - 1.0;\n"
        "            inf_result = 1.0;\n"
        "            nan_result = 1.0;\n"
        "        } else if (fm == 1u || fm == 5u) {\n"
        "            fogFactor = fogParam.x + exp2(fogDistance * fogParam.y * "
        "16.0) - 1.5;\n"
        "            inf_result = 1.0;\n"
        "            nan_result = 1.0;\n"
        "        } else if (fm == 3u || fm == 7u) {\n"
        "            fogFactor = fogParam.x + exp2(-fogDistance * fogDistance "
        "* fogParam.y * fogParam.y * 32.0) - 1.5;\n"
        "        }\n"
        "        if (fm >= 4u) {\n"
        "            fogFactor = abs(fogFactor);\n"
        "        }\n"
        "        if (isinf(fogDistance)) {\n"
        "            oFog = vec4(inf_result);\n"
        "        } else {\n"
        "            oFog = clamp(NaNToValue(vec4(fogFactor), nan_result), "
        "-FLOAT_MAX, FLOAT_MAX);\n"
        "        }\n"
        "    }\n"
        "\n"
        "    vtxD0 = clamp(NaNToOne(oD0), 0.0, 1.0);\n"
        "    vtxB0 = clamp(NaNToOne(oB0), 0.0, 1.0);\n"
        "    vtxFog = oFog.x;\n"
        "    vtxT0 = oT0;\n"
        "    vtxT1 = oT1;\n"
        "    vtxT2 = oT2;\n"
        "    vtxT3 = oT3;\n"
        "    oPos.xy = roundScreenCoords(oPos.xy);\n"
        "    oPos.w = clampAwayZeroInf(oPos.w);\n"
        "    vec4 vtxPos = oPos;\n"
        "    oPos.xy = (2.0 * oPos.xy - surfaceSize) / surfaceSize;\n"
        "    oPos.z = oPos.z / clipRange.y;\n"
        "    oPos.xyz *= oPos.w;\n"
        "    vtxPos0 = vtxPos;\n"
        "    vtxPos1 = vtxPos;\n"
        "    vtxPos2 = vtxPos;\n"
        "    triMZ = 0.0;\n"
        "    gl_PointSize = oPts.x * float(u[%u]);\n"
        "    if ((vflags & %uu) != 0u) {\n"
        "        vtxD1 = clamp(NaNToOne(oD1), 0.0, 1.0);\n"
        "        vtxB1 = clamp(NaNToOne(oB1), 0.0, 1.0);\n"
        "        if ((vflags & %uu) != 0u) {\n"
        "            vtxD1.a = 1.0;\n"
        "            vtxB1.a = 1.0;\n"
        "        }\n"
        "    } else {\n"
        "        vtxD1 = vec4(0.0, 0.0, 0.0, 1.0);\n"
        "        vtxB1 = vec4(0.0, 0.0, 0.0, 1.0);\n"
        "    }\n"
        "    gl_Position = oPos;\n"
        "}\n",
        INTERP_CFG_VSH_FLAGS, INTERP_VSH_FLAG_POINT_PARAMS,
        INTERP_CFG_VSH_POINT_SIZE, INTERP_VSH_FLAG_FOG_ENABLE,
        INTERP_VSH_FOG_MODE_SHIFT, INTERP_CFG_VSH_SURFACE_SCALE,
        INTERP_VSH_FLAG_SPECULAR_ENABLE, INTERP_VSH_FLAG_IGNORE_SPEC_ALPHA);

    return out;
}

MString *pgraph_glsl_gen_interp_psh(const GenInterpGlslOptions *opts)
{
    MString *out = mstring_new();
    mstring_append_fmt(out, "#version 450\n\n");

    mstring_append_fmt(
        out,
        "layout(binding = %d, std430) readonly buffer InterpPshConfig {\n"
        "    uint u[%d];\n"
        "};\n"
        "layout(location = 0) out vec4 fragColor;\n\n",
        opts->config_binding, PGRAPH_INTERP_CFG_WORDS);

    interp_append_uniforms(out, PshUniformInfo, PshUniform__COUNT,
                           "PshUniforms", opts->psh_ubo_binding, false, false);

    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        mstring_append_fmt(
            out, "layout(binding = %d) uniform sampler2D texSamp%d;\n",
            opts->psh_tex_binding + i, i);
    }
    mstring_append(out, "\n");

    pgraph_glsl_get_vtx_header(out, true, opts->smooth_shading, true, false,
                               false);
    mstring_append(out, "\n");

    mstring_append_fmt(
        out,
        "vec4 pi_rV0;\n"
        "vec4 pi_rV1;\n"
        "vec4 pi_rT0;\n"
        "vec4 pi_rT1;\n"
        "vec4 pi_rT2;\n"
        "vec4 pi_rT3;\n"
        "vec4 pi_rR0;\n"
        "vec4 pi_rR1;\n"
        "vec4 pi_rFog;\n"
        "\n"
        "vec3 pi_mod3(vec3 x, uint mod)\n"
        "{\n"
        "    switch (mod & 0xE0u) {\n"
        "    case 0x00u: return max(x, 0.0);\n"
        "    case 0x20u: return 1.0 - clamp(x, 0.0, 1.0);\n"
        "    case 0x40u: return 2.0 * max(x, 0.0) - 1.0;\n"
        "    case 0x60u: return -2.0 * max(x, 0.0) + 1.0;\n"
        "    case 0x80u: return max(x, 0.0) - 0.5;\n"
        "    case 0xA0u: return -max(x, 0.0) + 0.5;\n"
        "    case 0xC0u: return x;\n"
        "    default: return -x;\n"
        "    }\n"
        "}\n"
        "\n"
        "float pi_mod1(float x, uint mod)\n"
        "{\n"
        "    switch (mod & 0xE0u) {\n"
        "    case 0x00u: return max(x, 0.0);\n"
        "    case 0x20u: return 1.0 - clamp(x, 0.0, 1.0);\n"
        "    case 0x40u: return 2.0 * max(x, 0.0) - 1.0;\n"
        "    case 0x60u: return -2.0 * max(x, 0.0) + 1.0;\n"
        "    case 0x80u: return max(x, 0.0) - 0.5;\n"
        "    case 0xA0u: return -max(x, 0.0) + 0.5;\n"
        "    case 0xC0u: return x;\n"
        "    default: return -x;\n"
        "    }\n"
        "}\n"
        "\n"
        "vec3 pi_map3(vec3 x, uint mapping)\n"
        "{\n"
        "    uint m = mapping & 0x38u;\n"
        "    if (m == 0x08u) return x - 0.5;\n"
        "    if (m == 0x10u) return x * 2.0;\n"
        "    if (m == 0x18u) return (x - 0.5) * 2.0;\n"
        "    if (m == 0x20u) return x * 4.0;\n"
        "    if (m == 0x30u) return x / 2.0;\n"
        "    return x;\n"
        "}\n"
        "\n"
        "float pi_map1(float x, uint mapping)\n"
        "{\n"
        "    uint m = mapping & 0x38u;\n"
        "    if (m == 0x08u) return x - 0.5;\n"
        "    if (m == 0x10u) return x * 2.0;\n"
        "    if (m == 0x18u) return (x - 0.5) * 2.0;\n"
        "    if (m == 0x20u) return x * 4.0;\n"
        "    if (m == 0x30u) return x / 2.0;\n"
        "    return x;\n"
        "}\n"
        "\n"
        "float pi_clamp_lo(uint dst)\n"
        "{\n"
        "    return (dst == 12u || dst == 13u) ? -1.0 : 0.0;\n"
        "}\n"
        "\n"
        "float pi_clamp_hi(uint dst)\n"
        "{\n"
        "    return 1.0;\n"
        "}\n"
        "\n"
        "vec4 pi_reg_nested(uint r, uint stage, bool fin)\n"
        "{\n"
        "    switch (r & 15u) {\n"
        "    case 1u: {\n"
        "        uint ctl = u[%u];\n"
        "        uint idx = (fin || (ctl & 0x1000u) != 0u) ? stage : 0u;\n"
        "        return consts[idx * 2u];\n"
        "    }\n"
        "    case 2u: {\n"
        "        uint ctl = u[%u];\n"
        "        uint idx = (fin || (ctl & 0x10000u) != 0u) ? stage : 0u;\n"
        "        return consts[idx * 2u + 1u];\n"
        "    }\n"
        "    case 3u: return pi_rFog;\n"
        "    case 4u: return pi_rV0;\n"
        "    case 5u: return pi_rV1;\n"
        "    case 8u: return pi_rT0;\n"
        "    case 9u: return pi_rT1;\n"
        "    case 10u: return pi_rT2;\n"
        "    case 11u: return pi_rT3;\n"
        "    case 12u: return pi_rR0;\n"
        "    case 13u: return pi_rR1;\n"
        "    case 14u: {\n"
        "        uint f = u[%u] & 0xFFu;\n"
        "        vec3 v1 = ((f & 0x40u) != 0u) ? (1.0 - pi_rV1.rgb) : "
        "pi_rV1.rgb;\n"
        "        vec3 r0 = ((f & 0x20u) != 0u) ? (1.0 - pi_rR0.rgb) : "
        "pi_rR0.rgb;\n"
        "        vec4 s = vec4(v1 + r0, 0.0);\n"
        "        if ((f & 0x80u) != 0u) s = clamp(s, 0.0, 1.0);\n"
        "        return s;\n"
        "    }\n"
        "    default: return vec4(0.0);\n"
        "    }\n"
        "}\n"
        "\n"
        "vec3 pi_in_rgb_nested(uint inb, uint stage, bool fin)\n"
        "{\n"
        "    vec4 g = pi_reg_nested(inb & 15u, stage, fin);\n"
        "    vec3 x = ((inb & 0x10u) != 0u) ? g.aaa : g.rgb;\n"
        "    return pi_mod3(x, inb & 0xE0u);\n"
        "}\n"
        "\n"
        "vec4 pi_reg(uint r, uint stage, bool fin)\n"
        "{\n"
        "    if ((r & 15u) == 15u) {\n"
        "        uint f1 = u[%u];\n"
        "        vec3 e = pi_in_rgb_nested((f1 >> 24) & 0xFFu, 8u, true);\n"
        "        vec3 f = pi_in_rgb_nested((f1 >> 16) & 0xFFu, 8u, true);\n"
        "        return vec4(e * f, 0.0);\n"
        "    }\n"
        "    return pi_reg_nested(r, stage, fin);\n"
        "}\n"
        "\n"
        "vec3 pi_in_rgb(uint inb, uint stage, bool fin)\n"
        "{\n"
        "    vec4 g = pi_reg(inb & 15u, stage, fin);\n"
        "    vec3 x = ((inb & 0x10u) != 0u) ? g.aaa : g.rgb;\n"
        "    return pi_mod3(x, inb & 0xE0u);\n"
        "}\n"
        "\n"
        "float pi_in_alpha(uint inb, uint stage, bool fin)\n"
        "{\n"
        "    vec4 g = pi_reg(inb & 15u, stage, fin);\n"
        "    float x = ((inb & 0x10u) != 0u) ? g.a : g.b;\n"
        "    return pi_mod1(x, inb & 0xE0u);\n"
        "}\n"
        "\n"
        "void pi_wr3(uint dst, vec3 v)\n"
        "{\n"
        "    switch (dst & 15u) {\n"
        "    case 4u: pi_rV0.rgb = v; break;\n"
        "    case 5u: pi_rV1.rgb = v; break;\n"
        "    case 8u: pi_rT0.rgb = v; break;\n"
        "    case 9u: pi_rT1.rgb = v; break;\n"
        "    case 10u: pi_rT2.rgb = v; break;\n"
        "    case 11u: pi_rT3.rgb = v; break;\n"
        "    case 12u: pi_rR0.rgb = v; break;\n"
        "    case 13u: pi_rR1.rgb = v; break;\n"
        "    default: break;\n"
        "    }\n"
        "}\n"
        "\n"
        "void pi_wr1(uint dst, float v)\n"
        "{\n"
        "    switch (dst & 15u) {\n"
        "    case 4u: pi_rV0.a = v; break;\n"
        "    case 5u: pi_rV1.a = v; break;\n"
        "    case 8u: pi_rT0.a = v; break;\n"
        "    case 9u: pi_rT1.a = v; break;\n"
        "    case 10u: pi_rT2.a = v; break;\n"
        "    case 11u: pi_rT3.a = v; break;\n"
        "    case 12u: pi_rR0.a = v; break;\n"
        "    case 13u: pi_rR1.a = v; break;\n"
        "    default: break;\n"
        "    }\n"
        "}\n"
        "\n"
        "void pi_stage(uint s)\n"
        "{\n"
        "    uint ctl = u[%u];\n"
        "    uint ri = u[%uu + s];\n"
        "    uint ro = u[%uu + s];\n"
        "    uint ai = u[%uu + s];\n"
        "    uint ao = u[%uu + s];\n"
        "    vec3 ra = pi_in_rgb((ri >> 24) & 0xFFu, s, false);\n"
        "    vec3 rb = pi_in_rgb((ri >> 16) & 0xFFu, s, false);\n"
        "    vec3 rc = pi_in_rgb((ri >> 8) & 0xFFu, s, false);\n"
        "    vec3 rd = pi_in_rgb(ri & 0xFFu, s, false);\n"
        "    uint rcdDst = ro & 15u;\n"
        "    uint rabDst = (ro >> 4) & 15u;\n"
        "    uint rmxDst = (ro >> 8) & 15u;\n"
        "    uint rflags = ro >> 12;\n"
        "    uint rcdOp = rflags & 1u;\n"
        "    uint rabOp = rflags & 2u;\n"
        "    uint rmxOp = rflags & 4u;\n"
        "    uint rmap = rflags & 0x38u;\n"
        "    bool rabBlue = (rflags & 0x80u) != 0u;\n"
        "    bool rcdBlue = (rflags & 0x40u) != 0u;\n"
        "    vec3 rrawAb = rabOp != 0u ? vec3(dot(ra, rb)) : ra * rb;\n"
        "    vec3 rrawCd = rcdOp != 0u ? vec3(dot(rc, rd)) : rc * rd;\n"
        "    vec3 rab = clamp(pi_map3(rrawAb, rmap), pi_clamp_lo(rabDst), "
        "pi_clamp_hi(rabDst));\n"
        "    vec3 rcd = clamp(pi_map3(rrawCd, rmap), pi_clamp_lo(rcdDst), "
        "pi_clamp_hi(rcdDst));\n"
        "    vec3 rrawMx;\n"
        "    if (rmxOp == 0u) {\n"
        "        rrawMx = rrawAb + rrawCd;\n"
        "    } else {\n"
        "        bool cond = (ctl & 0x100u) != 0u ? (pi_rR0.a >= 0.5) : "
        "((uint(pi_rR0.a * 255.0) & 1u) == 1u);\n"
        "        rrawMx = cond ? rrawCd : rrawAb;\n"
        "    }\n"
        "    vec3 rmx = clamp(pi_map3(rrawMx, rmap), pi_clamp_lo(rmxDst), "
        "pi_clamp_hi(rmxDst));\n"
        "\n"
        "    float aa = pi_in_alpha((ai >> 24) & 0xFFu, s, false);\n"
        "    float ab = pi_in_alpha((ai >> 16) & 0xFFu, s, false);\n"
        "    float ac = pi_in_alpha((ai >> 8) & 0xFFu, s, false);\n"
        "    float ad = pi_in_alpha(ai & 0xFFu, s, false);\n"
        "    uint acdDst = ao & 15u;\n"
        "    uint aabDst = (ao >> 4) & 15u;\n"
        "    uint amxDst = (ao >> 8) & 15u;\n"
        "    uint aflags = ao >> 12;\n"
        "    uint amap = aflags & 0x38u;\n"
        "    float arawAb = aa * ab;\n"
        "    float arawCd = ac * ad;\n"
        "    float aab = clamp(pi_map1(arawAb, amap), pi_clamp_lo(aabDst), "
        "pi_clamp_hi(aabDst));\n"
        "    float acd = clamp(pi_map1(arawCd, amap), pi_clamp_lo(acdDst), "
        "pi_clamp_hi(acdDst));\n"
        "    float arawMx;\n"
        "    if ((aflags & 4u) == 0u) {\n"
        "        arawMx = arawAb + arawCd;\n"
        "    } else {\n"
        "        bool cond = (ctl & 0x100u) != 0u ? (pi_rR0.a >= 0.5) : "
        "((uint(pi_rR0.a * 255.0) & 1u) == 1u);\n"
        "        arawMx = cond ? arawCd : arawAb;\n"
        "    }\n"
        "    float amx = clamp(pi_map1(arawMx, amap), pi_clamp_lo(amxDst), "
        "pi_clamp_hi(amxDst));\n"
        "\n"
        "    if (rabDst != 0u) {\n"
        "        pi_wr3(rabDst, rab);\n"
        "        if (rabBlue) pi_wr1(rabDst, rab.b);\n"
        "    }\n"
        "    if (rcdDst != 0u) {\n"
        "        pi_wr3(rcdDst, rcd);\n"
        "        if (rcdBlue) pi_wr1(rcdDst, rcd.b);\n"
        "    }\n"
        "    if (rmxDst != 0u) pi_wr3(rmxDst, rmx);\n"
        "    if (aabDst != 0u) pi_wr1(aabDst, aab);\n"
        "    if (acdDst != 0u) pi_wr1(acdDst, acd);\n"
        "    if (amxDst != 0u) pi_wr1(amxDst, amx);\n"
        "}\n"
        "\n",
        INTERP_CFG_PSH_COMBINER_CTL, INTERP_CFG_PSH_COMBINER_CTL,
        INTERP_CFG_PSH_FINAL_INPUTS_1, INTERP_CFG_PSH_FINAL_INPUTS_1,
        INTERP_CFG_PSH_COMBINER_CTL, INTERP_CFG_PSH_RGB_INPUTS,
        INTERP_CFG_PSH_RGB_OUTPUTS, INTERP_CFG_PSH_ALPHA_INPUTS,
        INTERP_CFG_PSH_ALPHA_OUTPUTS);

    /* Color key comparator, texture swizzle and texture stage helper. */
    mstring_append_fmt(
        out,
        "bool pi_check_key(vec4 texel, uint color_key, uint skin)\n"
        "{\n"
        "    uvec4 c = uvec4(texel * 255.0 + 0.5);\n"
        "    uint color = (c.a << 24) | (c.r << 16) | (c.g << 8) | c.b;\n"
        "    return (color & skin) == (color_key & skin);\n"
        "}\n"
        "\n"
        "float pi_swz_comp(vec4 v, uint c)\n"
        "{\n"
        "    if (c == 0u) return v.r;\n"
        "    if (c == 1u) return v.g;\n"
        "    if (c == 2u) return v.b;\n"
        "    if (c == 3u) return v.a;\n"
        "    if (c == 4u) return 1.0;\n"
        "    return 0.0;\n"
        "}\n"
        "\n"
        "vec4 pi_swizzle(vec4 v, uint sw)\n"
        "{\n"
        "    return vec4(pi_swz_comp(v, sw & 0xFu),\n"
        "                pi_swz_comp(v, (sw >> 4) & 0xFu),\n"
        "                pi_swz_comp(v, (sw >> 8) & 0xFu),\n"
        "                pi_swz_comp(v, (sw >> 12) & 0xFu));\n"
        "}\n"
        "\n"
        "vec4 pi_tex_stage(sampler2D samp, uint s, vec4 tc, inout bool kill)\n"
        "{\n"
        "    uint mode = (u[%u] >> (5u * s)) & 0x1Fu;\n"
        "    uint sf = u[%uu + s];\n"
        "    if (mode == 0u) return vec4(0.0, 0.0, 0.0, 1.0);\n"
        "    if (mode == 4u) return clamp(tc, 0.0, 1.0);\n"
        "    if (mode == 5u) {\n"
        "        uint cmp = (u[%u] >> (4u * s)) & 0xFu;\n"
        "        bvec4 c = notEqual(uvec4(cmp & 1u, cmp & 2u, cmp & 4u, cmp & "
        "8u), uvec4(0u));\n"
        "        bvec4 ge = greaterThanEqual(tc, vec4(0.0));\n"
        "        if (any(equal(c, ge))) kill = true;\n"
        "        return vec4(0.0);\n"
        "    }\n"
        "    float bl0 = uintBitsToFloat(u[%uu + s * 3u]);\n"
        "    bool border = bl0 != 0.0;\n"
        "    if (border) {\n"
        "        vec3 ls = vec3(uintBitsToFloat(u[%uu + s * 3u]),\n"
        "                       uintBitsToFloat(u[%uu + s * 3u + 1u]),\n"
        "                       uintBitsToFloat(u[%uu + s * 3u + 2u]));\n"
        "        vec3 inv = vec3(uintBitsToFloat(u[%uu + s * 3u]),\n"
        "                        uintBitsToFloat(u[%uu + s * 3u + 1u]),\n"
        "                        uintBitsToFloat(u[%uu + s * 3u + 2u]));\n"
        "        tc.xyz = (tc.xyz * ls + vec3(4.0, 4.0, 4.0)) * inv;\n"
        "    }\n"
        "    vec3 proj = vec3(tc.x, tc.y, tc.w);\n"
        "    vec3 coord = proj;\n"
        "    if ((sf & %uu) != 0u) {\n"
        "        vec2 sz = vec2(textureSize(samp, 0));\n"
        "        coord = vec3(proj.xy * vec2(texScale[s]) / sz, proj.z);\n"
        "    }\n"
        "    vec4 t = textureProj(samp, coord);\n"
        "    bool clamp_any = (sf & (4u | 8u | 16u)) != 0u;\n"
        "    bool linear_any = (sf & (%uu | %uu)) != 0u;\n"
        "    if (clamp_any && linear_any && (sf & %uu) == 0u && !border) {\n"
        "        bool mag_lin = (sf & %uu) != 0u;\n"
        "        bool min_lin = (sf & %uu) != 0u;\n"
        "        vec2 uv = tc.xy / tc.w;\n"
        "        vec2 size = vec2(textureSize(samp, 0));\n"
        "        vec2 deriv = fwidth(uv * size);\n"
        "        float linear = max(deriv.x, deriv.y) < 1.0 ? (mag_lin ? 1.0 : "
        "0.0) : (min_lin ? 1.0 : 0.0);\n"
        "        vec2 c = clamp(uv, 0.0, 1.0) * size;\n"
        "        vec2 w = max(step(c, vec2(0.5)) * (vec2(0.5) - c),\n"
        "                     step(size - vec2(0.5), c) * (c - (size - "
        "vec2(0.5))));\n"
        "        w *= vec2((sf & %uu) != 0u ? 1.0 : 0.0, (sf & %uu) != 0u ? "
        "1.0 : 0.0) * linear;\n"
        "        t = mix(t, borderColor[s], 1.0 - (1.0 - w.x) * (1.0 - w.y));\n"
        "    }\n"
        "    uint sw = u[%uu + s];\n"
        "    if (sw != 0x3210u) t = pi_swizzle(t, sw);\n"
        "    if ((sf & %uu) != 0u && t.a == 0.0) kill = true;\n"
        "    uint ko = (sf >> %u) & 3u;\n"
        "    if (ko != 0u) {\n"
        "        if (pi_check_key(t, colorKey[s], colorKeyMask[s])) {\n"
        "            if (ko == 1u) t.a = 0.0;\n"
        "            else if (ko == 2u) t = vec4(0.0);\n"
        "            else kill = true;\n"
        "        }\n"
        "    }\n"
        "    return t;\n"
        "}\n"
        "\n",
        INTERP_CFG_PSH_STAGE_PROG, INTERP_CFG_PSH_STAGE_FLAGS,
        INTERP_CFG_PSH_COMPARE_MODE, INTERP_CFG_PSH_BORDER_LOGICAL,
        INTERP_CFG_PSH_BORDER_LOGICAL, INTERP_CFG_PSH_BORDER_LOGICAL,
        INTERP_CFG_PSH_BORDER_LOGICAL, INTERP_CFG_PSH_BORDER_INV,
        INTERP_CFG_PSH_BORDER_INV, INTERP_CFG_PSH_BORDER_INV,
        INTERP_STAGE_FLAG_RECT_TEX, INTERP_STAGE_FLAG_MAG_LINEAR,
        INTERP_STAGE_FLAG_MIN_LINEAR, INTERP_STAGE_FLAG_RECT_TEX,
        INTERP_STAGE_FLAG_MAG_LINEAR, INTERP_STAGE_FLAG_MIN_LINEAR,
        INTERP_STAGE_FLAG_CLAMP_OGL_U, INTERP_STAGE_FLAG_CLAMP_OGL_V,
        INTERP_CFG_PSH_TEX_SWIZZLE, INTERP_STAGE_FLAG_ALPHAKILL,
        INTERP_STAGE_COLORKEY_SHIFT);

    mstring_append_fmt(out,
                       "void main()\n"
                       "{\n"
                       "    uint pflags = u[%u];\n"
                       "    vec2 coord = gl_FragCoord.xy - 0.5;\n",
                       INTERP_CFG_PSH_FLAGS);
    mstring_append_fmt(
        out,
        "    if ((pflags & %uu) != 0u) {\n"
        "        for (int i = 0; i < 8; i++) {\n"
        "            bool outside = any(bvec4(\n"
        "                lessThan(coord, vec2(clipRegion[i].xy)),\n"
        "                greaterThanEqual(coord, vec2(clipRegion[i].zw))));\n"
        "            if (!outside) discard;\n"
        "        }\n"
        "    } else {\n"
        "        bool clipContained = false;\n"
        "        for (int i = 0; i < 8; i++) {\n"
        "            bool outside = any(bvec4(\n"
        "                lessThan(coord, vec2(clipRegion[i].xy)),\n"
        "                greaterThanEqual(coord, vec2(clipRegion[i].zw))));\n"
        "            if (!outside) { clipContained = true; break; }\n"
        "        }\n"
        "        if (!clipContained) discard;\n"
        "    }\n"
        "\n"
        "    float zslope = max(abs(dFdx(gl_FragCoord.z)) * "
        "float(surfaceScale.x),\n"
        "                       abs(dFdy(gl_FragCoord.z)) * "
        "float(surfaceScale.y)) * clipRange.y;\n"
        "    float zvalue = gl_FragCoord.z * clipRange.y + depthOffset + "
        "depthFactor * zslope;\n",
        INTERP_PSH_FLAG_WINDOW_CLIP_EXCLUSIVE);
    mstring_append_fmt(
        out,
        "    if ((pflags & %uu) != 0u) {\n"
        "        if (zvalue < clipRange.z || clipRange.w < zvalue) discard;\n"
        "    } else {\n"
        "        zvalue = clamp(zvalue, clipRange.z, clipRange.w);\n"
        "    }\n"
        "\n"
        "    bool two_side = (pflags & %uu) != 0u;\n"
        "    vec4 pD0 = two_side ? (gl_FrontFacing ? vtxD0 : vtxB0) : vtxD0;\n"
        "    vec4 pD1 = two_side ? (gl_FrontFacing ? vtxD1 : vtxB1) : vtxD1;\n"
        "    pi_rFog = vec4(fogColor.rgb, clamp(vtxFog, 0.0, 1.0));\n"
        "    vec4 pT0 = vtxT0;\n"
        "    vec4 pT1 = vtxT1;\n"
        "    vec4 pT2 = vtxT2;\n"
        "    vec4 pT3;\n"
        "    if ((pflags & %uu) != 0u) {\n"
        "        pT3 = vec4(gl_PointCoord.x, 1.0 - gl_PointCoord.y, 1.0, "
        "1.0);\n"
        "    } else {\n"
        "        pT3 = vtxT3;\n"
        "    }\n"
        "    bool kill = false;\n"
        "    vec4 t0 = pi_tex_stage(texSamp0, 0u, pT0, kill);\n"
        "    vec4 t1 = pi_tex_stage(texSamp1, 1u, pT1, kill);\n"
        "    vec4 t2 = pi_tex_stage(texSamp2, 2u, pT2, kill);\n"
        "    vec4 t3 = pi_tex_stage(texSamp3, 3u, pT3, kill);\n"
        "    if (kill) discard;\n"
        "    pi_rV0 = pD0;\n"
        "    pi_rV1 = pD1;\n"
        "    pi_rT0 = t0;\n"
        "    pi_rT1 = t1;\n"
        "    pi_rT2 = t2;\n"
        "    pi_rT3 = t3;\n"
        "    pi_rR0 = vec4(0.0);\n"
        "    pi_rR1 = vec4(0.0);\n"
        "    if ((u[%u] & 0x1Fu) != 0u) pi_rR0.a = pi_rT0.a;\n"
        "    else pi_rR0.a = 1.0;\n"
        "    uint nstages = min(u[%u] & 0xFFu, 8u);\n"
        "    for (uint s = 0u; s < nstages; s++) pi_stage(s);\n"
        "\n"
        "    uint final0 = u[%u];\n"
        "    uint final1 = u[%u];\n"
        "    if (final0 != 0u || final1 != 0u) {\n"
        "        vec3 fa = pi_in_rgb((final0 >> 24) & 0xFFu, 8u, true);\n"
        "        vec3 fb = pi_in_rgb((final0 >> 16) & 0xFFu, 8u, true);\n"
        "        vec3 fc = pi_in_rgb((final0 >> 8) & 0xFFu, 8u, true);\n"
        "        vec3 fd = pi_in_rgb(final0 & 0xFFu, 8u, true);\n"
        "        fragColor.rgb = fd + mix(fc, fb, fa);\n"
        "        fragColor.a = pi_in_alpha((final1 >> 8) & 0xFFu, 8u, true);\n"
        "    } else {\n"
        "        fragColor = vec4(0.0);\n"
        "    }\n"
        "\n"
        "    uint af = (pflags & %uu) != 0u ? ((pflags & %uu) >> %u) : 7u;\n"
        "    if (af != 7u) {\n"
        "        if (af == 0u) {\n"
        "            discard;\n"
        "        } else {\n"
        "            int fragAlpha = int(round(fragColor.a * 255.0));\n"
        "            bool ok = af == 1u ? fragAlpha < alphaRef :\n"
        "                      af == 2u ? fragAlpha == alphaRef :\n"
        "                      af == 3u ? fragAlpha <= alphaRef :\n"
        "                      af == 4u ? fragAlpha > alphaRef :\n"
        "                      af == 5u ? fragAlpha != alphaRef :\n"
        "                                 fragAlpha >= alphaRef;\n"
        "            if (!ok) discard;\n"
        "        }\n"
        "    }\n"
        "\n"
        "    uint df = u[%u];\n"
        "    if (df == %du) {\n"
        "        gl_FragDepth = floor(zvalue) / 65535.0;\n"
        "    } else if (df == %du) {\n"
        "        gl_FragDepth = uintBitsToFloat(floatBitsToUint(floor(zvalue) "
        "/ 16777216.0) + 1u);\n"
        "    } else {\n"
        "        gl_FragDepth = zvalue / clipRange.y;\n"
        "    }\n"
        "}\n",
        INTERP_PSH_FLAG_DEPTH_CLIPPING, INTERP_PSH_FLAG_LIGHT_TWO_SIDE,
        INTERP_PSH_FLAG_POINT_SPRITE, INTERP_CFG_PSH_STAGE_PROG,
        INTERP_CFG_PSH_COMBINER_CTL, INTERP_CFG_PSH_FINAL_INPUTS_0,
        INTERP_CFG_PSH_FINAL_INPUTS_1, INTERP_PSH_FLAG_ALPHA_TEST,
        INTERP_PSH_ALPHA_FUNC_MASK, INTERP_PSH_ALPHA_FUNC_SHIFT,
        INTERP_CFG_PSH_DEPTH_FORMAT, DEPTH_FORMAT_D16, DEPTH_FORMAT_D24);

    return out;
}
