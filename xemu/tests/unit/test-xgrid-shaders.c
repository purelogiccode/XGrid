/*
 * XGrid fixed-function shader generation tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../hw/xbox/nv2a/pgraph/glsl/vsh-ff.h"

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

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/shaders/two-sided", test_two_sided_lighting);
    g_test_add_func("/xgrid/shaders/single-sided",
                    test_single_sided_lighting_has_no_back_terms);
    g_test_add_func("/xgrid/shaders/swizzles",
                    test_color_swizzles_and_material_alpha);
    return g_test_run();
}
