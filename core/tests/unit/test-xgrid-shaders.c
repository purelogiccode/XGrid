/*
 * XGrid fixed-function shader generation tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../hw/xbox/nv2a/pgraph/glsl/geom.h"
#include "../../hw/xbox/nv2a/pgraph/glsl/vsh-ff.h"
#include "../../hw/xbox/nv2a/pgraph/glsl/vsh-prog.h"
#include "../../hw/xbox/nv2a/pgraph/glsl/psh.h"
#include "../../hw/xbox/nv2a/pgraph/texture.h"

/*
 * The pixel-shader generator references this table from the state reader. The
 * test only exercises generation, so the format contents are not needed.
 */
const BasicColorFormatInfo kelvin_color_format_info_map[66];

static char *generate_pixel(const PshState *state,
                            bool texture_component_swizzle)
{
    GenPshGlslOptions opts = {
        .vulkan = true,
        .texture_component_swizzle = texture_component_swizzle,
        .ubo_binding = 0,
        .tex_binding = 2,
    };
    MString *code = pgraph_glsl_gen_psh(state, opts);
    char *result = g_strdup(mstring_get_str(code));

    mstring_unref(code);
    return result;
}

static void init_pixel_state(PshState *state)
{
    memset(state, 0, sizeof(*state));
    state->combiner_control = 1;
    state->shader_stage_program = PS_TEXTUREMODES_PROJECT2D;
    state->dim_tex[0] = 2;
    for (int i = 0; i < 4; i++) {
        state->tex_swizzle[i][0] = PSH_TEX_SWIZZLE_R;
        state->tex_swizzle[i][1] = PSH_TEX_SWIZZLE_G;
        state->tex_swizzle[i][2] = PSH_TEX_SWIZZLE_B;
        state->tex_swizzle[i][3] = PSH_TEX_SWIZZLE_A;
    }
}

static void test_texture_component_swizzle(void)
{
    PshState state;
    char *shader;

    init_pixel_state(&state);
    state.tex_swizzle[0][0] = PSH_TEX_SWIZZLE_R;
    state.tex_swizzle[0][1] = PSH_TEX_SWIZZLE_R;
    state.tex_swizzle[0][2] = PSH_TEX_SWIZZLE_R;
    state.tex_swizzle[0][3] = PSH_TEX_SWIZZLE_ONE;

    shader = generate_pixel(&state, true);
    g_assert_nonnull(
        strstr(shader, "t0 = vec4(t0.x, t0.x, t0.x, 1.0);"));
    g_free(shader);

    shader = generate_pixel(&state, false);
    g_assert_null(strstr(shader, "t0 = vec4(t0."));
    g_free(shader);
}

static void test_texture_component_swizzle_permute(void)
{
    PshState state;
    char *shader;

    init_pixel_state(&state);
    state.tex_swizzle[0][0] = PSH_TEX_SWIZZLE_G;
    state.tex_swizzle[0][1] = PSH_TEX_SWIZZLE_B;
    state.tex_swizzle[0][2] = PSH_TEX_SWIZZLE_A;
    state.tex_swizzle[0][3] = PSH_TEX_SWIZZLE_R;

    shader = generate_pixel(&state, true);
    g_assert_nonnull(
        strstr(shader, "t0 = vec4(t0.y, t0.z, t0.w, t0.x);"));
    g_free(shader);
}

static void test_texture_component_swizzle_identity(void)
{
    PshState state;
    char *shader;

    init_pixel_state(&state);

    shader = generate_pixel(&state, true);
    g_assert_null(strstr(shader, "t0 = vec4(t0."));
    g_free(shader);
}

static void test_shadow_depth_component_swizzle(void)
{
    PshState state;
    char *shader;

    init_pixel_state(&state);
    state.shadow_map[0] = true;
    state.shadow_depth_func = SHADOW_DEPTH_FUNC_LESS;
    state.tex_swizzle[0][0] = PSH_TEX_SWIZZLE_R;
    state.tex_swizzle[0][1] = PSH_TEX_SWIZZLE_ZERO;
    state.tex_swizzle[0][2] = PSH_TEX_SWIZZLE_ONE;
    state.tex_swizzle[0][3] = PSH_TEX_SWIZZLE_ZERO;

    shader = generate_pixel(&state, true);
    g_assert_nonnull(
        strstr(shader, "t0_depth = vec4(t0_depth.x, 0.0, 1.0, 0.0);"));
    g_free(shader);
}

static void test_yb16ya16_texture_encoding(void)
{
    PshState state;
    char *shader;

    init_pixel_state(&state);
    state.tex_encoding[0] = TEX_ENCODING_YB16YA16;

    shader = generate_pixel(&state, false);
    g_assert_nonnull(strstr(shader, "uint round_half_up(float v)"));
    g_assert_nonnull(strstr(shader, "vec4 yb16ya16_to_rgba(vec2 ya_yb)"));
    g_assert_nonnull(strstr(shader, "t0 = yb16ya16_to_rgba(t0.rg);"));
    g_free(shader);

    init_pixel_state(&state);
    state.tex_encoding[0] = TEX_ENCODING_YB16YA16;
    shader = generate_pixel(&state, true);
    g_assert_nonnull(strstr(shader, "t0 = yb16ya16_to_rgba(t0.rg);"));
    g_free(shader);
}


static void test_combiner_output_clamping(void)
{
    PshState state;
    char *shader;

    init_pixel_state(&state);
    state.shader_stage_program = PS_TEXTUREMODES_NONE;
    state.combiner_control = 1;
    state.rgb_inputs[0] = (PS_REGISTER_C0 << 24) |
                          (PS_REGISTER_ONE << 16) |
                          (PS_REGISTER_ZERO << 8) |
                          PS_REGISTER_ONE;
    state.rgb_outputs[0] = PS_REGISTER_V1 |
                           (PS_REGISTER_R0 << 4) |
                           (PS_COMBINEROUTPUT_BIAS << 12);

    shader = generate_pixel(&state, false);
    g_assert_nonnull(strstr(shader, "ab.rgb = clamp("));
    g_assert_nonnull(strstr(shader, "cd.rgb = clamp("));
    g_assert_nonnull(strstr(shader, ", -1.0, 1.0);"));
    g_assert_nonnull(strstr(shader, ", 0.0, 1.0);"));
    g_free(shader);
}

static char *generate_geometry(const GeomState *state)
{
    GenGeomGlslOptions opts = {
        .vulkan = true,
    };
    MString *code = pgraph_glsl_gen_geom(state, opts);
    char *result = g_strdup(mstring_get_str(code));

    mstring_unref(code);
    return result;
}

static void test_degenerate_primitive_suppression(void)
{
    GeomState state;
    char *shader;

    memset(&state, 0, sizeof(state));
    state.primitive_mode = PRIM_TYPE_TRIANGLES;
    state.polygon_front_mode = POLY_MODE_FILL;
    state.polygon_back_mode = POLY_MODE_FILL;
    state.first_vertex_is_provoking = true;

    shader = generate_geometry(&state);
    g_assert_nonnull(strstr(shader, "bool is_degenerate_triangle("));
    g_assert_nonnull(strstr(shader, "emit_triangle(v[0], v[1], v[2], pz);"));
    g_free(shader);

    memset(&state, 0, sizeof(state));
    state.primitive_mode = PRIM_TYPE_LINES;
    state.polygon_front_mode = POLY_MODE_FILL;
    state.polygon_back_mode = POLY_MODE_FILL;
    state.first_vertex_is_provoking = true;

    shader = generate_geometry(&state);
    g_assert_nonnull(
        strstr(shader, "if (v_vtxPos[i0].xy == v_vtxPos[i1].xy)"));
    g_free(shader);
}

static char *generate_fixed_function(const VshState *state)
{
    MString *header = mstring_new();
    MString *body = mstring_new();
    char *result;

    pgraph_glsl_gen_vsh_ff(state, header, body);
    result = g_strdup_printf("%s\n%s", mstring_get_str(header),
                             mstring_get_str(body));
    mstring_unref(header);
    mstring_unref(body);
    return result;
}

static void init_lit_state(VshState *state)
{
    memset(state, 0, sizeof(*state));
    state->is_fixed_function = true;
    state->specular_enable = true;
    state->fixed_function.lighting = true;
    state->fixed_function.light[0] = LIGHT_INFINITE;
    state->fixed_function.emission_src = MATERIAL_COLOR_SRC_MATERIAL;
    state->fixed_function.ambient_src = MATERIAL_COLOR_SRC_MATERIAL;
    state->fixed_function.diffuse_src = MATERIAL_COLOR_SRC_MATERIAL;
    state->fixed_function.specular_src = MATERIAL_COLOR_SRC_MATERIAL;
}

static void test_two_sided_lighting(void)
{
    VshState state;
    char *shader;

    init_lit_state(&state);
    state.fixed_function.light_two_side = true;
    state.fixed_function.back_emission_src = MATERIAL_COLOR_SRC_MATERIAL;
    state.fixed_function.back_ambient_src = MATERIAL_COLOR_SRC_DIFFUSE;
    state.fixed_function.back_diffuse_src = MATERIAL_COLOR_SRC_SPECULAR;
    state.fixed_function.back_specular_src = MATERIAL_COLOR_SRC_SPECULAR;

    shader = generate_fixed_function(&state);

    g_assert_nonnull(strstr(shader, "#define lightBackAmbientColor"));
    g_assert_nonnull(strstr(shader, "#define lightBackDiffuseColor"));
    g_assert_nonnull(strstr(shader, "#define lightBackSpecularColor"));
    g_assert_nonnull(strstr(shader, "bNDotVP"));
    g_assert_nonnull(strstr(shader, "bNDotHV"));
    g_assert_nonnull(strstr(shader, "diffuse.rgb * lightBackAmbientColor(0)"));
    g_assert_nonnull(strstr(shader, "specular.rgb * lightBackDiffuseColor(0)"));
    g_assert_nonnull(strstr(shader, "specular.rgb * lightBackSpecularColor(0)"));

    g_free(shader);
}

static void test_single_sided_lighting_has_no_back_terms(void)
{
    VshState state;
    char *shader;

    init_lit_state(&state);

    shader = generate_fixed_function(&state);

    g_assert_null(strstr(shader, "bNDotVP"));
    g_assert_null(strstr(shader, "lightBackAmbientColor(0)"));
    g_assert_nonnull(strstr(shader, "oB0 = backDiffuse;"));

    g_free(shader);
}

static void test_color_swizzles_and_material_alpha(void)
{
    VshState state;
    char *shader;

    init_lit_state(&state);

    shader = generate_fixed_function(&state);

    /* The light color macros are vec3; the generated code must select rgb
     * explicitly so the fourth component is never left implicit. */
    g_assert_nonnull(strstr(shader, "+ (i)*6].rgb"));
    g_assert_null(strstr(shader, "+ (i)*6].xyz"));

    /* Material alpha now comes from the lighting context, not a separate
     * uniform. */
    g_assert_nonnull(strstr(shader, "materialAlpha"));
    g_assert_null(strstr(shader, "material_alpha"));

    g_free(shader);
}

static void test_programmable_exceptional_values(void)
{
    const uint32_t nop_tokens[] = { 0, 0, 0, 1 };
    const uint32_t lit_tokens[] = { 0, 7u << 25, 0, (1u << 28) | 1u };
    MString *header = mstring_new();
    MString *body = mstring_new();

    pgraph_glsl_gen_vsh_prog(0x2078, nop_tokens, 1, header, body);
    const char *shader = mstring_get_str(header);
    g_assert_nonnull(strstr(shader, "nv2a_mul4"));
    g_assert_nonnull(strstr(shader, "nv2a_add4"));
    g_assert_nonnull(strstr(shader, "nv2a_sort_key"));
    g_assert_nonnull(strstr(shader, "nv2a_sort_keys"));
    g_assert_nonnull(strstr(shader, "nv2a_sum4_hw"));
    g_assert_nonnull(strstr(shader, "nv2a_reciprocal"));
    g_assert_nonnull(strstr(shader, "_read_const"));
    g_assert_nonnull(strstr(shader, "_NEG"));
    g_assert_null(strstr(shader, "nv2a_exp2_frac_table"));
    g_assert_null(strstr(shader, "nv2a_log2_mantissa_table"));

    mstring_unref(header);
    mstring_unref(body);

    header = mstring_new();
    body = mstring_new();
    pgraph_glsl_gen_vsh_prog(0x2078, lit_tokens, 1, header, body);
    shader = mstring_get_str(header);
    g_assert_nonnull(strstr(shader, "nv2a_exp2_frac_table[33]"));
    g_assert_nonnull(strstr(shader, "nv2a_log2_mantissa_table[33]"));
    g_assert_nonnull(strstr(shader, "nv2a_lit_power_z"));
    g_assert_nonnull(strstr(shader, "vec4 _LIT(vec4 src)"));
    mstring_unref(header);
    mstring_unref(body);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/shaders/two-sided", test_two_sided_lighting);
    g_test_add_func("/xgrid/shaders/single-sided",
                    test_single_sided_lighting_has_no_back_terms);
    g_test_add_func("/xgrid/shaders/swizzles",
                    test_color_swizzles_and_material_alpha);
    g_test_add_func("/xgrid/shaders/texture-swizzle",
                    test_texture_component_swizzle);
    g_test_add_func("/xgrid/shaders/texture-swizzle-permute",
                    test_texture_component_swizzle_permute);
    g_test_add_func("/xgrid/shaders/texture-swizzle-identity",
                    test_texture_component_swizzle_identity);
    g_test_add_func("/xgrid/shaders/texture-swizzle-depth",
                    test_shadow_depth_component_swizzle);
    g_test_add_func("/xgrid/shaders/texture-yb16ya16",
                    test_yb16ya16_texture_encoding);
    g_test_add_func("/xgrid/shaders/degenerate-primitives",
                    test_degenerate_primitive_suppression);
    g_test_add_func("/xgrid/shaders/combiner-clamping",
                    test_combiner_output_clamping);
    g_test_add_func("/xgrid/shaders/programmable-exceptional-values",
                    test_programmable_exceptional_values);
    return g_test_run();
}
