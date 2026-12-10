/*
 * Unit tests for Xbox NV2A GLSL point-sprite texture coordinates
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/pgraph/glsl/psh.h"

static void test_point_sprite_flips_vertical_coordinate(void)
{
    MString *vars = mstring_new();

    pgraph_glsl_append_point_sprite_coord(vars);

    const char *text = mstring_get_str(vars);
    g_assert_nonnull(strstr(text, "gl_PointCoord.x"));
    g_assert_nonnull(strstr(text, "1.0 - gl_PointCoord.y"));

    mstring_unref(vars);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/nv2a/glsl-point-sprite/flips-vertical-coordinate",
                    test_point_sprite_flips_vertical_coordinate);
    return g_test_run();
}
