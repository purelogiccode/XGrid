/*
 * XGrid PVIDEO overlay state tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-pvideo.h"
#include "../../hw/xbox/nv2a/nv2a_regs.h"

static void set_overlay_regs(uint32_t *regs, unsigned int index,
                             uint32_t base, uint32_t offset, uint32_t pitch,
                             uint32_t in_w, uint32_t in_h, uint32_t out_w,
                             uint32_t out_h, uint32_t color_keyed)
{
    regs[NV_PVIDEO_BASE + index * 4] = base;
    regs[NV_PVIDEO_LIMIT + index * 4] = 0x07FFFFFF;
    regs[NV_PVIDEO_OFFSET + index * 4] = offset;
    regs[NV_PVIDEO_SIZE_IN + index * 4] =
        (in_w & NV_PVIDEO_SIZE_IN_WIDTH) |
        ((in_h << 16) & NV_PVIDEO_SIZE_IN_HEIGHT);
    regs[NV_PVIDEO_POINT_IN + index * 4] = 0;
    regs[NV_PVIDEO_DS_DX + index * 4] = NV_PVIDEO_DIN_DOUT_UNITY;
    regs[NV_PVIDEO_DT_DY + index * 4] = NV_PVIDEO_DIN_DOUT_UNITY;
    regs[NV_PVIDEO_POINT_OUT + index * 4] = 0;
    regs[NV_PVIDEO_SIZE_OUT + index * 4] =
        (out_w & NV_PVIDEO_SIZE_OUT_WIDTH) |
        ((out_h << 16) & NV_PVIDEO_SIZE_OUT_HEIGHT);
    regs[NV_PVIDEO_FORMAT + index * 4] =
        (pitch & NV_PVIDEO_FORMAT_PITCH) |
        ((color_keyed ? 1u : 0u) << 20) |
        ((uint32_t)NV_PVIDEO_FORMAT_COLOR_LE_CR8YB8CB8YA8 << 16);
}

static void test_overlay_registers(void)
{
    uint32_t regs[0x1000] = { 0 };
    XGridPvideoOverlayState state;

    set_overlay_regs(regs, 0, 0x1000, 0x2000, 0x500, 320, 240, 640, 480,
                     false);
    set_overlay_regs(regs, 1, 0x3000, 0x4000, 0x600, 160, 120, 320, 240,
                     true);
    regs[NV_PVIDEO_COLOR_KEY] = 0x00123456;
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_0_USE | NV_PVIDEO_BUFFER_1_USE;

    xgrid_pvideo_parse_overlay(regs, 0, &state);
    g_assert_true(state.enabled);
    g_assert_cmpuint(state.base, ==, 0x1000);
    g_assert_cmpuint(state.limit, ==, 0x07FFFFFF);
    g_assert_cmpuint(state.offset, ==, 0x2000);
    g_assert_cmpuint(state.pitch, ==, 0x500);
    g_assert_cmpint(state.in_width, ==, 320);
    g_assert_cmpint(state.in_height, ==, 240);
    g_assert_cmpint(state.out_width, ==, 640);
    g_assert_cmpint(state.out_height, ==, 480);
    g_assert_false(state.color_key_enabled);
    g_assert_cmpuint(state.color_key, ==, 0x123456);

    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_true(state.enabled);
    g_assert_cmpuint(state.base, ==, 0x3000);
    g_assert_cmpuint(state.offset, ==, 0x4000);
    g_assert_cmpuint(state.pitch, ==, 0x600);
    g_assert_cmpint(state.in_width, ==, 160);
    g_assert_cmpint(state.in_height, ==, 120);
    g_assert_cmpint(state.out_width, ==, 320);
    g_assert_cmpint(state.out_height, ==, 240);
    g_assert_true(state.color_key_enabled);
    g_assert_cmpuint(state.color_key, ==, 0x123456);
}

static void set_overlay_delta(uint32_t *regs, unsigned int index,
                              uint32_t in_w, uint32_t out_w,
                              uint32_t in_h, uint32_t out_h)
{
    regs[NV_PVIDEO_DS_DX + index * 4] = ((in_w - 1) << 20) / (out_w - 1);
    regs[NV_PVIDEO_DT_DY + index * 4] = ((in_h - 1) << 20) / (out_h - 1);
}

static void test_overlay_enable_and_sizes(void)
{
    uint32_t regs[0x1000] = { 0 };
    XGridPvideoOverlayState state;

    set_overlay_regs(regs, 1, 0, 0, 0x500, 320, 240, 640, 480, false);

    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_0_USE;
    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_false(state.enabled);

    /* SIZE_IN == 0xFFFFFFFF derives the input size from the output size. */
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_1_USE;
    regs[NV_PVIDEO_SIZE_IN + 4] = 0xFFFFFFFF;
    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_true(state.enabled);
    g_assert_cmpint(state.in_width, ==, 640);
    g_assert_cmpint(state.in_height, ==, 480);

    /* Non-unity deltas scale the derived input size from the output size. */
    set_overlay_regs(regs, 1, 0, 0, 0x500, 1280, 960, 640, 480, false);
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_1_USE;
    regs[NV_PVIDEO_SIZE_IN + 4] = 0xFFFFFFFF;
    set_overlay_delta(regs, 1, 1280, 640, 960, 480);
    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_true(state.enabled);
    g_assert_cmpint(state.in_width, ==, 1280);
    g_assert_cmpint(state.in_height, ==, 960);

    set_overlay_regs(regs, 1, 0, 0, 0x500, 160, 120, 640, 480, false);
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_1_USE;
    regs[NV_PVIDEO_SIZE_IN + 4] = 0xFFFFFFFF;
    set_overlay_delta(regs, 1, 160, 640, 120, 480);
    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_true(state.enabled);
    g_assert_cmpint(state.in_width, ==, 160);
    g_assert_cmpint(state.in_height, ==, 120);

    set_overlay_regs(regs, 1, 0, 0, 0x500, 640, 480, 128, 64, false);
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_1_USE;
    regs[NV_PVIDEO_SIZE_IN + 4] = 0xFFFFFFFF;
    set_overlay_delta(regs, 1, 640, 128, 480, 64);
    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_true(state.enabled);
    g_assert_cmpint(state.in_width, ==, 640);
    g_assert_cmpint(state.in_height, ==, 480);

    set_overlay_regs(regs, 1, 0, 0, 0x500, 640, 480, 320, 240, false);
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_1_USE;
    xgrid_pvideo_parse_overlay(regs, 1, &state);
    g_assert_true(state.enabled);
    g_assert_cmpint(state.in_width, ==, 320);
    g_assert_cmpint(state.in_height, ==, 240);
}

static void test_overlay_upload_cache(void)
{
    uint32_t regs[0x1000] = { 0 };
    XGridPvideoOverlayState state;
    XGridPvideoUploadCache cache = { 0 };

    set_overlay_regs(regs, 0, 0x1000, 0x2000, 0x500, 320, 240, 640, 480,
                     false);
    regs[NV_PVIDEO_COLOR_KEY] = 0x00123456;
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_0_USE;
    xgrid_pvideo_parse_overlay(regs, 0, &state);

    g_assert_false(xgrid_pvideo_upload_cache_matches(&cache, &state));
    xgrid_pvideo_upload_cache_update(&cache, &state);
    g_assert_true(xgrid_pvideo_upload_cache_matches(&cache, &state));

    state.color_key = 0x00abcdef;
    g_assert_false(xgrid_pvideo_upload_cache_matches(&cache, &state));
    xgrid_pvideo_upload_cache_update(&cache, &state);
    g_assert_true(xgrid_pvideo_upload_cache_matches(&cache, &state));

    state.base += 0x1000;
    g_assert_false(xgrid_pvideo_upload_cache_matches(&cache, &state));
    xgrid_pvideo_upload_cache_update(&cache, &state);
    g_assert_true(xgrid_pvideo_upload_cache_matches(&cache, &state));

    state.pitch += 0x40;
    g_assert_false(xgrid_pvideo_upload_cache_matches(&cache, &state));
    xgrid_pvideo_upload_cache_update(&cache, &state);
    g_assert_true(xgrid_pvideo_upload_cache_matches(&cache, &state));

    state.in_width += 2;
    g_assert_false(xgrid_pvideo_upload_cache_matches(&cache, &state));
    xgrid_pvideo_upload_cache_update(&cache, &state);
    g_assert_true(xgrid_pvideo_upload_cache_matches(&cache, &state));
}

static void test_overlay_reset(void)
{
    uint32_t regs[0x1000] = { 0 };
    XGridPvideoOverlayState state;

    set_overlay_regs(regs, 0, 0x1000, 0x2000, 0x500, 320, 240, 640, 480,
                     false);
    regs[NV_PVIDEO_COLOR_KEY] = 0x00123456;
    regs[NV_PVIDEO_BUFFER] = NV_PVIDEO_BUFFER_0_USE;

    xgrid_pvideo_reset(regs);

    for (unsigned int i = 0; i < XGRID_PVIDEO_REG_COUNT; i++) {
        g_assert_cmpuint(regs[i], ==, 0);
    }
    xgrid_pvideo_parse_overlay(regs, 0, &state);
    g_assert_false(state.enabled);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/pvideo/overlay-registers",
                    test_overlay_registers);
    g_test_add_func("/xgrid/pvideo/enable-and-sizes",
                    test_overlay_enable_and_sizes);
    g_test_add_func("/xgrid/pvideo/upload-cache",
                    test_overlay_upload_cache);
    g_test_add_func("/xgrid/pvideo/reset", test_overlay_reset);
    return g_test_run();
}
