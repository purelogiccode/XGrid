/*
 * XGrid Xbox Input Device (XID) report builders.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Pure report encoding shared by the QEMU XID device and the native tests.
 * The layouts follow the Xbox Input Devices documentation: 20-byte gamepad
 * and light-gun reports, 16-bit steering-wheel/gamepad ids, and the 26-byte
 * Steel Battalion report with its 22-byte lights output.
 */

#ifndef XGRID_XID_H
#define XGRID_XID_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_XID_INPUT_REPORT_SIZE 20u
#define XGRID_XID_OUTPUT_REPORT_SIZE 6u
#define XGRID_XID_SBC_INPUT_REPORT_SIZE 26u
#define XGRID_XID_SBC_OUTPUT_REPORT_SIZE 22u
#define XGRID_XID_SBC_WORDS 7u

/* The XGDI button bit mask, shared by the shell input record and XID reports.
 */
enum {
    XGRID_XID_BUTTON_A = 0,
    XGRID_XID_BUTTON_B = 1,
    XGRID_XID_BUTTON_X = 2,
    XGRID_XID_BUTTON_Y = 3,
    XGRID_XID_BUTTON_DPAD_LEFT = 4,
    XGRID_XID_BUTTON_DPAD_UP = 5,
    XGRID_XID_BUTTON_DPAD_RIGHT = 6,
    XGRID_XID_BUTTON_DPAD_DOWN = 7,
    XGRID_XID_BUTTON_BACK = 8,
    XGRID_XID_BUTTON_START = 9,
    XGRID_XID_BUTTON_WHITE = 10,
    XGRID_XID_BUTTON_BLACK = 11,
    XGRID_XID_BUTTON_LSTICK = 12,
    XGRID_XID_BUTTON_RSTICK = 13,
    XGRID_XID_BUTTON_GUIDE = 14,
};

#define XGRID_XID_BUTTON_MASK(bit) (1u << (bit))

/* A light gun's "pointing at the screen" bit in the 16-bit button word. */
#define XGRID_XID_LIGHTGUN_ONSCREEN 0x2000u

/* Total Steel Battalion buttons in the report: bits 0-38. */
#define XGRID_XID_SBC_BUTTON_COUNT 39u

/* Set in SBC flags when the right stick is driving the aiming lever. */
#define XGRID_XID_SBC_FLAG_PAD_AIM 0x01u

/*
 * Steel Battalion state. `buttons` bit 0 is RightJoyMainWeapon and bit 38 is
 * ToggleVTLocation; the analog values use the ranges in the report:
 * aim_x/aim_y are 0..255 (128 centered), the levers are signed 16-bit,
 * the three pedals are 0..65535, the tuner is 0..15 and the gear is
 * -2 (R), -1 (N), 1..5.
 */
typedef struct XGridXidSbcState {
    uint64_t buttons;
    uint8_t aim_x;
    uint8_t aim_y;
    int16_t rotation;
    int16_t sight_x;
    int16_t sight_y;
    uint16_t left_pedal;
    uint16_t middle_pedal;
    uint16_t right_pedal;
    uint8_t tuner;
    int8_t gear;
    uint8_t flags;
} XGridXidSbcState;

/*
 * Builds a standard 20-byte gamepad report (also used by the steering wheel
 * subtype). `buttons` is the XGDI mask; sticks are signed 16-bit, triggers
 * 0..32767.
 */
void xgrid_xid_build_gamepad_report(uint8_t out[XGRID_XID_INPUT_REPORT_SIZE],
                                    uint32_t buttons, int32_t lx, int32_t ly,
                                    int32_t rx, int32_t ry, int32_t lt,
                                    int32_t rt);

/*
 * Builds a 20-byte light-gun report (XID subtype 0x50). The trigger is the A
 * analog byte, B/X/Y/Black/White use their standard analog bytes, the left
 * stick carries the absolute aim position and the on-screen bit is set while
 * the gun points at the picture. `rx` and `ry` are the gun's thumbstick.
 */
void xgrid_xid_build_lightgun_report(uint8_t out[XGRID_XID_INPUT_REPORT_SIZE],
                                     uint32_t buttons, bool trigger,
                                     int16_t aim_x, int16_t aim_y,
                                     bool on_screen, int16_t rx, int16_t ry);

/*
 * Builds the 26-byte Steel Battalion report. The aiming bytes and the high
 * bytes of the 16-bit rotation, sight and pedal fields carry the analog state,
 * mirroring the controller's XID report layout.
 */
void xgrid_xid_build_sbc_report(uint8_t out[XGRID_XID_SBC_INPUT_REPORT_SIZE],
                                const XGridXidSbcState *state);

/*
 * The shell packs the Steel Battalion state into the standard seven XGDI
 * input words for its port. The encoder/decoder are the canonical layout:
 *   word 0: buttons 0..31
 *   word 1: buttons 32..39, aim_x, aim_y, tuner (one byte each)
 *   word 2: rotation (low 16), sight_x (high 16)
 *   word 3: sight_y (low 16), gear (bits 16..23), flags (bits 24..31)
 *   word 4: left_pedal (low 16), middle_pedal (high 16)
 *   word 5: right_pedal (bits 0..15)
 *   word 6: reserved (zero)
 */
void xgrid_xid_encode_sbc_words(const XGridXidSbcState *state,
                                uint32_t words[XGRID_XID_SBC_WORDS]);
void xgrid_xid_decode_sbc_words(const uint32_t words[XGRID_XID_SBC_WORDS],
                                XGridXidSbcState *state);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_XID_H */
