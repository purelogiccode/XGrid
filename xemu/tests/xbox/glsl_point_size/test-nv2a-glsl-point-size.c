/*
 * Unit tests for Xbox NV2A GLSL point-size emission
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/pgraph/glsl/vsh.h"

void pgraph_get_inline_values(PGRAPHState *pg, uint16_t attrs,
                              float values[NV2A_VERTEXSHADER_ATTRIBUTES][4],
                              int *count);

void pgraph_get_inline_values(PGRAPHState *pg, uint16_t attrs,
                              float values[NV2A_VERTEXSHADER_ATTRIBUTES][4],
                              int *count)
{
    (void)pg;
    (void)attrs;
    (void)values;
    if (count != NULL) {
        *count = 0;
    }
}

static MString *generate_fixed_function(bool point_params, unsigned int scale)
{
    VshState state = { 0 };
    state.is_fixed_function = true;
    state.surface_scale_factor = scale;
    state.point_params_enable = point_params;
    state.point_size = 4.0f;
    state.fog_enable = false;

    GenVshGlslOptions opts = { 0 };
    return pgraph_glsl_gen_vsh(&state, opts);
}

static void test_fixed_point_size_scales_at_assignment(void)
{
    MString *source = generate_fixed_function(false, 3);
    const char *text = mstring_get_str(source);

    g_assert_nonnull(strstr(text, "oPts.x = 4.000000;"));
    g_assert_nonnull(strstr(text, "gl_PointSize = oPts.x * 3;"));
    g_assert_null(strstr(text, "oPts.x = 4.000000 * 3;"));

    mstring_unref(source);
}

static void test_point_params_scale_at_assignment(void)
{
    MString *source = generate_fixed_function(true, 3);
    const char *text = mstring_get_str(source);

    g_assert_nonnull(strstr(text, "pointParams[3]"));
    g_assert_nonnull(strstr(text, "gl_PointSize = oPts.x * 3;"));
    g_assert_null(strstr(text, "ptMaxSize) * 3;"));

    mstring_unref(source);
}

static void test_native_scale_keeps_point_size(void)
{
    MString *source = generate_fixed_function(false, 1);
    const char *text = mstring_get_str(source);

    g_assert_nonnull(strstr(text, "gl_PointSize = oPts.x * 1;"));

    mstring_unref(source);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/nv2a/glsl-point-size/fixed-size-scales-at-assignment",
                    test_fixed_point_size_scales_at_assignment);
    g_test_add_func("/nv2a/glsl-point-size/point-params-scale-at-assignment",
                    test_point_params_scale_at_assignment);
    g_test_add_func("/nv2a/glsl-point-size/native-scale-keeps-point-size",
                    test_native_scale_keeps_point_size);
    return g_test_run();
}
