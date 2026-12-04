/*
 * XGrid host input contract tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/input/xgrid-host-input.h"
#include "xgrid-core/input/xgrid-input.h"

bool xgrid_input_enabled(void)
{
    return false;
}

bool xgrid_input_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                      int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt)
{
    (void)pad;
    (void)buttons;
    (void)lx;
    (void)ly;
    (void)rx;
    (void)ry;
    (void)lt;
    (void)rt;
    return false;
}

bool xgrid_input_write_rumble(int pad, uint16_t left, uint16_t right)
{
    (void)pad;
    (void)left;
    (void)right;
    return true;
}

static bool fake_read(void *opaque, int pad, XGridHostPad *out)
{
    (void)opaque;
    out->buttons = 0x1234u + pad;
    out->lstick_x = 11;
    out->lstick_y = 22;
    out->rstick_x = 33;
    out->rstick_y = 44;
    out->left_trigger = 55;
    out->right_trigger = 66;
    return true;
}

static void fake_rumble(void *opaque, int pad, uint16_t left, uint16_t right)
{
    int *seen = opaque;

    seen[0] = pad;
    seen[1] = left;
    seen[2] = right;
}

static void test_source_dispatch(void)
{
    XGridHostPad pad = { 0 };
    int seen[3] = { -1, -1, -1 };
    const XGridHostInputSource source = {
        .name = "test",
        .read = fake_read,
        .rumble = fake_rumble,
    };

    g_unsetenv("XGRID_INPUT_SHM");
    xgrid_host_input_set_source(NULL);
    g_assert_cmpstr(xgrid_host_input_source_name(), ==, "none");
    g_assert_false(xgrid_host_input_read(NULL, 0, &pad));

    xgrid_host_input_set_source(&source);
    g_assert_cmpstr(xgrid_host_input_source_name(), ==, "test");
    g_assert_true(xgrid_host_input_read(NULL, 2, &pad));
    g_assert_cmpuint(pad.buttons, ==, 0x1236u);
    g_assert_cmpint(pad.lstick_x, ==, 11);
    g_assert_cmpint(pad.right_trigger, ==, 66);

    xgrid_host_input_rumble(seen, 3, 100, 200);
    g_assert_cmpint(seen[0], ==, 3);
    g_assert_cmpint(seen[1], ==, 100);
    g_assert_cmpint(seen[2], ==, 200);

    xgrid_host_input_set_source(NULL);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/host-input/source", test_source_dispatch);
    return g_test_run();
}
