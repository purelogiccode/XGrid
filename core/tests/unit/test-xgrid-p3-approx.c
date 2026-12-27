/*
 * XGrid Pentium III SSE reciprocal/rsqrt approximation tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/cpu/xgrid-p3-approx.h"

static void test_rcp_known_values(void)
{
    /* Normal values: the console's approximation is not 1/x. */
    g_assert_cmpuint(xgrid_p3_rcp(0x3f800000u), ==, 0x3f7ff000u); /* 1.0 */
    g_assert_cmpuint(xgrid_p3_rcp(0x40000000u), ==, 0x3efff000u); /* 2.0 */
    g_assert_cmpuint(xgrid_p3_rcp(0x40400000u), ==, 0x3eaaa000u); /* 3.0 */
    g_assert_cmpuint(xgrid_p3_rcp(0x40800000u), ==, 0x3e7ff000u); /* 4.0 */
    g_assert_cmpuint(xgrid_p3_rcp(0x3f000000u), ==, 0x3ffff000u); /* 0.5 */
    g_assert_cmpuint(xgrid_p3_rcp(0xbf800000u), ==, 0xbf7ff000u); /* -1.0 */
}

static void test_rcp_special_values(void)
{
    /* Zero and denormals produce a signed infinity. */
    g_assert_cmpuint(xgrid_p3_rcp(0x00000000u), ==, 0x7f800000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x80000000u), ==, 0xff800000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x00000001u), ==, 0x7f800000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x80000001u), ==, 0xff800000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x007fffffu), ==, 0x7f800000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x807fffffu), ==, 0xff800000u);

    /* Infinities produce signed zero. */
    g_assert_cmpuint(xgrid_p3_rcp(0x7f800000u), ==, 0x00000000u);
    g_assert_cmpuint(xgrid_p3_rcp(0xff800000u), ==, 0x80000000u);

    /* NaNs are quieted while keeping sign and payload. */
    g_assert_cmpuint(xgrid_p3_rcp(0x7f800001u), ==, 0x7fc00001u);
    g_assert_cmpuint(xgrid_p3_rcp(0xff800001u), ==, 0xffc00001u);
    g_assert_cmpuint(xgrid_p3_rcp(0x7fc12345u), ==, 0x7fc12345u);
    g_assert_cmpuint(xgrid_p3_rcp(0xffc12345u), ==, 0xffc12345u);

    /* Large normals underflow to signed zero; the range boundary stays. */
    g_assert_cmpuint(xgrid_p3_rcp(0x7f7fffffu), ==, 0x00000000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x7e800000u), ==, 0x00000000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x7e7fffffu), ==, 0x00800800u);
    g_assert_cmpuint(xgrid_p3_rcp(0x00800000u), ==, 0x7e7ff000u);
    g_assert_cmpuint(xgrid_p3_rcp(0x80800000u), ==, 0xfe7ff000u);
}

static void test_rsqrt_known_values(void)
{
    g_assert_cmpuint(xgrid_p3_rsqrt(0x3f800000u), ==, 0x3f7ff000u); /* 1.0 */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x40000000u), ==, 0x3f34f800u); /* 2.0 */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x40400000u), ==, 0x3f13c800u); /* 3.0 */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x40800000u), ==, 0x3efff000u); /* 4.0 */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x3f000000u), ==, 0x3fb4f800u); /* 0.5 */
    g_assert_cmpuint(xgrid_p3_rsqrt(0xbf800000u), ==, 0xffc00000u); /* -1.0 */
}

static void test_rsqrt_special_values(void)
{
    /* Zero and denormals produce a signed infinity. */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x00000000u), ==, 0x7f800000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x80000000u), ==, 0xff800000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x00000001u), ==, 0x7f800000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x80000001u), ==, 0xff800000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x007fffffu), ==, 0x7f800000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x807fffffu), ==, 0xff800000u);

    /* +infinity produces zero; negative values produce the default NaN. */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x7f800000u), ==, 0x00000000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0xff800000u), ==, 0xffc00000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x80800000u), ==, 0xffc00000u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0xbf800000u), ==, 0xffc00000u);

    /* NaNs are quieted while keeping sign and payload. */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x7f800001u), ==, 0x7fc00001u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0xff800001u), ==, 0xffc00001u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x7fc12345u), ==, 0x7fc12345u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0xffc12345u), ==, 0xffc12345u);

    /* Extreme normal exponents use the matching table and exponent. */
    g_assert_cmpuint(xgrid_p3_rsqrt(0x7f7fffffu), ==, 0x1f800800u);
    g_assert_cmpuint(xgrid_p3_rsqrt(0x00800000u), ==, 0x5efff000u);
}

static void test_all_table_indices(void)
{
    for (uint32_t i = 0; i < 2048; i++) {
        const uint32_t x = (127u << 23) | (i << 12);
        const uint32_t expect = (uint32_t)xgrid_p3_rcp_table[i] << 8;

        g_assert_cmpuint(xgrid_p3_rcp(x) & 0x007fffffu, ==, expect);
    }

    /* Odd exponent selects rsqrt_table1, even selects rsqrt_table0. */
    for (uint32_t i = 0; i < 1024; i++) {
        const uint32_t odd = (127u << 23) | (i << 13);
        const uint32_t even = (128u << 23) | (i << 13);

        g_assert_cmpuint(xgrid_p3_rsqrt(odd) & 0x007fffffu, ==,
                         (uint32_t)xgrid_p3_rsqrt_table1[i] << 8);
        g_assert_cmpuint(xgrid_p3_rsqrt(even) & 0x007fffffu, ==,
                         (uint32_t)xgrid_p3_rsqrt_table0[i] << 8);
    }
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/p3-approx/rcp-known", test_rcp_known_values);
    g_test_add_func("/xgrid/p3-approx/rcp-special", test_rcp_special_values);
    g_test_add_func("/xgrid/p3-approx/rsqrt-known", test_rsqrt_known_values);
    g_test_add_func("/xgrid/p3-approx/rsqrt-special",
                    test_rsqrt_special_values);
    g_test_add_func("/xgrid/p3-approx/all-table-indices",
                    test_all_table_indices);
    return g_test_run();
}
