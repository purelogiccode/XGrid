/*
 * Geforce NV2A PGRAPH GLSL Shader Generator
 *
 * Copyright (c) 2014 Jannik Vogel
 * Copyright (c) 2012 espes
 * Copyright (c) 2025 Matt Borgerson
 *
 * Based on:
 * Cxbx, VertexShader.cpp
 * Copyright (c) 2004 Aaron Robinson <caustik@caustik.com>
 *                    Kingofc <kingofc@freenet.de>
 * Dxbx, uPushBuffer.pas
 * Copyright (c) 2007 Shadow_tj, PatrickvL
 *
 * This program is free software; you can redistribute it and/or
 * modify it under the terms of the GNU General Public License as
 * published by the Free Software Foundation; either version 2 or
 * (at your option) version 3 of the License.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program; if not, see <http://www.gnu.org/licenses/>.
 */

#include "qemu/osdep.h"

#include <stdio.h>
#include <string.h>
#include <stdbool.h>
#include <assert.h>

#include "common.h"
#include "vsh.h"
#include "vsh-prog.h"

typedef struct VshFieldMapping {
    VshFieldName field_name;
    uint8_t subtoken;
    uint8_t start_bit;
    uint8_t bit_length;
} VshFieldMapping;

static const VshFieldMapping field_mapping[] = {
    // Field Name         DWORD BitPos BitSize
    {  FLD_ILU,              1,   25,     3 },
    {  FLD_MAC,              1,   21,     4 },
    {  FLD_CONST,            1,   13,     8 },
    {  FLD_V,                1,    9,     4 },
    // INPUT A
    {  FLD_A_NEG,            1,    8,     1 },
    {  FLD_A_SWZ_X,          1,    6,     2 },
    {  FLD_A_SWZ_Y,          1,    4,     2 },
    {  FLD_A_SWZ_Z,          1,    2,     2 },
    {  FLD_A_SWZ_W,          1,    0,     2 },
    {  FLD_A_R,              2,   28,     4 },
    {  FLD_A_MUX,            2,   26,     2 },
    // INPUT B
    {  FLD_B_NEG,            2,   25,     1 },
    {  FLD_B_SWZ_X,          2,   23,     2 },
    {  FLD_B_SWZ_Y,          2,   21,     2 },
    {  FLD_B_SWZ_Z,          2,   19,     2 },
    {  FLD_B_SWZ_W,          2,   17,     2 },
    {  FLD_B_R,              2,   13,     4 },
    {  FLD_B_MUX,            2,   11,     2 },
    // INPUT C
    {  FLD_C_NEG,            2,   10,     1 },
    {  FLD_C_SWZ_X,          2,    8,     2 },
    {  FLD_C_SWZ_Y,          2,    6,     2 },
    {  FLD_C_SWZ_Z,          2,    4,     2 },
    {  FLD_C_SWZ_W,          2,    2,     2 },
    {  FLD_C_R_HIGH,         2,    0,     2 },
    {  FLD_C_R_LOW,          3,   30,     2 },
    {  FLD_C_MUX,            3,   28,     2 },
    // Output
    {  FLD_OUT_MAC_MASK,     3,   24,     4 },
    {  FLD_OUT_R,            3,   20,     4 },
    {  FLD_OUT_ILU_MASK,     3,   16,     4 },
    {  FLD_OUT_O_MASK,       3,   12,     4 },
    {  FLD_OUT_ORB,          3,   11,     1 },
    {  FLD_OUT_ADDRESS,      3,    3,     8 },
    {  FLD_OUT_MUX,          3,    2,     1 },
    // Other
    {  FLD_A0X,              3,    1,     1 },
    {  FLD_FINAL,            3,    0,     1 }
};

typedef struct VshOpcodeParams {
    bool A;
    bool B;
    bool C;
} VshOpcodeParams;

#if 0
static const VshOpcodeParams ilu_opcode_params[] = {
    /* ILU OP       ParamA ParamB ParamC */
    /* ILU_NOP */ { false, false, false }, // Dxbx note : Unused
    /* ILU_MOV */ { false, false, true  },
    /* ILU_RCP */ { false, false, true  },
    /* ILU_RCC */ { false, false, true  },
    /* ILU_RSQ */ { false, false, true  },
    /* ILU_EXP */ { false, false, true  },
    /* ILU_LOG */ { false, false, true  },
    /* ILU_LIT */ { false, false, true  },
};
#endif

static const VshOpcodeParams mac_opcode_params[] = {
    /* MAC OP      ParamA  ParamB ParamC */
    /* MAC_NOP */ { false, false, false }, // Dxbx note : Unused
    /* MAC_MOV */ { true,  false, false },
    /* MAC_MUL */ { true,  true,  false },
    /* MAC_ADD */ { true,  false, true  },
    /* MAC_MAD */ { true,  true,  true  },
    /* MAC_DP3 */ { true,  true,  false },
    /* MAC_DPH */ { true,  true,  false },
    /* MAC_DP4 */ { true,  true,  false },
    /* MAC_DST */ { true,  true,  false },
    /* MAC_MIN */ { true,  true,  false },
    /* MAC_MAX */ { true,  true,  false },
    /* MAC_SLT */ { true,  true,  false },
    /* MAC_SGE */ { true,  true,  false },
    /* MAC_ARL */ { true,  false, false },
};


static const char* mask_str[] = {
            // xyzw xyzw
    ",",     // 0000 ____
    ",w",   // 0001 ___w
    ",z",   // 0010 __z_
    ",zw",  // 0011 __zw
    ",y",   // 0100 _y__
    ",yw",  // 0101 _y_w
    ",yz",  // 0110 _yz_
    ",yzw", // 0111 _yzw
    ",x",   // 1000 x___
    ",xw",  // 1001 x__w
    ",xz",  // 1010 x_z_
    ",xzw", // 1011 x_zw
    ",xy",  // 1100 xy__
    ",xyw", // 1101 xy_w
    ",xyz", // 1110 xyz_
    ",xyzw" // 1111 xyzw
};

/* Writes to the oFog register apply the most significant masked component to
 * `x`. The remaining values are assigned arbitrarily to fit the 4-component
 * function behavior. */
static const char* fog_mask_str[] = {
    ",",
    ",x",
    ",x",
    ",xy",
    ",x",
    ",xy",
    ",xy",
    ",xyz",
    ",x",
    ",xy",
    ",xy",
    ",xyz",
    ",xy",
    ",xyz",
    ",xyz",
    ",xyzw"
};

/* Note: OpenGL seems to be case-sensitive, and requires upper-case opcodes! */
static const char* mac_opcode[] = {
    "NOP",
    "MOV",
    "MUL",
    "ADD",
    "MAD",
    "DP3",
    "DPH",
    "DP4",
    "DST",
    "MIN",
    "MAX",
    "SLT",
    "SGE",
    "ARL A0.x", // Dxbx note : Alias for "mov a0.x"
};

static const char* ilu_opcode[] = {
    "NOP",
    "MOV",
    "RCP",
    "RCC",
    "RSQ",
    "EXP",
    "LOG",
    "LIT",
};

static bool ilu_force_scalar[] = {
    false,
    false,
    true,
    true,
    true,
    true,
    true,
    false,
};

#define OUTPUT_REG_POS 0
#define OUTPUT_REG_FOG 5

static const char* out_reg_name[] = {
    "oPos",
    "???",
    "???",
    "oD0",
    "oD1",
    "oFog",
    "oPts",
    "oB0",
    "oB1",
    "oT0",
    "oT1",
    "oT2",
    "oT3",
    "???",
    "???",
    "A0.x",
};

// Retrieves a number of bits in the instruction token
static int vsh_get_from_token(const uint32_t *shader_token,
                              uint8_t subtoken,
                              uint8_t start_bit,
                              uint8_t bit_length)
{
    return (shader_token[subtoken] >> start_bit) & ~(0xFFFFFFFF << bit_length);
}

uint8_t vsh_get_field(const uint32_t *shader_token, VshFieldName field_name)
{

    return (uint8_t)(vsh_get_from_token(shader_token,
                                        field_mapping[field_name].subtoken,
                                        field_mapping[field_name].start_bit,
                                        field_mapping[field_name].bit_length));
}

// Converts the C register address to disassembly format
static int16_t convert_c_register(const int16_t c_reg)
{
    int16_t r = ((((c_reg >> 5) & 7) - 3) * 32) + (c_reg & 31);
    r += VSH_D3DSCM_CORRECTION; /* to map -96..95 to 0..191 */
    return r; //FIXME: = c_reg?!
}

static MString *decode_swizzle(const uint32_t *shader_token,
                               VshFieldName swizzle_field)
{
    const char* swizzle_str = "xyzw";
    VshSwizzle x, y, z, w;

    /* some microcode instructions force a scalar value */
    if (swizzle_field == FLD_C_SWZ_X
        && ilu_force_scalar[vsh_get_field(shader_token, FLD_ILU)]) {
        x = y = z = w = vsh_get_field(shader_token, swizzle_field);
    } else {
        x = vsh_get_field(shader_token, swizzle_field++);
        y = vsh_get_field(shader_token, swizzle_field++);
        z = vsh_get_field(shader_token, swizzle_field++);
        w = vsh_get_field(shader_token, swizzle_field);
    }

    if (x == SWIZZLE_X && y == SWIZZLE_Y
        && z == SWIZZLE_Z && w == SWIZZLE_W) {
        /* Don't print the swizzle if it's .xyzw */
        return mstring_from_str(""); // Will turn ".xyzw" into "."
    /* Don't print duplicates */
    } else if (x == y && y == z && z == w) {
        return mstring_from_str((char[]){'.', swizzle_str[x], '\0'});
    } else if (y == z && z == w) {
        return mstring_from_str((char[]){'.',
            swizzle_str[x], swizzle_str[y], '\0'});
    } else if (z == w) {
        return mstring_from_str((char[]){'.',
            swizzle_str[x], swizzle_str[y], swizzle_str[z], '\0'});
    } else {
        return mstring_from_str((char[]){'.',
                                       swizzle_str[x], swizzle_str[y],
                                       swizzle_str[z], swizzle_str[w],
                                       '\0'}); // Normal swizzle mask
    }
}

static MString *decode_opcode_input(const uint32_t *shader_token,
                                    VshParameterType param,
                                    VshFieldName neg_field, int reg_num)
{
    /* This function decodes a vertex shader opcode parameter into a string.
     * Input A, B or C is controlled via the Param and NEG fieldnames,
     * the R-register address for each input is already given by caller. */

    MString *ret_str = mstring_new();
    bool negate = vsh_get_field(shader_token, neg_field) > 0;

    if (negate) {
        mstring_append(ret_str, "_NEG(");
    }

    /* PARAM_R uses the supplied reg_num, but the other two need to be
     * determined */
    char tmp[40];
    switch (param) {
    case PARAM_R:
        snprintf(tmp, sizeof(tmp), "R%d", reg_num);
        break;
    case PARAM_V:
        reg_num = vsh_get_field(shader_token, FLD_V);
        snprintf(tmp, sizeof(tmp), "v%d", reg_num);
        break;
    case PARAM_C:
        reg_num = convert_c_register(vsh_get_field(shader_token, FLD_CONST));
        if (vsh_get_field(shader_token, FLD_A0X) > 0) {
            //FIXME: does this really require the "correction" doe in convert_c_register?!
            snprintf(tmp, sizeof(tmp), "_read_const(A0 + %d)", reg_num);
        } else {
            snprintf(tmp, sizeof(tmp), "c[%d]", reg_num);
        }
        break;
    default:
        fprintf(stderr, "Unknown vs param: 0x%x\n", param);
        assert(!"Unknown vs param");
        break;
    }
    mstring_append(ret_str, tmp);

    {
        /* swizzle bits are next to the neg bit */
        MString *swizzle_str = decode_swizzle(shader_token, neg_field+1);
        mstring_append(ret_str, mstring_get_str(swizzle_str));
        mstring_unref(swizzle_str);
    }

    if (negate) {
        mstring_append(ret_str, ")");
    }

    return ret_str;
}

static MString *decode_opcode(const uint32_t *shader_token,
                              VshOutputMux out_mux, uint32_t mask,
                              const char *opcode, const char *inputs,
                              MString **suffix)
{
    MString *ret = mstring_new();
    int reg_num = vsh_get_field(shader_token, FLD_OUT_R);
    bool use_temp_var = false;
    bool use_temp_opos = false;

    /* Test for paired opcodes (in other words : Are both <> NOP?) */
    if (out_mux == OMUX_MAC
          && vsh_get_field(shader_token, FLD_ILU) != ILU_NOP) {
        use_temp_var = true;
        if (reg_num == 1) {
            /* Ignore paired MAC opcodes that write to R1 */
            mask = 0;
        }
    } else if (out_mux == OMUX_ILU
               && vsh_get_field(shader_token, FLD_MAC) != MAC_NOP) {
        /* Paired ILU opcodes can only write to R1 */
        reg_num = 1;
    }

    const char *write_mask_str = NULL;

    /* See if we must add a muxed opcode too: */
    if (vsh_get_field(shader_token, FLD_OUT_MUX) == out_mux
        /* Only if it's not masked away: */
        && vsh_get_field(shader_token, FLD_OUT_O_MASK) != 0) {

        mstring_append(ret, "  ");
        mstring_append(ret, opcode);
        mstring_append(ret, "(");

        bool write_fog_register = false;
        if (vsh_get_field(shader_token, FLD_OUT_ORB) == OUTPUT_C) {
            assert(!"TODO: Emulate writeable const registers");
            mstring_append_fmt(ret, "c%d",
                               convert_c_register(vsh_get_field(
                                   shader_token, FLD_OUT_ADDRESS)));
        } else {
            int out_reg = vsh_get_field(shader_token, FLD_OUT_ADDRESS) & 0xF;
            if (out_reg == OUTPUT_REG_POS && (use_temp_var || mask)) {
                use_temp_opos = true;
                mstring_append(ret, "_temp_r12");
            } else {
                mstring_append(ret, out_reg_name[out_reg]);
            }
            write_fog_register = out_reg == OUTPUT_REG_FOG;
        }

        int write_mask = vsh_get_field(shader_token, FLD_OUT_O_MASK);
        write_mask_str = write_fog_register ? fog_mask_str[write_mask] : mask_str[write_mask];
        mstring_append(ret, write_mask_str);
        mstring_append(ret, inputs);
        mstring_append(ret, ");\n");
    }

    if (use_temp_var) {
        *suffix = mstring_new();
        if (strcmp(opcode, mac_opcode[MAC_ARL]) == 0) {
            mstring_append_fmt(ret, "  ARL(_temp_addr%s);\n", inputs);
            mstring_append(*suffix, "  A0 = _temp_addr;\n");
        } else if (mask > 0) {
            mstring_append_fmt(ret, "  %s(_temp_vec%s%s);\n",
                               opcode, mask_str[mask], inputs);

            // Skip the leading comma
            const char *mask_components = &mask_str[mask][1];
            if (mask_components[0]) {
                mstring_append_fmt(*suffix,
                                   "  R%d.%s = _temp_vec.%s;\n",
                                   reg_num,
                                   mask_components,
                                   mask_components);
            } else {
                mstring_append_fmt(*suffix, "  R%d = _temp_vec;\n", reg_num);
            }
        }
    } else {
        if (strcmp(opcode, mac_opcode[MAC_ARL]) == 0) {
            mstring_append_fmt(ret, "  ARL(A0%s);\n", inputs);
        } else if (mask > 0) {
            mstring_append_fmt(ret, "  %s(R%d%s%s);\n",
                               opcode, reg_num, mask_str[mask], inputs);
        }
    }

    if (use_temp_opos) {
        if (!*suffix) {
            *suffix = mstring_new();
        }
        assert(write_mask_str && "Temp oPos flagged without a mask");
        const char *write_mask_components = write_mask_str + 1;
        mstring_append_fmt(*suffix, "  oPos.%s = _temp_r12.%s;\n",
                           write_mask_components, write_mask_components);
    }

    return ret;
}

static MString *decode_token(const uint32_t *shader_token)
{
    MString *ret;

    /* See what MAC opcode is written to (if not masked away): */
    VshMAC mac = vsh_get_field(shader_token, FLD_MAC);
    /* See if a ILU opcode is present too: */
    VshILU ilu = vsh_get_field(shader_token, FLD_ILU);
    if (mac == MAC_NOP && ilu == ILU_NOP) {
        return mstring_new();
    }

    /* Since it's potentially used twice, decode input C once: */
    MString *input_c =
        decode_opcode_input(shader_token,
                            vsh_get_field(shader_token, FLD_C_MUX),
                            FLD_C_NEG,
                            (vsh_get_field(shader_token, FLD_C_R_HIGH) << 2)
                                | vsh_get_field(shader_token, FLD_C_R_LOW));

    MString *suffix = NULL;
    if (mac != MAC_NOP) {
        MString *inputs_mac = mstring_new();
        if (mac_opcode_params[mac].A) {
            MString *input_a =
                decode_opcode_input(shader_token,
                                    vsh_get_field(shader_token, FLD_A_MUX),
                                    FLD_A_NEG,
                                    vsh_get_field(shader_token, FLD_A_R));
            mstring_append(inputs_mac, ", ");
            mstring_append(inputs_mac, mstring_get_str(input_a));
            mstring_unref(input_a);
        }
        if (mac_opcode_params[mac].B) {
            MString *input_b =
                decode_opcode_input(shader_token,
                                    vsh_get_field(shader_token, FLD_B_MUX),
                                    FLD_B_NEG,
                                    vsh_get_field(shader_token, FLD_B_R));
            mstring_append(inputs_mac, ", ");
            mstring_append(inputs_mac, mstring_get_str(input_b));
            mstring_unref(input_b);
        }
        if (mac_opcode_params[mac].C) {
            mstring_append(inputs_mac, ", ");
            mstring_append(inputs_mac, mstring_get_str(input_c));
        }

        /* Then prepend these inputs with the actual opcode, mask, and input : */
        ret = decode_opcode(shader_token,
                            OMUX_MAC,
                            vsh_get_field(shader_token, FLD_OUT_MAC_MASK),
                            mac_opcode[mac],
                            mstring_get_str(inputs_mac),
                            &suffix);
        mstring_unref(inputs_mac);
    } else {
        ret = mstring_new();
    }

    if (ilu != ILU_NOP) {
        MString *inputs_c = mstring_from_str(", ");
        mstring_append(inputs_c, mstring_get_str(input_c));

        /* Append the ILU opcode, mask and (the already determined) input C: */
        MString *ilu_op =
            decode_opcode(shader_token,
                          OMUX_ILU,
                          vsh_get_field(shader_token, FLD_OUT_ILU_MASK),
                          ilu_opcode[ilu],
                          mstring_get_str(inputs_c),
                          &suffix);

        mstring_append(ret, mstring_get_str(ilu_op));

        mstring_unref(inputs_c);
        mstring_unref(ilu_op);
    }

    mstring_unref(input_c);

    if (suffix) {
        mstring_append(ret, mstring_get_str(suffix));
        mstring_unref(suffix);
    }

    return ret;
}

/* NV2A vertex-shader exceptional-value semantics and ILU approximation
 * tables are ported from nv2a_vsh_cpu (public domain). */
static const char* vsh_header_core =
    "int A0 = 0;\n"
    "\n"
    "vec4 R0 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R1 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R2 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R3 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R4 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R5 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R6 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R7 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R8 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R9 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R10 = vec4(0.0,0.0,0.0,0.0);\n"
    "vec4 R11 = vec4(0.0,0.0,0.0,0.0);\n"
    "#define R12 oPos\n"
    "\n"
    "/* Used to emulate concurrency of paired MAC+ILU instructions */\n"
    "vec4 _temp_vec;\n"
    "int _temp_addr;\n"
    "\n"
    "/* Used to emulate concurrency of multi-output / paired instructions that\n"
    " * write to oPos and read from R12\n"
    " */\n"
    "vec4 _temp_r12;\n"
    "\n"
    "/* Converts the input to vec4, pads with last component */\n"
    "vec4 _in(float v) { return vec4(v); }\n"
    "vec4 _in(vec2 v) { return v.xyyy; }\n"
    "vec4 _in(vec3 v) { return v.xyzz; }\n"
    "vec4 _in(vec4 v) { return v.xyzw; }\n"
    "\n"
    "/* Negation flips the sign bit without touching NaN payloads. */\n"
    "float _NEG(float v) { return uintBitsToFloat(floatBitsToUint(v) ^ 0x80000000u); }\n"
    "vec2 _NEG(vec2 v) { return uintBitsToFloat(floatBitsToUint(v) ^ uvec2(0x80000000u)); }\n"
    "vec3 _NEG(vec3 v) { return uintBitsToFloat(floatBitsToUint(v) ^ uvec3(0x80000000u)); }\n"
    "vec4 _NEG(vec4 v) { return uintBitsToFloat(floatBitsToUint(v) ^ uvec4(0x80000000u)); }\n"
    "\n"
    "#define INFINITY (1.0 / 0.0)\n"
    "\n"
    "bool nv2a_is_nan(float v) {\n"
    "  uint b = floatBitsToUint(v);\n"
    "  return (b & 0x7FFFFFFFu) > 0x7F800000u;\n"
    "}\n"
    "bool nv2a_is_inf(float v) {\n"
    "  return (floatBitsToUint(v) & 0x7FFFFFFFu) == 0x7F800000u;\n"
    "}\n"
    "bool nv2a_is_zero(float v) {\n"
    "  return (floatBitsToUint(v) & 0x7FFFFFFFu) == 0u;\n"
    "}\n"
    "float nv2a_flush_denormal(float v) {\n"
    "  uint b = floatBitsToUint(v);\n"
    "  if ((b & 0x7F800000u) == 0u) {\n"
    "    return uintBitsToFloat(b & 0x80000000u);\n"
    "  }\n"
    "  return v;\n"
    "}\n"
    "uint nv2a_sort_key(float v) {\n"
    "  uint b = floatBitsToUint(v);\n"
    "  if ((b & 0x80000000u) != 0u) {\n"
    "    return ~b;\n"
    "  }\n"
    "  return b ^ 0x80000000u;\n"
    "}\n"
    "\n"
    "uvec4 nv2a_mask4(bvec4 b) {\n"
    "  return uvec4(vec4(b));\n"
    "}\n"
    "vec4 nv2a_select4(uvec4 take_a, vec4 a, vec4 b) {\n"
    "  uvec4 m = take_a * uvec4(0xFFFFFFFFu);\n"
    "  return uintBitsToFloat((floatBitsToUint(a) & m) |\n"
    "                         (floatBitsToUint(b) & ~m));\n"
    "}\n"
    "vec4 nv2a_flush4(vec4 v) {\n"
    "  uvec4 b = floatBitsToUint(v);\n"
    "  uvec4 d = nv2a_mask4(equal(b & uvec4(0x7F800000u), uvec4(0u)));\n"
    "  vec4 z = uintBitsToFloat(b & uvec4(0x80000000u));\n"
    "  return nv2a_select4(d, z, v);\n"
    "}\n"
    "vec4 nv2a_mul4(vec4 a, vec4 b) {\n"
    "  a = nv2a_flush4(a);\n"
    "  b = nv2a_flush4(b);\n"
    "  vec4 r = a * b;\n"
    "  uvec4 zero = nv2a_mask4(equal(a, vec4(0.0))) |\n"
    "               nv2a_mask4(equal(b, vec4(0.0)));\n"
    "  uvec4 nan = (nv2a_mask4(isnan(a)) | nv2a_mask4(isnan(b)) |\n"
    "               nv2a_mask4(isnan(r))) & (uvec4(1u) - zero);\n"
    "  uvec4 over = nv2a_mask4(isinf(r)) &\n"
    "               (uvec4(1u) - nv2a_mask4(isinf(a))) &\n"
    "               (uvec4(1u) - nv2a_mask4(isinf(b)));\n"
    "  vec4 sat = uintBitsToFloat((floatBitsToUint(r) & uvec4(0x80000000u)) |\n"
    "                             uvec4(0x7F7FFFFFu));\n"
    "  r = nv2a_select4(over, sat, r);\n"
    "  r = nv2a_select4(nan, vec4(uintBitsToFloat(0x7FFFFFFFu)), r);\n"
    "  r = nv2a_flush4(r);\n"
    "  return nv2a_select4(zero, vec4(0.0), r);\n"
    "}\n"
    "vec4 nv2a_add4(vec4 a, vec4 b) {\n"
    "  a = nv2a_flush4(a);\n"
    "  b = nv2a_flush4(b);\n"
    "  vec4 r = a + b;\n"
    "  uvec4 nan = nv2a_mask4(isnan(r));\n"
    "  uvec4 over = nv2a_mask4(isinf(r)) &\n"
    "               (uvec4(1u) - nv2a_mask4(isinf(a))) &\n"
    "               (uvec4(1u) - nv2a_mask4(isinf(b)));\n"
    "  vec4 sat = uintBitsToFloat((floatBitsToUint(r) & uvec4(0x80000000u)) |\n"
    "                             uvec4(0x7F7FFFFFu));\n"
    "  r = nv2a_select4(over, sat, r);\n"
    "  r = nv2a_select4(nan, vec4(uintBitsToFloat(0x7FFFFFFFu)), r);\n"
    "  r = nv2a_flush4(r);\n"
    "  return nv2a_select4(nv2a_mask4(equal(r, vec4(0.0))), vec4(0.0), r);\n"
    "}\n"
    "float nv2a_sum4_hw(vec4 p) {\n"
    "  float s = ((p.x + p.y) + p.z) + p.w;\n"
    "  bool nanp = isnan(s);\n"
    "  bool over = isinf(s) && !any(isinf(p));\n"
    "  float sat = uintBitsToFloat((floatBitsToUint(s) & 0x80000000u) | 0x7F7FFFFFu);\n"
    "  s = over ? sat : s;\n"
    "  s = nanp ? uintBitsToFloat(0x7FFFFFFFu) : s;\n"
    "  s = abs(s) < uintBitsToFloat(0x00800000u) ? 0.0 : s;\n"
    "  return s;\n"
    "}\n"
    "uvec4 nv2a_sort_keys(vec4 v) {\n"
    "  uvec4 b = floatBitsToUint(v);\n"
    "  bvec4 neg = notEqual(b & uvec4(0x80000000u), uvec4(0u));\n"
    "  uvec4 mask = uvec4(vec4(neg)) * uvec4(0xFFFFFFFFu);\n"
    "  return ((b ^ uvec4(0x80000000u)) & ~mask) | ((~b) & mask);\n"
    "}\n"
    "\n"
    "vec4 _read_const(int idx) {\n"
    "  if (idx < 0 || idx >= 192) {\n"
    "    return vec4(0.0, 0.0, 0.0, 0.0);\n"
    "  }\n"
    "  return c[idx];\n"
    "}\n"
    "\n"
    "vec4 _MOV(vec4 src) {\n"
    "  return uintBitsToFloat(floatBitsToUint(src));\n"
    "}\n"
    "#define MOV(dest, mask, src) dest.mask = _MOV(_in(src)).mask\n"
    "\n"
    "vec4 _MUL(vec4 src0, vec4 src1) {\n"
    "  return nv2a_mul4(src0, src1);\n"
    "}\n"
    "#define MUL(dest, mask, src0, src1) dest.mask = _MUL(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _ADD(vec4 src0, vec4 src1) {\n"
    "  return nv2a_add4(src0, src1);\n"
    "}\n"
    "#define ADD(dest, mask, src0, src1) dest.mask = _ADD(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _MAD(vec4 src0, vec4 src1, vec4 src2) {\n"
    "  return nv2a_add4(nv2a_mul4(src0, src1), src2);\n"
    "}\n"
    "#define MAD(dest, mask, src0, src1, src2) dest.mask = _MAD(_in(src0), _in(src1), _in(src2)).mask\n"
    "\n"
    "vec4 _DP3(vec4 src0, vec4 src1) {\n"
    "  vec4 p = nv2a_mul4(src0, src1);\n"
    "  p.w = 0.0;\n"
    "  return vec4(nv2a_sum4_hw(p));\n"
    "}\n"
    "#define DP3(dest, mask, src0, src1) dest.mask = _DP3(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _DPH(vec4 src0, vec4 src1) {\n"
    "  vec4 p = nv2a_mul4(src0, src1);\n"
    "  p.w = nv2a_flush_denormal(src1.w);\n"
    "  return vec4(nv2a_sum4_hw(p));\n"
    "}\n"
    "#define DPH(dest, mask, src0, src1) dest.mask = _DPH(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _DP4(vec4 src0, vec4 src1) {\n"
    "  return vec4(nv2a_sum4_hw(nv2a_mul4(src0, src1)));\n"
    "}\n"
    "#define DP4(dest, mask, src0, src1) dest.mask = _DP4(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _DST(vec4 src0, vec4 src1) {\n"
    "  return vec4(1.0, nv2a_mul4(src0, src1).y,\n"
    "              uintBitsToFloat(floatBitsToUint(src0.z)),\n"
    "              uintBitsToFloat(floatBitsToUint(src1.w)));\n"
    "}\n"
    "#define DST(dest, mask, src0, src1) dest.mask = _DST(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _MIN(vec4 src0, vec4 src1) {\n"
    "  return nv2a_select4(\n"
    "      nv2a_mask4(lessThan(nv2a_sort_keys(src0), nv2a_sort_keys(src1))),\n"
    "      src0, src1);\n"
    "}\n"
    "#define MIN(dest, mask, src0, src1) dest.mask = _MIN(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _MAX(vec4 src0, vec4 src1) {\n"
    "  return nv2a_select4(\n"
    "      nv2a_mask4(greaterThan(nv2a_sort_keys(src0), nv2a_sort_keys(src1))),\n"
    "      src0, src1);\n"
    "}\n"
    "#define MAX(dest, mask, src0, src1) dest.mask = _MAX(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _SLT(vec4 src0, vec4 src1) {\n"
    "  return vec4(vec4(lessThan(nv2a_sort_keys(src0), nv2a_sort_keys(src1))));\n"
    "}\n"
    "#define SLT(dest, mask, src0, src1) dest.mask = _SLT(_in(src0), _in(src1)).mask\n"
    "\n"
    "vec4 _SGE(vec4 src0, vec4 src1) {\n"
    "  return vec4(1.0) -\n"
    "         vec4(vec4(lessThan(nv2a_sort_keys(src0), nv2a_sort_keys(src1))));\n"
    "}\n"
    "#define SGE(dest, mask, src0, src1) dest.mask = _SGE(_in(src0), _in(src1)).mask\n"
    "\n"
    "int _ARL(float src) {\n"
    "  if (nv2a_is_nan(src) || nv2a_is_inf(src)) {\n"
    "    return 1024;\n"
    "  }\n"
    "  float v = floor(src + 0.001);\n"
    "  if (v > 1024.0 || v < -1024.0) {\n"
    "    return 1024;\n"
    "  }\n"
    "  return int(v);\n"
    "}\n"
    "#define ARL(dest, src) dest = _ARL(_in(src).x)\n"
    "\n"
    "float rcpRoundTowardsZero(float src) {\n"
    "  precise float r = 1.0 / src;\n"
    "  if (isinf(r) || isnan(r) || r == 0.0) {\n"
    "    return r;\n"
    "  }\n"
    "  precise float res = fma(abs(r), abs(src), -1.0);\n"
    "  if (res > 0.0) {\n"
    "    return uintBitsToFloat(floatBitsToUint(r) - 1u);\n"
    "  }\n"
    "  return r;\n"
    "}\n"
    "\n"
    "float nv2a_reciprocal(float src) {\n"
    "  src = nv2a_flush_denormal(src);\n"
    "  if (nv2a_is_nan(src)) {\n"
    "    return uintBitsToFloat(0x7FFFFFFFu);\n"
    "  }\n"
    "  if (nv2a_is_zero(src)) {\n"
    "    return (floatBitsToUint(src) & 0x80000000u) != 0u ?\n"
    "               uintBitsToFloat(0xFF800000u) : uintBitsToFloat(0x7F800000u);\n"
    "  }\n"
    "  if (src == 1.0) {\n"
    "    return 1.0;\n"
    "  }\n"
    "  if (nv2a_is_inf(src)) {\n"
    "    return (floatBitsToUint(src) & 0x80000000u) != 0u ?\n"
    "               uintBitsToFloat(0x80000000u) : 0.0;\n"
    "  }\n"
    "  float r = rcpRoundTowardsZero(src);\n"
    "  if (nv2a_is_nan(r)) {\n"
    "    return uintBitsToFloat(0x7FFFFFFFu);\n"
    "  }\n"
    "  return nv2a_flush_denormal(r);\n"
    "}\n"
    "\n"
    "vec4 _RCP(float src) {\n"
    "  return vec4(nv2a_reciprocal(src));\n"
    "}\n"
    "#define RCP(dest, mask, src) dest.mask = _RCP(_in(src).x).mask\n"
    "\n"
    "vec4 _RCC(float src) {\n"
    "  float r = nv2a_reciprocal(src);\n"
    "  if (!nv2a_is_nan(r)) {\n"
    "    uint b = floatBitsToUint(r);\n"
    "    uint mag = b & 0x7FFFFFFFu;\n"
    "    if (mag < 0x1F800000u) {\n"
    "      mag = 0x1F800000u;\n"
    "    } else if (mag > 0x5F800000u) {\n"
    "      mag = 0x5F800000u;\n"
    "    }\n"
    "    r = uintBitsToFloat((b & 0x80000000u) | mag);\n"
    "  }\n"
    "  return vec4(r);\n"
    "}\n"
    "#define RCC(dest, mask, src) dest.mask = _RCC(_in(src).x).mask\n"
    "\n"
    "vec4 _RSQ(float src) {\n"
    "  float a = uintBitsToFloat(floatBitsToUint(nv2a_flush_denormal(src)) &\n"
    "                            0x7FFFFFFFu);\n"
    "  if (nv2a_is_nan(a)) {\n"
    "    return vec4(uintBitsToFloat(0x7FFFFFFFu));\n"
    "  }\n"
    "  if (nv2a_is_zero(a)) {\n"
    "    return vec4(uintBitsToFloat(0x7F800000u));\n"
    "  }\n"
    "  if (nv2a_is_inf(a)) {\n"
    "    return vec4(0.0);\n"
    "  }\n"
    "  if (a == 1.0) {\n"
    "    return vec4(1.0);\n"
    "  }\n"
    "  return vec4(nv2a_flush_denormal(inversesqrt(a)));\n"
    "}\n"
    "#define RSQ(dest, mask, src) dest.mask = _RSQ(_in(src).x).mask\n";

static const char* vsh_header_exp2 =
    "const uint nv2a_exp2_frac_table[33] = uint[33](\n"
    "    0x000000u, 0x02CE00u, 0x05AA00u, 0x089800u, 0x0B9600u, 0x0EA400u,\n"
    "    0x11C400u, 0x14F600u, 0x183800u, 0x1B8E00u, 0x1EF600u, 0x227000u,\n"
    "    0x25FE00u, 0x29A200u, 0x2D5800u, 0x312400u, 0x350600u, 0x38FC00u,\n"
    "    0x3D0800u, 0x412C00u, 0x456800u, 0x49BA00u, 0x4E2400u, 0x52A800u,\n"
    "    0x574600u, 0x5BFC00u, 0x60CE00u, 0x65B800u, 0x6AC200u, 0x6FE400u,\n"
    "    0x752600u, 0x7A8800u, 0x7FFE00u);\n"
    "\n"
    "uint nv2a_exp2_fraction_bits(float f) {\n"
    "  uint F = uint(f * 8192.0);\n"
    "  if (F > 8191u) {\n"
    "    F = 8191u;\n"
    "  }\n"
    "  uint j = F >> 8;\n"
    "  uint r = F & 255u;\n"
    "  uint a = nv2a_exp2_frac_table[j];\n"
    "  uint b = nv2a_exp2_frac_table[j + 1u];\n"
    "  return a + (((b - a) * r) >> 8);\n"
    "}\n"
    "\n"
    "float nv2a_exp2_table(float p) {\n"
    "  float fl = floor(p);\n"
    "  if (fl < -126.0) {\n"
    "    return 0.0;\n"
    "  }\n"
    "  if (fl > 127.0) {\n"
    "    return uintBitsToFloat(0x7F800000u);\n"
    "  }\n"
    "  uint exponent = uint(int(fl) + 127);\n"
    "  return uintBitsToFloat((exponent << 23) | nv2a_exp2_fraction_bits(p - fl));\n"
    "}\n"
    "\n"
    "float nv2a_exp2_floor(float p) {\n"
    "  if (p < -126.0) {\n"
    "    return 0.0;\n"
    "  }\n"
    "  if (p > 127.0) {\n"
    "    return uintBitsToFloat(0x7F800000u);\n"
    "  }\n"
    "  return uintBitsToFloat(uint(int(p) + 127) << 23);\n"
    "}\n"
    "\n"
    "vec4 _EXP(float src) {\n"
    "  if (nv2a_is_nan(src)) {\n"
    "    return vec4(uintBitsToFloat(0x7F800000u), src,\n"
    "                uintBitsToFloat(0x7FFFFFFFu), 1.0);\n"
    "  }\n"
    "  src = nv2a_flush_denormal(src);\n"
    "  if (nv2a_is_inf(src)) {\n"
    "    float v = (floatBitsToUint(src) & 0x80000000u) == 0u ?\n"
    "                  uintBitsToFloat(0x7F800000u) : 0.0;\n"
    "    return vec4(v, 0.0, v, 1.0);\n"
    "  }\n"
    "  const float kFractionScale = 8388608.0;\n"
    "  if (src < 0.0 && src > -kFractionScale) {\n"
    "    if (src > -1.0 / kFractionScale) {\n"
    "      return vec4(1.0, 1.0, 1.0, 1.0);\n"
    "    }\n"
    "    src = floor(src * kFractionScale) / kFractionScale;\n"
    "  }\n"
    "  float tmp = floor(src);\n"
    "  float o0 = nv2a_exp2_floor(tmp);\n"
    "  float o1 = src - tmp;\n"
    "  float o2 = nv2a_exp2_table(src);\n"
    "  return vec4(o0, o1, o2, 1.0);\n"
    "}\n"
    "#define EXP(dest, mask, src) dest.mask = _EXP(_in(src).x).mask\n"
    "\n";

static const char* vsh_header_log2 =
    "const uint nv2a_log2_mantissa_table[33] = uint[33](\n"
    "    0x00000u, 0x02DB6u, 0x059BDu, 0x08493u, 0x0AE2Du, 0x0D6A6u, 0x0FE20u,\n"
    "    0x12468u, 0x149CEu, 0x16E47u, 0x191DFu, 0x1B4A1u, 0x1D696u, 0x1F7C9u,\n"
    "    0x2183Fu, 0x23804u, 0x2571Eu, 0x27592u, 0x2936Bu, 0x2B0ABu, 0x2CD5Au,\n"
    "    0x2E97Cu, 0x3051Au, 0x32035u, 0x33AD3u, 0x354F7u, 0x36EA9u, 0x387E9u,\n"
    "    0x3A0BDu, 0x3B928u, 0x3D12Bu, 0x3E8D5u, 0x3FFFFu);\n"
    "\n"
    "float nv2a_log2_table(uint bits) {\n"
    "  int e = int((bits >> 23) & 0xFFu) - 127;\n"
    "  uint F = (bits & 0x7FFFFFu) >> 10;\n"
    "  uint j = F >> 8;\n"
    "  uint r = F & 255u;\n"
    "  uint la = nv2a_log2_mantissa_table[j];\n"
    "  uint lb = nv2a_log2_mantissa_table[j + 1u];\n"
    "  uint n = la * 256u + (lb - la) * r;\n"
    "  bool negative = e < 0;\n"
    "  uint hi;\n"
    "  uint lo;\n"
    "  if (!negative) {\n"
    "    hi = uint(e);\n"
    "    lo = n;\n"
    "  } else {\n"
    "    uint k = uint(-e);\n"
    "    if (n == 0u) {\n"
    "      hi = k;\n"
    "      lo = 0u;\n"
    "    } else {\n"
    "      hi = k - 1u;\n"
    "      lo = 0x04000000u - n;\n"
    "    }\n"
    "  }\n"
    "  if (hi == 0u && lo == 0u) {\n"
    "    return 0.0;\n"
    "  }\n"
    "  int m = hi != 0u ? 26 + findMSB(int(hi)) : findMSB(int(lo));\n"
    "  uint top;\n"
    "  if (m >= 23) {\n"
    "    int s = m - 23;\n"
    "    top = (hi << (26 - s)) | (lo >> s);\n"
    "  } else {\n"
    "    top = lo << (23 - m);\n"
    "  }\n"
    "  uint sign_bit = negative ? 0x80000000u : 0u;\n"
    "  uint exponent = uint(m - 26 + 127);\n"
    "  return uintBitsToFloat(sign_bit | (exponent << 23) | (top & 0x7FFFFFu));\n"
    "}\n"
    "\n"
    "vec4 _LOG(float src) {\n"
    "  uint bits = floatBitsToUint(nv2a_flush_denormal(src)) & 0x7FFFFFFFu;\n"
    "  if ((bits & 0x7F800000u) > 0x7F800000u) {\n"
    "    float v = uintBitsToFloat(bits);\n"
    "    return vec4(v, v, v, 1.0);\n"
    "  }\n"
    "  if (bits == 0u) {\n"
    "    return vec4(uintBitsToFloat(0xFF800000u), 1.0,\n"
    "                uintBitsToFloat(0xFF800000u), 1.0);\n"
    "  }\n"
    "  if (bits == 0x7F800000u) {\n"
    "    return vec4(uintBitsToFloat(0x7F800000u), 1.0,\n"
    "                uintBitsToFloat(0x7F800000u), 1.0);\n"
    "  }\n"
    "  int e = int((bits >> 23) & 0xFFu) - 127;\n"
    "  uint mant = (bits & 0x7FFFFFu) | 0x3F800000u;\n"
    "  return vec4(float(e), uintBitsToFloat(mant), nv2a_log2_table(bits), 1.0);\n"
    "}\n"
    "#define LOG(dest, mask, src) dest.mask = _LOG(_in(src).x).mask\n"
    "\n";

static const char* vsh_header_lit =
    "float nv2a_lit_power_z(float n_dot_h, float power) {\n"
    "  const float kPowerMax = uintBitsToFloat(0x42FFFFFFu);\n"
    "  if (power == 0.0) {\n"
    "    return 1.0;\n"
    "  }\n"
    "  if (nv2a_is_nan(n_dot_h)) {\n"
    "    return uintBitsToFloat(0x7FFFFFFFu);\n"
    "  }\n"
    "  if (nv2a_is_zero(n_dot_h)) {\n"
    "    return power < 0.0 ? uintBitsToFloat(0x7F800000u) : 0.0;\n"
    "  }\n"
    "  if (nv2a_is_inf(n_dot_h)) {\n"
    "    return power < 0.0 ? 0.0 : uintBitsToFloat(0x7F800000u);\n"
    "  }\n"
    "  power = power < -128.0 ? -128.0 : (power > kPowerMax ? kPowerMax : power);\n"
    "  float p = nv2a_log2_table(floatBitsToUint(n_dot_h));\n"
    "  p = p * power;\n"
    "  if (p >= 128.0) {\n"
    "    return uintBitsToFloat(0x7F800000u);\n"
    "  }\n"
    "  return nv2a_exp2_table(p);\n"
    "}\n"
    "\n"
    "vec4 _LIT(vec4 src) {\n"
    "  vec4 outv = vec4(1.0, 0.0, 0.0, 1.0);\n"
    "  float n_dot_l = src.x;\n"
    "  if (nv2a_sort_key(n_dot_l) <= nv2a_sort_key(0.0)) {\n"
    "    return outv;\n"
    "  }\n"
    "  outv.y = uintBitsToFloat(floatBitsToUint(n_dot_l));\n"
    "  if (nv2a_sort_key(nv2a_flush_denormal(n_dot_l)) <= nv2a_sort_key(0.0)) {\n"
    "    return outv;\n"
    "  }\n"
    "  float n_dot_h = nv2a_flush_denormal(src.y);\n"
    "  if (!nv2a_is_nan(n_dot_h) &&\n"
    "      (floatBitsToUint(n_dot_h) & 0x80000000u) != 0u) {\n"
    "    n_dot_h = 0.0;\n"
    "  }\n"
    "  float power = nv2a_flush_denormal(src.w);\n"
    "  if (nv2a_is_nan(power)) {\n"
    "    outv.z = uintBitsToFloat(0x7FFFFFFFu);\n"
    "    return outv;\n"
    "  }\n"
    "  outv.z = nv2a_lit_power_z(n_dot_h, power);\n"
    "  return outv;\n"
    "}\n"
    "#define LIT(dest, mask, src) dest.mask = _LIT(_in(src)).mask\n";

void pgraph_glsl_append_vsh_prog_helpers(MString *header)
{
    mstring_append(header, vsh_header_core);
    mstring_append(header, vsh_header_exp2);
    mstring_append(header, vsh_header_log2);
    mstring_append(header, vsh_header_lit);
}

void pgraph_glsl_gen_vsh_prog(uint16_t version, const uint32_t *tokens,
                              unsigned int length, MString *header,
                              MString *body)
{

    bool use_exp = false;
    bool use_log = false;
    bool use_lit = false;
    int slot;

    for (slot=0; slot < length; slot++) {
        const uint32_t *cur_token = &tokens[slot * VSH_TOKEN_SIZE];
        VshILU ilu = vsh_get_field(cur_token, FLD_ILU);
        if (ilu == ILU_EXP) {
            use_exp = true;
        } else if (ilu == ILU_LOG) {
            use_log = true;
        } else if (ilu == ILU_LIT) {
            use_lit = true;
        }
    }

    mstring_append(header, vsh_header_core);
    if (use_exp || use_lit) {
        mstring_append(header, vsh_header_exp2);
    }
    if (use_log || use_lit) {
        mstring_append(header, vsh_header_log2);
    }
    if (use_lit) {
        mstring_append(header, vsh_header_lit);
    }

    bool has_final = false;

    for (slot=0; slot < length; slot++) {
        const uint32_t* cur_token = &tokens[slot * VSH_TOKEN_SIZE];
        MString *token_str = decode_token(cur_token);
        mstring_append_fmt(body,
                           "  /* Slot %d: 0x%08X 0x%08X 0x%08X 0x%08X */\n"
                           "  %s\n",
                           slot, cur_token[0], cur_token[1], cur_token[2],
                           cur_token[3], mstring_get_str(token_str));
        mstring_unref(token_str);

        if (vsh_get_field(cur_token, FLD_FINAL)) {
            has_final = true;
            break;
        }
    }
    assert(has_final);

    mstring_append(body,
        /* The shaders leave the result in screen space, while OpenGL expects it
         * in clip space.
         */
        "  oPos.xy = roundScreenCoords(oPos.xy);\n"
        "  oPos.w = clampAwayZeroInf(oPos.w);\n"
        "  vec4 vtxPos = oPos;\n"
        "  oPos.xy = (2.0f * oPos.xy - surfaceSize) / surfaceSize;\n"
        "  oPos.z = oPos.z / clipRange.y;\n"

        /* Undo perspective divide by w.
         * Note that games may also have vertex shaders that do
         * not divide by w (such as 2D-graphics menus or overlays), but since
         * OpenGL will later on divide by the same w, we get back the same
         * screen space coordinates (perhaps with some loss of floating point
         * precision, though.)
         */
        "  oPos.xyz *= oPos.w;\n"
    );
}
