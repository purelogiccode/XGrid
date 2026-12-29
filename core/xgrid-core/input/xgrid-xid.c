/*
 * XGrid Xbox Input Device (XID) report builders.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-xid.h"

static void put_le16(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void put_le32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static int16_t clamp_i16(int32_t value)
{
    if (value < INT16_MIN) {
        return INT16_MIN;
    }
    if (value > INT16_MAX) {
        return INT16_MAX;
    }
    return (int16_t)value;
}

static uint8_t clamp_trigger(int32_t value)
{
    if (value < 0) {
        return 0;
    }
    if (value > 32767) {
        value = 32767;
    }
    return (uint8_t)(value >> 7);
}

static uint8_t analog_button(uint32_t buttons, int bit)
{
    return (buttons & XGRID_XID_BUTTON_MASK(bit)) != 0 ? 0xff : 0;
}

void xgrid_xid_build_gamepad_report(uint8_t out[XGRID_XID_INPUT_REPORT_SIZE],
                                    uint32_t buttons, int32_t lx, int32_t ly,
                                    int32_t rx, int32_t ry, int32_t lt,
                                    int32_t rt)
{
    uint16_t digital = 0;

    out[0] = 0;
    out[1] = XGRID_XID_INPUT_REPORT_SIZE;

    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_UP)) {
        digital |= 1u << 0;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_DOWN)) {
        digital |= 1u << 1;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_LEFT)) {
        digital |= 1u << 2;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_RIGHT)) {
        digital |= 1u << 3;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_START)) {
        digital |= 1u << 4;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_BACK)) {
        digital |= 1u << 5;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_LSTICK)) {
        digital |= 1u << 6;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_RSTICK)) {
        digital |= 1u << 7;
    }
    put_le16(out + 2, digital);

    out[4] = analog_button(buttons, XGRID_XID_BUTTON_A);
    out[5] = analog_button(buttons, XGRID_XID_BUTTON_B);
    out[6] = analog_button(buttons, XGRID_XID_BUTTON_X);
    out[7] = analog_button(buttons, XGRID_XID_BUTTON_Y);
    out[8] = analog_button(buttons, XGRID_XID_BUTTON_BLACK);
    out[9] = analog_button(buttons, XGRID_XID_BUTTON_WHITE);
    out[10] = clamp_trigger(lt);
    out[11] = clamp_trigger(rt);

    put_le16(out + 12, (uint16_t)clamp_i16(lx));
    put_le16(out + 14, (uint16_t)clamp_i16(ly));
    put_le16(out + 16, (uint16_t)clamp_i16(rx));
    put_le16(out + 18, (uint16_t)clamp_i16(ry));
}

void xgrid_xid_build_lightgun_report(uint8_t out[XGRID_XID_INPUT_REPORT_SIZE],
                                     uint32_t buttons, bool trigger,
                                     int16_t aim_x, int16_t aim_y,
                                     bool on_screen, int16_t rx, int16_t ry)
{
    uint16_t digital = 0;

    out[0] = 0;
    out[1] = XGRID_XID_INPUT_REPORT_SIZE;

    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_UP)) {
        digital |= 1u << 0;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_DOWN)) {
        digital |= 1u << 1;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_LEFT)) {
        digital |= 1u << 2;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_RIGHT)) {
        digital |= 1u << 3;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_START)) {
        digital |= 1u << 4;
    }
    if (buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_BACK)) {
        digital |= 1u << 5;
    }
    if (on_screen) {
        digital |= XGRID_XID_LIGHTGUN_ONSCREEN;
    }
    put_le16(out + 2, digital);

    out[4] = trigger ? 0xff : 0;
    out[5] = analog_button(buttons, XGRID_XID_BUTTON_B);
    out[6] = analog_button(buttons, XGRID_XID_BUTTON_X);
    out[7] = analog_button(buttons, XGRID_XID_BUTTON_Y);
    out[8] = analog_button(buttons, XGRID_XID_BUTTON_BLACK);
    out[9] = analog_button(buttons, XGRID_XID_BUTTON_WHITE);
    out[10] = 0;
    out[11] = 0;

    /* Off-screen reports (0, 0); an on-screen center uses (1, 0). */
    put_le16(out + 12, on_screen ? (uint16_t)aim_x : 0);
    put_le16(out + 14, on_screen ? (uint16_t)aim_y : 0);
    put_le16(out + 16, (uint16_t)rx);
    put_le16(out + 18, (uint16_t)ry);
}

void xgrid_xid_build_sbc_report(uint8_t out[XGRID_XID_SBC_INPUT_REPORT_SIZE],
                                const XGridXidSbcState *state)
{
    uint64_t buttons = state->buttons;

    /*
     * The 26-byte report stores 39 button bits at offsets 2..6. The analog
     * fields that follow are 16-bit little-endian values whose low byte is
     * reserved and whose high byte sits at the odd offsets 9..23, matching
     * the Steel Battalion controller's XID report.
     */
    memset(out, 0, XGRID_XID_SBC_INPUT_REPORT_SIZE);
    out[0] = 0;
    out[1] = XGRID_XID_SBC_INPUT_REPORT_SIZE;

    put_le32(out + 2, (uint32_t)buttons);
    out[6] = (uint8_t)((buttons >> 32) & 0x7fu);

    out[9] = state->aim_x;
    out[11] = state->aim_y;
    out[13] = (uint8_t)((uint16_t)state->rotation >> 8);
    out[15] = (uint8_t)((uint16_t)state->sight_x >> 8);
    out[17] = (uint8_t)((uint16_t)state->sight_y >> 8);
    out[19] = (uint8_t)(state->left_pedal >> 8);
    out[21] = (uint8_t)(state->middle_pedal >> 8);
    out[23] = (uint8_t)(state->right_pedal >> 8);
    out[24] = state->tuner & 0x0fu;
    out[25] = (uint8_t)state->gear;
}

void xgrid_xid_encode_sbc_words(const XGridXidSbcState *state,
                                uint32_t words[XGRID_XID_SBC_WORDS])
{
    uint64_t buttons = state->buttons;

    words[0] = (uint32_t)buttons;
    words[1] = ((uint32_t)(buttons >> 32) & 0xffu) |
               ((uint32_t)state->aim_x << 8) | ((uint32_t)state->aim_y << 16) |
               ((uint32_t)(state->tuner & 0x0fu) << 24);
    words[2] =
        (uint16_t)state->rotation | ((uint32_t)(uint16_t)state->sight_x << 16);
    words[3] = (uint16_t)state->sight_y |
               ((uint32_t)(uint8_t)state->gear << 16) |
               ((uint32_t)state->flags << 24);
    words[4] =
        (uint32_t)state->left_pedal | ((uint32_t)state->middle_pedal << 16);
    words[5] = (uint32_t)state->right_pedal;
    words[6] = 0;
}

void xgrid_xid_decode_sbc_words(const uint32_t words[XGRID_XID_SBC_WORDS],
                                XGridXidSbcState *state)
{
    memset(state, 0, sizeof(*state));
    state->buttons = (uint64_t)words[0] | ((uint64_t)(words[1] & 0xffu) << 32);
    state->aim_x = (uint8_t)(words[1] >> 8);
    state->aim_y = (uint8_t)(words[1] >> 16);
    state->tuner = (uint8_t)((words[1] >> 24) & 0x0fu);
    state->rotation = (int16_t)(words[2] & 0xffffu);
    state->sight_x = (int16_t)(words[2] >> 16);
    state->sight_y = (int16_t)(words[3] & 0xffffu);
    state->gear = (int8_t)((words[3] >> 16) & 0xffu);
    state->flags = (uint8_t)((words[3] >> 24) & 0xffu);
    state->left_pedal = (uint16_t)(words[4] & 0xffffu);
    state->middle_pedal = (uint16_t)(words[4] >> 16);
    state->right_pedal = (uint16_t)(words[5] & 0xffffu);
}
