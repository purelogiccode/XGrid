/*
 * XGrid Vulkan debug capability and quirk override parser tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../hw/xbox/nv2a/pgraph/vk/overrides.h"

static void test_names(void)
{
    PGRAPHVkCapability cap = PGRAPH_VK_CAP__COUNT;
    PGRAPHVkQuirk quirk = PGRAPH_VK_QUIRK__COUNT;

    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_EDS1), ==, "eds1");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_VIDS), ==, "vids");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_GPL), ==, "gpl");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_CBC), ==, "cbc");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_MEMORY_BUDGET), ==,
                    "mem_budget");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_PRESENT_ID), ==,
                    "present_id");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_PRESENT_WAIT), ==,
                    "present_wait");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_IMAGE_VIEW_SWIZZLE),
                    ==, "swizzle");
    g_assert_cmpstr(pgraph_vk_capability_name(PGRAPH_VK_CAP_VK13), ==, "vk13");
    g_assert_null(pgraph_vk_capability_name(PGRAPH_VK_CAP__COUNT));

    g_assert_cmpstr(pgraph_vk_quirk_name(PGRAPH_VK_QUIRK_NO_EDS1), ==,
                    "no_eds1");
    g_assert_cmpstr(pgraph_vk_quirk_name(PGRAPH_VK_QUIRK_NO_VIDS), ==,
                    "no_vids");
    g_assert_cmpstr(pgraph_vk_quirk_name(PGRAPH_VK_QUIRK_NO_GPL), ==, "no_gpl");
    g_assert_cmpstr(pgraph_vk_quirk_name(PGRAPH_VK_QUIRK_NO_INTERP), ==,
                    "no_interp");
    g_assert_cmpstr(pgraph_vk_quirk_name(PGRAPH_VK_QUIRK_LINEAR_DISPLAY), ==,
                    "linear_display");
    g_assert_null(pgraph_vk_quirk_name(PGRAPH_VK_QUIRK__COUNT));

    g_assert_true(pgraph_vk_capability_from_name("vids", &cap));
    g_assert_cmpint(cap, ==, PGRAPH_VK_CAP_VIDS);
    g_assert_false(pgraph_vk_capability_from_name("vids_extra", &cap));
    g_assert_false(pgraph_vk_capability_from_name(NULL, &cap));

    g_assert_true(pgraph_vk_quirk_from_name("no_interp", &quirk));
    g_assert_cmpint(quirk, ==, PGRAPH_VK_QUIRK_NO_INTERP);
    g_assert_false(pgraph_vk_quirk_from_name("no", &quirk));
    g_assert_false(pgraph_vk_quirk_from_name(NULL, &quirk));
}

static void test_capabilities_parse(void)
{
    const uint32_t eds1 = PGRAPH_VK_CAP_BIT(PGRAPH_VK_CAP_EDS1);
    const uint32_t vids = PGRAPH_VK_CAP_BIT(PGRAPH_VK_CAP_VIDS);
    const uint32_t gpl = PGRAPH_VK_CAP_BIT(PGRAPH_VK_CAP_GPL);
    const uint32_t cbc = PGRAPH_VK_CAP_BIT(PGRAPH_VK_CAP_CBC);

    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities(NULL), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities(""), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities(" ,\t\n"), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-eds1"), ==, eds1);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-eds1,-vids -gpl"),
                     ==, eds1 | vids | gpl);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-cbc,-cbc"), ==,
                     cbc);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-all"), ==,
                     PGRAPH_VK_CAP_ALL);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-all,-eds1"), ==,
                     PGRAPH_VK_CAP_ALL);

    /* Malformed or unknown tokens are ignored rather than failing launch. */
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("eds1"), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("+eds1"), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-"), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-bogus"), ==, 0);
    g_assert_cmpuint(pgraph_vk_parse_disabled_capabilities("-bogus,-vids"), ==,
                     vids);
}

static void test_quirks_apply(void)
{
    const uint32_t no_eds1 = PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_EDS1);
    const uint32_t no_vids = PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_VIDS);
    const uint32_t no_gpl = PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_GPL);
    const uint32_t no_interp = PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_INTERP);
    const uint32_t linear_display =
        PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_LINEAR_DISPLAY);

    g_assert_cmpuint(pgraph_vk_apply_quirks(0, NULL), ==, 0);
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_gpl, ""), ==, no_gpl);
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_gpl, "+no_gpl"), ==, no_gpl);
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_gpl, "-no_gpl"), ==, 0);
    g_assert_cmpuint(pgraph_vk_apply_quirks(0, "no_gpl"), ==, no_gpl);
    g_assert_cmpuint(pgraph_vk_apply_quirks(0, "+no_gpl, no_interp\tno_vids"),
                     ==, no_gpl | no_interp | no_vids);

    /* Later tokens win over earlier ones for the same name. */
    g_assert_cmpuint(pgraph_vk_apply_quirks(0, "+no_gpl,-no_gpl,+no_gpl"), ==,
                     no_gpl);
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_gpl, "-no_gpl,+no_gpl"), ==,
                     no_gpl);

    g_assert_cmpuint(pgraph_vk_apply_quirks(0, "all"), ==, PGRAPH_VK_QUIRK_ALL);
    g_assert_cmpuint(pgraph_vk_apply_quirks(0, "+all"), ==,
                     PGRAPH_VK_QUIRK_ALL);
    g_assert_cmpuint(pgraph_vk_apply_quirks(PGRAPH_VK_QUIRK_ALL, "-all"), ==,
                     0);
    g_assert_cmpuint(pgraph_vk_apply_quirks(linear_display, "-all,+no_interp"),
                     ==, no_interp);
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_eds1, "+all,-linear_display"),
                     ==, PGRAPH_VK_QUIRK_ALL & ~linear_display);

    /* Unknown or malformed tokens leave the defaults intact. */
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_gpl, "+bogus,-bogus"), ==,
                     no_gpl);
    g_assert_cmpuint(pgraph_vk_apply_quirks(no_gpl, "+,-"), ==, no_gpl);
}

static void test_format(void)
{
    char buf[64];

    pgraph_vk_format_disabled_capabilities(0, buf, sizeof(buf));
    g_assert_cmpstr(buf, ==, "none");

    pgraph_vk_format_disabled_capabilities(
        PGRAPH_VK_CAP_BIT(PGRAPH_VK_CAP_VIDS) |
            PGRAPH_VK_CAP_BIT(PGRAPH_VK_CAP_GPL),
        buf, sizeof(buf));
    g_assert_cmpstr(buf, ==, "vids,gpl");

    pgraph_vk_format_quirks(0, buf, sizeof(buf));
    g_assert_cmpstr(buf, ==, "none");

    pgraph_vk_format_quirks(
        PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_GPL) |
            PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_LINEAR_DISPLAY),
        buf, sizeof(buf));
    g_assert_cmpstr(buf, ==, "no_gpl,linear_display");

    /* Truncation stays NUL-terminated. */
    memset(buf, 'x', sizeof(buf));
    pgraph_vk_format_quirks(PGRAPH_VK_QUIRK_ALL, buf, 8);
    g_assert_cmpuint(strlen(buf), <, 8);
    g_assert_cmpstr(buf, ==, "no_eds1");
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/vk/overrides/names", test_names);
    g_test_add_func("/xgrid/vk/overrides/caps", test_capabilities_parse);
    g_test_add_func("/xgrid/vk/overrides/quirks", test_quirks_apply);
    g_test_add_func("/xgrid/vk/overrides/format", test_format);

    return g_test_run();
}
