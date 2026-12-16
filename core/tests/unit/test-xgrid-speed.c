/*
 * XGrid fast-forward speed and clock-scaling tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-speed.h"

static void test_clamp(void)
{
    g_assert_cmpint(xgrid_speed_clamp(-4), ==, XGRID_SPEED_MIN);
    g_assert_cmpint(xgrid_speed_clamp(0), ==, 1);
    g_assert_cmpint(xgrid_speed_clamp(1), ==, 1);
    g_assert_cmpint(xgrid_speed_clamp(4), ==, 4);
    g_assert_cmpint(xgrid_speed_clamp(8), ==, 8);
    g_assert_cmpint(xgrid_speed_clamp(9), ==, XGRID_SPEED_MAX);
}

static void test_cycle(void)
{
    g_assert_cmpint(xgrid_speed_next_cycle(1), ==, 4);
    g_assert_cmpint(xgrid_speed_next_cycle(4), ==, 8);
    g_assert_cmpint(xgrid_speed_next_cycle(8), ==, 1);
    g_assert_cmpint(xgrid_speed_next_cycle(0), ==, 4);
    g_assert_cmpint(xgrid_speed_next_cycle(2), ==, 4);
    g_assert_cmpint(xgrid_speed_next_cycle(5), ==, 8);
    g_assert_cmpint(xgrid_speed_next_cycle(12), ==, 1);
}

static void test_virtual_clock_round_trip_is_continuous(void)
{
    int64_t raw = 1000;
    int64_t base = 0;
    int64_t anchor = 0;
    int scale = 1;

    /* 1x: the initial anchor still maps the raw clock one-to-one. */
    g_assert_cmpint(xgrid_speed_apply_virtual_scale(raw, scale, base, anchor),
                    ==, raw);

    /* 1x -> 4x anchors at the current virtual time. */
    base = xgrid_speed_apply_virtual_scale(raw, scale, base, anchor);
    anchor = raw;
    scale = 4;
    raw += 250;
    g_assert_cmpint(xgrid_speed_apply_virtual_scale(raw, scale, base, anchor),
                    ==, 2000);

    /* 4x -> 1x must keep the virtual time instead of snapping back to raw. */
    base = xgrid_speed_apply_virtual_scale(raw, scale, base, anchor);
    anchor = raw;
    scale = 1;
    g_assert_cmpint(xgrid_speed_apply_virtual_scale(raw, scale, base, anchor),
                    ==, 2000);
    /* If 1x returned the raw clock, this reading would jump back to 1250. */
    g_assert_cmpint(raw, ==, 1250);
    raw += 250;
    g_assert_cmpint(xgrid_speed_apply_virtual_scale(raw, scale, base, anchor),
                    ==, 2250);

    /* Repeated 1x -> 8x -> 1x transitions stay continuous too. */
    base = xgrid_speed_apply_virtual_scale(raw, scale, base, anchor);
    anchor = raw;
    scale = 8;
    raw += 100;
    g_assert_cmpint(xgrid_speed_apply_virtual_scale(raw, scale, base, anchor),
                    ==, 3050);
    base = xgrid_speed_apply_virtual_scale(raw, scale, base, anchor);
    anchor = raw;
    scale = 1;
    g_assert_cmpint(xgrid_speed_apply_virtual_scale(raw, scale, base, anchor),
                    ==, 3050);
}

static void test_virtual_delay_converts_to_host_timeout(void)
{
    const int64_t max = INT64_MAX;

    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(0, 4), ==, 0);
    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(-10, 4), ==, 0);
    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(1000, 1), ==, 1000);
    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(1000, 4), ==, 250);
    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(1001, 4), ==, 251);
    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(1, 8), ==, 1);
    g_assert_cmpint(xgrid_speed_virtual_delay_to_host_ns(max, 8), ==,
                    max / 8 + 1);
}

static void test_speed_label(void)
{
    char label[64];

    xgrid_speed_format_label(label, sizeof(label), 1);
    g_assert_nonnull(strstr(label, "Normal"));
    g_assert_nonnull(strstr(label, "1x"));

    xgrid_speed_format_label(label, sizeof(label), 4);
    g_assert_nonnull(strstr(label, "x4"));

    xgrid_speed_format_label(label, sizeof(label), 8);
    g_assert_nonnull(strstr(label, "x8"));

    xgrid_speed_format_label(label, sizeof(label), 0);
    g_assert_nonnull(strstr(label, "Normal"));

    xgrid_speed_format_label(label, sizeof(label), 12);
    g_assert_nonnull(strstr(label, "x8"));

    /* NULL and zero-sized buffers are ignored. */
    xgrid_speed_format_label(NULL, sizeof(label), 4);
    xgrid_speed_format_label(label, 0, 4);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/speed/clamp", test_clamp);
    g_test_add_func("/xgrid/speed/cycle", test_cycle);
    g_test_add_func("/xgrid/speed/virtual-clock-continuity",
                    test_virtual_clock_round_trip_is_continuous);
    g_test_add_func("/xgrid/speed/host-timeout",
                    test_virtual_delay_converts_to_host_timeout);
    g_test_add_func("/xgrid/speed/label", test_speed_label);

    return g_test_run();
}
