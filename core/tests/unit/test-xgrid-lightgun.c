/*
 * XGrid light-gun aim/reload tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/input/xgrid-lightgun.h"

static void test_pointer_aim_and_center(void)
{
    XGridLightgunState state = { 0 };
    XGridLightgunSample sample = { 0 };
    XGridLightgunOutput out;

    sample.pointer_over_picture = true;
    sample.pointer_x = 0.25f;
    sample.pointer_y = -0.5f;
    sample.pointer_trigger = true;
    xgrid_lightgun_update(&state, 1000, &sample, &out);

    g_assert_true(out.on_screen);
    g_assert_true(out.trigger);
    g_assert_cmpint(out.lx, >, 0);
    g_assert_cmpint(out.ly, >, 0);
    g_assert_cmpint(out.lx, ==, 8192);
    g_assert_cmpint(out.ly, ==, 16384);

    /* Pointer at the centre must still be distinguishable from off-screen. */
    sample.pointer_x = 0.0f;
    sample.pointer_y = 0.0f;
    sample.pointer_trigger = false;
    xgrid_lightgun_update(&state, 1016, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_cmpint(out.lx, ==, 1);
    g_assert_cmpint(out.ly, ==, 0);

    /* Off-screen with no controller aim reports no light and (0, 0). */
    sample.pointer_over_picture = false;
    xgrid_lightgun_update(&state, 1032, &sample, &out);
    g_assert_false(out.on_screen);
    g_assert_cmpint(out.lx, ==, 0);
    g_assert_cmpint(out.ly, ==, 0);
}

static void test_controller_movement(void)
{
    XGridLightgunState state = { 0 };
    XGridLightgunSample sample = { 0 };
    XGridLightgunOutput out;

    sample.move_x = 0.5f;
    sample.move_y = 0.5f;
    xgrid_lightgun_update(&state, 1000, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_cmpint(out.lx, ==, 1); /* center kept distinct from off-screen */
    g_assert_cmpint(out.ly, ==, 0);

    /* Steps are capped at 100 ms and clamp at the picture edge. */
    for (int64_t ms = 1016; ms <= 1516; ms += 100) {
        xgrid_lightgun_update(&state, ms, &sample, &out);
    }
    xgrid_lightgun_update(&state, 1516, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_cmpint(out.lx, ==, 32767);
    g_assert_cmpint(out.ly, ==, -32767);

    /* Releasing the stick keeps pointing at the last place with the gun. */
    sample.move_x = 0.0f;
    sample.move_y = 1.0f;
    xgrid_lightgun_update(&state, 1532, &sample, &out);
    g_assert_true(out.on_screen);
    sample.move_x = 0.0f;
    sample.move_y = 0.0f;
    xgrid_lightgun_update(&state, 1548, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_cmpint(out.lx, ==, 32767);
}

static void test_reload_offscreen_and_fire(void)
{
    XGridLightgunState state = { 0 };
    XGridLightgunSample sample = { 0 };
    XGridLightgunOutput out;

    sample.pointer_over_picture = true;
    sample.pointer_x = 0.2f;
    sample.pointer_y = 0.2f;
    xgrid_lightgun_update(&state, 1000, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_false(out.trigger);

    sample.pointer_reload = true;
    xgrid_lightgun_update(&state, 1016, &sample, &out);
    g_assert_false(out.on_screen);
    g_assert_false(out.trigger);
    g_assert_cmpint(out.lx, ==, 0);
    g_assert_cmpint(out.ly, ==, 0);

    xgrid_lightgun_update(&state, 1046, &sample, &out);
    g_assert_false(out.on_screen);
    g_assert_true(out.trigger);

    xgrid_lightgun_update(&state, 1166, &sample, &out);
    g_assert_false(out.on_screen);
    g_assert_true(out.trigger);

    sample.pointer_reload = false;
    xgrid_lightgun_update(&state, 1167, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_false(out.trigger);

    xgrid_lightgun_update(&state, 1170, &sample, &out);
    g_assert_true(out.on_screen);
    g_assert_false(out.trigger);

    /* Pressing the reload again after release starts a new off-screen window. */
    sample.pointer_reload = true;
    xgrid_lightgun_update(&state, 1200, &sample, &out);
    g_assert_false(out.on_screen);
    g_assert_false(out.trigger);
    xgrid_lightgun_update(&state, 1231, &sample, &out);
    g_assert_true(out.trigger);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/lightgun/pointer", test_pointer_aim_and_center);
    g_test_add_func("/xgrid/lightgun/controller", test_controller_movement);
    g_test_add_func("/xgrid/lightgun/reload", test_reload_offscreen_and_fire);
    return g_test_run();
}
