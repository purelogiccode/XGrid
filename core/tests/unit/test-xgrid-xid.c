/*
 * XGrid Xbox Input Device report tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/input/xgrid-xid.h"

static uint16_t le16(const uint8_t *p)
{
    return (uint16_t)(p[0] | ((uint16_t)p[1] << 8));
}

static int16_t le16s(const uint8_t *p)
{
    return (int16_t)le16(p);
}

static uint32_t le32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static void test_gamepad_report(void)
{
    uint8_t report[XGRID_XID_INPUT_REPORT_SIZE];
    uint32_t buttons = (1u << XGRID_XID_BUTTON_A) |
                       (1u << XGRID_XID_BUTTON_B) |
                       (1u << XGRID_XID_BUTTON_X) |
                       (1u << XGRID_XID_BUTTON_Y) |
                       (1u << XGRID_XID_BUTTON_BLACK) |
                       (1u << XGRID_XID_BUTTON_WHITE) |
                       (1u << XGRID_XID_BUTTON_DPAD_UP) |
                       (1u << XGRID_XID_BUTTON_DPAD_DOWN) |
                       (1u << XGRID_XID_BUTTON_DPAD_LEFT) |
                       (1u << XGRID_XID_BUTTON_DPAD_RIGHT) |
                       (1u << XGRID_XID_BUTTON_START) |
                       (1u << XGRID_XID_BUTTON_BACK) |
                       (1u << XGRID_XID_BUTTON_LSTICK) |
                       (1u << XGRID_XID_BUTTON_RSTICK);

    xgrid_xid_build_gamepad_report(
        report, buttons, -1234, 5678, 32767, -32768, 40000, -5);

    g_assert_cmpuint(report[0], ==, 0);
    g_assert_cmpuint(report[1], ==, 20);
    g_assert_cmpuint(le16(report + 2), ==, 0x00ff);
    g_assert_cmpuint(report[4], ==, 0xff);
    g_assert_cmpuint(report[5], ==, 0xff);
    g_assert_cmpuint(report[6], ==, 0xff);
    g_assert_cmpuint(report[7], ==, 0xff);
    g_assert_cmpuint(report[8], ==, 0xff);
    g_assert_cmpuint(report[9], ==, 0xff);
    g_assert_cmpuint(report[10], ==, 255);
    g_assert_cmpuint(report[11], ==, 0);
    g_assert_cmpint(le16s(report + 12), ==, -1234);
    g_assert_cmpint(le16s(report + 14), ==, 5678);
    g_assert_cmpint(le16s(report + 16), ==, 32767);
    g_assert_cmpint(le16s(report + 18), ==, -32768);

    memset(report, 0xff, sizeof(report));
    xgrid_xid_build_gamepad_report(report, 0, 40000, -40000, 0, 0, 0, 0);
    g_assert_cmpuint(le16(report + 2), ==, 0);
    g_assert_cmpuint(report[4], ==, 0);
    g_assert_cmpint(le16s(report + 12), ==, 32767);
    g_assert_cmpint(le16s(report + 14), ==, -32768);
}

static void test_lightgun_report(void)
{
    uint8_t report[XGRID_XID_INPUT_REPORT_SIZE];
    uint32_t buttons = (1u << XGRID_XID_BUTTON_B) |
                       (1u << XGRID_XID_BUTTON_Y) |
                       (1u << XGRID_XID_BUTTON_BLACK) |
                       (1u << XGRID_XID_BUTTON_DPAD_UP) |
                       (1u << XGRID_XID_BUTTON_START) |
                       (1u << XGRID_XID_BUTTON_LSTICK) |
                       (1u << XGRID_XID_BUTTON_RSTICK);

    xgrid_xid_build_lightgun_report(
        report, buttons, true, 12345, -23456, true, 111, -222);

    g_assert_cmpuint(report[0], ==, 0);
    g_assert_cmpuint(report[1], ==, 20);
    /* dpad up + start + on-screen; no stick-click or guide bits. */
    g_assert_cmpuint(le16(report + 2), ==, 0x2011);
    g_assert_cmpuint(report[4], ==, 0xff); /* trigger */
    g_assert_cmpuint(report[5], ==, 0xff); /* B */
    g_assert_cmpuint(report[6], ==, 0);    /* X */
    g_assert_cmpuint(report[7], ==, 0xff); /* Y */
    g_assert_cmpuint(report[8], ==, 0xff); /* Black */
    g_assert_cmpuint(report[9], ==, 0);    /* White */
    g_assert_cmpuint(report[10], ==, 0);
    g_assert_cmpuint(report[11], ==, 0);
    g_assert_cmpint(le16s(report + 12), ==, 12345);
    g_assert_cmpint(le16s(report + 14), ==, -23456);
    g_assert_cmpint(le16s(report + 16), ==, 111);
    g_assert_cmpint(le16s(report + 18), ==, -222);

    /* Off-screen clears the light-visible bit and the absolute position. */
    xgrid_xid_build_lightgun_report(
        report, 0, true, 12345, -23456, false, 0, 0);
    g_assert_cmpuint(le16(report + 2), ==, 0);
    g_assert_cmpuint(report[4], ==, 0xff);
    g_assert_cmpint(le16s(report + 12), ==, 0);
    g_assert_cmpint(le16s(report + 14), ==, 0);
}

static void test_sbc_report_and_words(void)
{
    XGridXidSbcState state = {
        .buttons = (1ull << 0) | (1ull << 38),
        .aim_x = 128,
        .aim_y = 200,
        .rotation = -12345,
        .sight_x = 32767,
        .sight_y = -32768,
        .left_pedal = 0x1234,
        .middle_pedal = 0x5678,
        .right_pedal = 0x9abc,
        .tuner = 0x1f,
        .gear = -2,
        .flags = XGRID_XID_SBC_FLAG_PAD_AIM,
    };
    XGridXidSbcState decoded;
    uint8_t report[XGRID_XID_SBC_INPUT_REPORT_SIZE];
    uint32_t words[XGRID_XID_SBC_WORDS];

    xgrid_xid_encode_sbc_words(&state, words);
    g_assert_cmpuint(words[0], ==, 1u);
    g_assert_cmpuint(words[1], ==, (0x40u | (128u << 8) | (200u << 16) |
                                    (0x0fu << 24)));
    g_assert_cmpuint(words[2], ==,
                     ((uint16_t)-12345 | ((uint32_t)(uint16_t)32767 << 16)));
    g_assert_cmpuint(words[3], ==,
                     ((uint16_t)-32768 | (0xfeu << 16) |
                      (XGRID_XID_SBC_FLAG_PAD_AIM << 24)));
    g_assert_cmpuint(words[4], ==, 0x56781234u);
    g_assert_cmpuint(words[5], ==, 0x00009abcu);
    g_assert_cmpuint(words[6], ==, 0);

    xgrid_xid_decode_sbc_words(words, &decoded);
    g_assert_cmpuint(decoded.buttons, ==, state.buttons);
    g_assert_cmpuint(decoded.aim_x, ==, 128);
    g_assert_cmpuint(decoded.aim_y, ==, 200);
    g_assert_cmpint(decoded.rotation, ==, -12345);
    g_assert_cmpint(decoded.sight_x, ==, 32767);
    g_assert_cmpint(decoded.sight_y, ==, -32768);
    g_assert_cmpuint(decoded.left_pedal, ==, 0x1234);
    g_assert_cmpuint(decoded.middle_pedal, ==, 0x5678);
    g_assert_cmpuint(decoded.right_pedal, ==, 0x9abc);
    g_assert_cmpuint(decoded.tuner, ==, 15);
    g_assert_cmpint(decoded.gear, ==, -2);
    g_assert_cmpuint(decoded.flags, ==, XGRID_XID_SBC_FLAG_PAD_AIM);

    xgrid_xid_build_sbc_report(report, &decoded);
    g_assert_cmpuint(sizeof(report), ==, 26);
    g_assert_cmpuint(report[0], ==, 0);
    g_assert_cmpuint(report[1], ==, 26);
    g_assert_cmpuint(le32(report + 2), ==, 1u);
    g_assert_cmpuint(report[6], ==, 0x40);
    g_assert_cmpuint(report[7], ==, 0);
    g_assert_cmpuint(report[8], ==, 0);
    g_assert_cmpuint(report[9], ==, 128);
    g_assert_cmpuint(report[10], ==, 0);
    g_assert_cmpuint(report[11], ==, 200);
    g_assert_cmpuint(report[12], ==, 0);
    g_assert_cmpuint(report[13], ==, 0xcf); /* high byte of -12345 */
    g_assert_cmpuint(report[14], ==, 0);
    g_assert_cmpuint(report[15], ==, 0x7f); /* high byte of 32767 */
    g_assert_cmpuint(report[16], ==, 0);
    g_assert_cmpuint(report[17], ==, 0x80); /* high byte of -32768 */
    g_assert_cmpuint(report[18], ==, 0);
    g_assert_cmpuint(report[19], ==, 0x12);
    g_assert_cmpuint(report[20], ==, 0);
    g_assert_cmpuint(report[21], ==, 0x56);
    g_assert_cmpuint(report[22], ==, 0);
    g_assert_cmpuint(report[23], ==, 0x9a);
    g_assert_cmpuint(report[24], ==, 0x0f);
    g_assert_cmpuint(report[25], ==, 0xfe);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/xid/gamepad-report", test_gamepad_report);
    g_test_add_func("/xgrid/xid/lightgun-report", test_lightgun_report);
    g_test_add_func("/xgrid/xid/sbc-report", test_sbc_report_and_words);
    return g_test_run();
}
