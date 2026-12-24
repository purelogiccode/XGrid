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

#ifndef HW_XBOX_NV2A_PGRAPH_GLSL_INTERP_H
#define HW_XBOX_NV2A_PGRAPH_GLSL_INTERP_H

#include "qemu/osdep.h"
#include "qemu/mstring.h"
#include "hw/xbox/nv2a/nv2a_regs.h"
#include "shaders.h"

#define PGRAPH_INTERP_CFG_BINDING 6
#define PGRAPH_INTERP_MAX_STEPS NV2A_MAX_TRANSFORM_PROGRAM_LENGTH
#define PGRAPH_INTERP_VSH_STEP_WORDS 12
#define PGRAPH_INTERP_CFG_VSH_STEPS_AT 96
#define PGRAPH_INTERP_CFG_WORDS       \
    (PGRAPH_INTERP_CFG_VSH_STEPS_AT + \
     PGRAPH_INTERP_MAX_STEPS * PGRAPH_INTERP_VSH_STEP_WORDS)

/* Header words */
#define INTERP_CFG_VSH_FLAGS 0
#define INTERP_CFG_VSH_SURFACE_SCALE 1
#define INTERP_CFG_VSH_POINT_SIZE 2
#define INTERP_CFG_VSH_UNIFORM_ATTRS 3
#define INTERP_CFG_VSH_SWIZZLE_ATTRS 4
#define INTERP_CFG_VSH_PROGRAM_LENGTH 5

#define INTERP_CFG_PSH_FLAGS 8
#define INTERP_CFG_PSH_COMBINER_CTL 9
#define INTERP_CFG_PSH_STAGE_PROG 10
#define INTERP_CFG_PSH_FINAL_INPUTS_0 11
#define INTERP_CFG_PSH_FINAL_INPUTS_1 12
#define INTERP_CFG_PSH_DEPTH_FORMAT 13
#define INTERP_CFG_PSH_COMPARE_MODE 14

#define INTERP_CFG_PSH_RGB_INPUTS 16
#define INTERP_CFG_PSH_RGB_OUTPUTS 24
#define INTERP_CFG_PSH_ALPHA_INPUTS 32
#define INTERP_CFG_PSH_ALPHA_OUTPUTS 40
#define INTERP_CFG_PSH_STAGE_FLAGS 48
#define INTERP_CFG_PSH_TEX_SWIZZLE 52
#define INTERP_CFG_PSH_BORDER_LOGICAL 56
#define INTERP_CFG_PSH_BORDER_INV 68

/* Vertex shader flags */
#define INTERP_VSH_FLAG_FOG_ENABLE (1u << 0)
#define INTERP_VSH_FLAG_SPECULAR_ENABLE (1u << 1)
#define INTERP_VSH_FLAG_IGNORE_SPEC_ALPHA (1u << 2)
#define INTERP_VSH_FLAG_POINT_PARAMS (1u << 3)
#define INTERP_VSH_FOG_MODE_SHIFT 4
#define INTERP_VSH_FOG_MODE_MASK (7u << INTERP_VSH_FOG_MODE_SHIFT)

/* Pixel shader flags */
#define INTERP_PSH_FLAG_ALPHA_TEST (1u << 0)
#define INTERP_PSH_ALPHA_FUNC_SHIFT 1
#define INTERP_PSH_ALPHA_FUNC_MASK (7u << INTERP_PSH_ALPHA_FUNC_SHIFT)
#define INTERP_PSH_FLAG_DEPTH_CLIPPING (1u << 4)
#define INTERP_PSH_FLAG_WINDOW_CLIP_EXCLUSIVE (1u << 5)
#define INTERP_PSH_FLAG_LIGHT_TWO_SIDE (1u << 6)
#define INTERP_PSH_FLAG_POINT_SPRITE (1u << 7)
#define INTERP_PSH_FLAG_Z_PERSPECTIVE (1u << 8)

/* Per texture stage flags */
#define INTERP_STAGE_FLAG_RECT_TEX (1u << 0)
#define INTERP_STAGE_FLAG_ALPHAKILL (1u << 1)
#define INTERP_STAGE_COLORKEY_SHIFT 2
#define INTERP_STAGE_COLORKEY_MASK (3u << INTERP_STAGE_COLORKEY_SHIFT)
#define INTERP_STAGE_FLAG_CLAMP_OGL_U (1u << 4)
#define INTERP_STAGE_FLAG_CLAMP_OGL_V (1u << 5)
#define INTERP_STAGE_FLAG_CLAMP_OGL_P (1u << 6)
#define INTERP_STAGE_FLAG_MAG_LINEAR (1u << 7)
#define INTERP_STAGE_FLAG_MIN_LINEAR (1u << 8)

/* Decoded vertex program step words */
#define INTERP_STEP_WORD_OPCODES 0
#define INTERP_STEP_WORD_IN_A 1
#define INTERP_STEP_WORD_IN_B 2
#define INTERP_STEP_WORD_IN_C 3
#define INTERP_STEP_WORD_MAC_OUT 4
#define INTERP_STEP_WORD_MAC_REG 5
#define INTERP_STEP_WORD_ILU_OUT 6
#define INTERP_STEP_WORD_ILU_REG 7

#define INTERP_STEP_MAC_OP_MASK 0x1Fu
#define INTERP_STEP_ILU_OP_SHIFT 5
#define INTERP_STEP_ILU_OP_MASK (0x1Fu << INTERP_STEP_ILU_OP_SHIFT)
#define INTERP_STEP_FLAG_MAC_PAIRED (1u << 10)
#define INTERP_STEP_FLAG_MAC_OUT_VALID (1u << 11)
#define INTERP_STEP_FLAG_MAC_OUT_DEFER (1u << 12)
#define INTERP_STEP_FLAG_MAC_REG_VALID (1u << 13)
#define INTERP_STEP_FLAG_ILU_OUT_VALID (1u << 14)
#define INTERP_STEP_FLAG_ILU_OUT_DEFER (1u << 15)
#define INTERP_STEP_FLAG_ILU_REG_VALID (1u << 16)

/* Decoded vertex input word */
#define INTERP_IN_MUX_SHIFT 0
#define INTERP_IN_MUX_MASK 3u
#define INTERP_IN_INDEX_SHIFT 2
#define INTERP_IN_INDEX_MASK (0xFFu << INTERP_IN_INDEX_SHIFT)
#define INTERP_IN_SWIZZLE_SHIFT 10
#define INTERP_IN_SWIZZLE_MASK (0xFFu << INTERP_IN_SWIZZLE_SHIFT)
#define INTERP_IN_FLAG_NEG (1u << 18)
#define INTERP_IN_FLAG_REL (1u << 19)

typedef struct GenInterpGlslOptions {
    bool smooth_shading;
    bool use_push_constants;
    int vsh_ubo_binding;
    int psh_ubo_binding;
    int psh_tex_binding;
    int config_binding;
} GenInterpGlslOptions;

bool pgraph_glsl_interp_can_use(const ShaderState *state);
bool pgraph_glsl_interp_build_config(const ShaderState *state,
                                     bool use_push_constants, uint32_t *config,
                                     size_t config_words);
MString *pgraph_glsl_gen_interp_vsh(const GenInterpGlslOptions *opts);
MString *pgraph_glsl_gen_interp_psh(const GenInterpGlslOptions *opts);

#endif
