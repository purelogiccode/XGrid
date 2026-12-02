/*
 * Unit tests for Xbox NV2A inline vertex attribute conversion
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include <math.h>
#include "hw/xbox/nv2a/nv2a_int.h"
#include "hw/xbox/nv2a/nv2a_regs.h"
#include "hw/xbox/nv2a/pgraph/pgraph.h"

#define EPSILON 0.0001f

static void assert_float_near(float actual, float expected)
{
    g_assert_true(fabsf(actual - expected) <= EPSILON);
}

void pgraph_check_within_begin_end_block(PGRAPHState *pg)
{
    (void)pg;
}

static void test_ub_d3d_reorders_bgra(void)
{
    VertexAttribute attr = {
        .format = NV097_SET_VERTEX_DATA_ARRAY_FORMAT_TYPE_UB_D3D,
        .count = 4,
    };
    const uint8_t data[4] = { 0x11, 0x22, 0x33, 0x44 };

    pgraph_update_inline_value(&attr, data);

    assert_float_near(attr.inline_value[0], 0x33 / 255.0f);
    assert_float_near(attr.inline_value[1], 0x22 / 255.0f);
    assert_float_near(attr.inline_value[2], 0x11 / 255.0f);
    assert_float_near(attr.inline_value[3], 0x44 / 255.0f);
}

static void test_ub_ogl_keeps_rgba(void)
{
    VertexAttribute attr = {
        .format = NV097_SET_VERTEX_DATA_ARRAY_FORMAT_TYPE_UB_OGL,
        .count = 4,
    };
    const uint8_t data[4] = { 0x11, 0x22, 0x33, 0x44 };

    pgraph_update_inline_value(&attr, data);

    assert_float_near(attr.inline_value[0], 0x11 / 255.0f);
    assert_float_near(attr.inline_value[1], 0x22 / 255.0f);
    assert_float_near(attr.inline_value[2], 0x33 / 255.0f);
    assert_float_near(attr.inline_value[3], 0x44 / 255.0f);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/nv2a/vertex-inline/ub-d3d-reorders-bgra",
                    test_ub_d3d_reorders_bgra);
    g_test_add_func("/nv2a/vertex-inline/ub-ogl-keeps-rgba",
                    test_ub_ogl_keeps_rgba);
    return g_test_run();
}
