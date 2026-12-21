/*
 * XGrid NV2A image blit clip tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../hw/xbox/nv2a/pgraph/blit-clip.h"

static void test_inside_no_clip(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 20, .out_y = 25,
                           .width = 128, .height = 128 };
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 20, 25, 640, 480));
    g_assert_cmpuint(rect.in_x, ==, 8);
    g_assert_cmpuint(rect.in_y, ==, 8);
    g_assert_cmpuint(rect.out_x, ==, 20);
    g_assert_cmpuint(rect.out_y, ==, 25);
    g_assert_cmpuint(rect.width, ==, 128);
    g_assert_cmpuint(rect.height, ==, 128);
}

static void test_partial_clip_advances_source(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    /* Clip (44,24 16x24) relative to the destination. */
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 144, 224, 16, 24));
    g_assert_cmpuint(rect.in_x, ==, 8 + 44);
    g_assert_cmpuint(rect.in_y, ==, 8 + 24);
    g_assert_cmpuint(rect.out_x, ==, 144);
    g_assert_cmpuint(rect.out_y, ==, 224);
    g_assert_cmpuint(rect.width, ==, 16);
    g_assert_cmpuint(rect.height, ==, 24);
}

static void test_clip_extends_past_destination(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 164, 264, 640, 480));
    g_assert_cmpuint(rect.in_x, ==, 8 + 64);
    g_assert_cmpuint(rect.in_y, ==, 8 + 64);
    g_assert_cmpuint(rect.out_x, ==, 164);
    g_assert_cmpuint(rect.out_y, ==, 264);
    g_assert_cmpuint(rect.width, ==, 64);
    g_assert_cmpuint(rect.height, ==, 64);
}

static void test_empty_clip_writes_nothing(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    g_assert_false(pgraph_blit_clip_rectangle(&rect, 164, 264, 0, 0));
    g_assert_false(pgraph_blit_clip_rectangle(&rect, 164, 264, 0, 10));
    g_assert_false(pgraph_blit_clip_rectangle(&rect, 10000, 10000, 64, 64));
}

static void test_single_pixel_clip(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 164, 264, 1, 1));
    g_assert_cmpuint(rect.in_x, ==, 8 + 64);
    g_assert_cmpuint(rect.in_y, ==, 8 + 64);
    g_assert_cmpuint(rect.out_x, ==, 164);
    g_assert_cmpuint(rect.out_y, ==, 264);
    g_assert_cmpuint(rect.width, ==, 1);
    g_assert_cmpuint(rect.height, ==, 1);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/pgraph/blit-clip/inside",
                    test_inside_no_clip);
    g_test_add_func("/xgrid/pgraph/blit-clip/partial",
                    test_partial_clip_advances_source);
    g_test_add_func("/xgrid/pgraph/blit-clip/extends",
                    test_clip_extends_past_destination);
    g_test_add_func("/xgrid/pgraph/blit-clip/empty",
                    test_empty_clip_writes_nothing);
    g_test_add_func("/xgrid/pgraph/blit-clip/single-pixel",
                    test_single_pixel_clip);
    return g_test_run();
}
