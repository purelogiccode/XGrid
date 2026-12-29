/*
 * QEMU USB XID Devices
 *
 * Copyright (c) 2013 espes
 * Copyright (c) 2017 Jannik Vogel
 * Copyright (c) 2018-2021 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include "xid.h"

#include "xgrid-core/input/xgrid-host-input.h"
#include "xgrid-core/input/xgrid-input.h"
#include "xgrid-core/input/xgrid-xid.h"

#include <math.h>

/*
 * http://xbox-linux.cvs.sourceforge.net/viewvc/xbox-linux/kernel-2.6/drivers/usb/input/xpad.c
 * http://euc.jp/periphs/xbox-controller.en.html
 * http://euc.jp/periphs/xbox-pad-desc.txt
 */

typedef enum HapticEmulationMode {
    EMU_NONE,
    EMU_HAPTIC_LEFT_RIGHT
} HapticEmulationMode;

const USBDescStrings desc_strings = {
    [STR_MANUFACTURER] = "QEMU",
    [STR_PRODUCT]      = "Microsoft Xbox Controller",
    [STR_SERIALNUMBER] = "1",
};

static uint16_t xid_read_le16(const uint8_t *p)
{
    return (uint16_t)(p[0] | ((uint16_t)p[1] << 8));
}

static float xid_clampf(float value, float low, float high)
{
    if (value < low) {
        return low;
    }
    if (value > high) {
        return high;
    }
    return value;
}

/** Maps a standard host pad (no shell sink) to a usable SBC state. */
static void xid_sbc_state_from_host_pad(USBXIDGamepadState *s,
                                        const XGridHostPad *pad,
                                        XGridXidSbcState *sbc)
{
    int32_t rx = pad->rstick_x;
    int32_t ry = pad->rstick_y;
    int32_t lx = pad->lstick_x;

    memset(sbc, 0, sizeof(*sbc));
    sbc->aim_x = 128;
    sbc->aim_y = 128;
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_A)) {
        sbc->buttons |= 1ull << 0;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_B)) {
        sbc->buttons |= 1ull << 1;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_X)) {
        sbc->buttons |= 1ull << 2;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_Y)) {
        sbc->buttons |= 1ull << 33;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_START)) {
        sbc->buttons |= 1ull << 6;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_BACK)) {
        sbc->buttons |= 1ull << 4;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_RSTICK)) {
        sbc->buttons |= 1ull << 5;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_LSTICK)) {
        sbc->left_pedal = 0xffff;
    }
    if (pad->left_trigger > 0) {
        int32_t value = pad->left_trigger;
        if (value > 32767) {
            value = 32767;
        }
        sbc->middle_pedal = (uint16_t)((value * 65535) / 32767);
    }
    if (pad->right_trigger > 0) {
        int32_t value = pad->right_trigger;
        if (value > 32767) {
            value = 32767;
        }
        sbc->right_pedal = (uint16_t)((value * 65535) / 32767);
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_UP)) {
        sbc->sight_y = -32767;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_DOWN)) {
        sbc->sight_y = 32767;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_LEFT)) {
        sbc->sight_x = -32767;
    }
    if (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_DPAD_RIGHT)) {
        sbc->sight_x = 32767;
    }
    if (lx < INT16_MIN) {
        lx = INT16_MIN;
    } else if (lx > INT16_MAX) {
        lx = INT16_MAX;
    }
    sbc->rotation = (int16_t)lx;

    if (rx < -32768) {
        rx = -32768;
    } else if (rx > 32767) {
        rx = 32767;
    }
    if (ry < -32768) {
        ry = -32768;
    } else if (ry > 32767) {
        ry = 32767;
    }
    if (rx != 0 || ry != 0) {
        sbc->aim_x = (uint8_t)lroundf(128.0f + (float)rx * 127.0f / 32767.0f);
        sbc->aim_y = (uint8_t)lroundf(128.0f - (float)ry * 127.0f / 32767.0f);
        if (abs(rx) > 4915 || abs(ry) > 4915) {
            sbc->flags |= XGRID_XID_SBC_FLAG_PAD_AIM;
        }
    }

    bool gear_up =
        (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_WHITE)) != 0;
    bool gear_down =
        (pad->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_BLACK)) != 0;
    if (gear_up && !s->sbc_fallback_gear_up) {
        s->sbc_fallback_gear = s->sbc_fallback_gear == -2 ? -1 :
                               s->sbc_fallback_gear == -1 ? 1 :
                               s->sbc_fallback_gear < 5   ? s->sbc_fallback_gear + 1 :
                                                            s->sbc_fallback_gear;
    }
    if (gear_down && !s->sbc_fallback_gear_down) {
        s->sbc_fallback_gear = s->sbc_fallback_gear == 1  ? -1 :
                               s->sbc_fallback_gear == -1 ? -2 :
                               s->sbc_fallback_gear > 1  ? s->sbc_fallback_gear - 1 :
                                                           s->sbc_fallback_gear;
    }
    s->sbc_fallback_gear_up = gear_up;
    s->sbc_fallback_gear_down = gear_down;
    sbc->gear = s->sbc_fallback_gear;
}

static void update_input_sbc(USBXIDGamepadState *s)
{
    ControllerState *state = xemu_input_get_bound(s->device_index);
    XGridHostPad host;
    XGridXidSbcState sbc;
    bool over_picture = false;
    float pointer_x = 0.0f, pointer_y = 0.0f;
    bool left = false, right = false, middle = false;

    assert(state);
    memset(&host, 0, sizeof(host));
    memset(&sbc, 0, sizeof(sbc));
    sbc.aim_x = 128;
    sbc.aim_y = 128;
    sbc.gear = -1;

    if (xgrid_input_enabled() &&
        xgrid_input_read(s->device_index, &host.buttons, &host.lstick_x,
                         &host.lstick_y, &host.rstick_x, &host.rstick_y,
                         &host.left_trigger, &host.right_trigger)) {
        const uint32_t words[XGRID_XID_SBC_WORDS] = {
            host.buttons,
            (uint32_t)host.lstick_x,
            (uint32_t)host.lstick_y,
            (uint32_t)host.rstick_x,
            (uint32_t)host.rstick_y,
            (uint32_t)host.left_trigger,
            (uint32_t)host.right_trigger,
        };

        xgrid_xid_decode_sbc_words(words, &sbc);
    } else if (xgrid_host_input_read_fallback(state, s->device_index,
                                              &host)) {
        xid_sbc_state_from_host_pad(s, &host, &sbc);
    }

    xemu_input_get_pointer(&over_picture, &pointer_x, &pointer_y,
                           &left, &right, &middle);
    if (over_picture) {
        bool moved = !s->sbc_pointer_initialized ||
                     fabsf(pointer_x - s->sbc_pointer_x) > 0.004f ||
                     fabsf(pointer_y - s->sbc_pointer_y) > 0.004f;

        if (moved || left || right || middle) {
            s->sbc_pointer_active = true;
        }
        s->sbc_pointer_x = pointer_x;
        s->sbc_pointer_y = pointer_y;
        s->sbc_pointer_initialized = true;

        if ((sbc.flags & XGRID_XID_SBC_FLAG_PAD_AIM) != 0) {
            s->sbc_pointer_active = false;
        } else if (s->sbc_pointer_active) {
            float x = (pointer_x + 1.0f) * 127.5f;
            float y = (pointer_y + 1.0f) * 127.5f;
            sbc.aim_x = (uint8_t)lroundf(xid_clampf(x, 0.0f, 255.0f));
            sbc.aim_y = (uint8_t)lroundf(xid_clampf(y, 0.0f, 255.0f));
        }

        if (left) {
            sbc.buttons |= 1ull << 0;
        }
        if (middle) {
            sbc.buttons |= 1ull << 1;
        }
        if (right) {
            sbc.buttons |= 1ull << 2;
        }
    } else {
        s->sbc_pointer_active = false;
        s->sbc_pointer_initialized = false;
    }

    xgrid_xid_build_sbc_report(s->in_state, &sbc);
}

static void update_input_lightgun(USBXIDGamepadState *s,
                                  ControllerState *state)
{
    bool over_picture = false;
    float pointer_x = 0.0f, pointer_y = 0.0f;
    bool left = false, right = false, middle = false;
    XGridLightgunSample sample;
    XGridLightgunOutput gun;
    int64_t now = qemu_clock_get_ms(QEMU_CLOCK_REALTIME);

    xemu_input_get_pointer(&over_picture, &pointer_x, &pointer_y,
                           &left, &right, &middle);

    memset(&sample, 0, sizeof(sample));
    sample.pointer_over_picture = over_picture;
    sample.pointer_x = pointer_x;
    sample.pointer_y = pointer_y;
    sample.pointer_trigger = left;
    sample.pointer_reload = right;
    sample.move_x = (float)state->axis[CONTROLLER_AXIS_RSTICK_X] / 32767.0f;
    /* The stick axis is positive up; the aim coordinate is positive down. */
    sample.move_y = -(float)state->axis[CONTROLLER_AXIS_RSTICK_Y] / 32767.0f;
    sample.pad_trigger =
        (state->buttons & XGRID_XID_BUTTON_MASK(XGRID_XID_BUTTON_A)) != 0 ||
        state->axis[CONTROLLER_AXIS_RTRIG] > 8192;
    sample.pad_reload = state->axis[CONTROLLER_AXIS_LTRIG] > 8192;

    xgrid_lightgun_update(&s->lightgun, now, &sample, &gun);
    xgrid_xid_build_lightgun_report(s->in_state, state->buttons, gun.trigger,
                                    gun.lx, gun.ly, gun.on_screen, 0, 0);
}

void update_output(USBXIDGamepadState *s)
{
    if (xemu_input_get_test_mode()) {
        // Don't report changes if we are testing the controller while running
        return;
    }

    if (s->kind == XID_KIND_STEEL_BATTALION) {
        /* The SBC output report drives its lights; there is no host motor. */
        return;
    }

    ControllerState *state = xemu_input_get_bound(s->device_index);
    assert(state);
    state->rumble_l = xid_read_le16(s->out_state + 2);
    state->rumble_r =
        s->kind == XID_KIND_LIGHTGUN ? 0 : xid_read_le16(s->out_state + 4);
    xemu_input_update_rumble(state);
}

void update_input(USBXIDGamepadState *s)
{
    if (xemu_input_get_test_mode()) {
        // Don't report changes if we are testing the controller while running
        return;
    }

    if (s->kind == XID_KIND_STEEL_BATTALION) {
        update_input_sbc(s);
        return;
    }

    ControllerState *state = xemu_input_get_bound(s->device_index);
    assert(state);
    xemu_input_update_controller(state);

    if (s->kind == XID_KIND_LIGHTGUN) {
        update_input_lightgun(s, state);
        return;
    }

    xgrid_xid_build_gamepad_report(
        s->in_state, state->buttons,
        state->axis[CONTROLLER_AXIS_LSTICK_X],
        state->axis[CONTROLLER_AXIS_LSTICK_Y],
        state->axis[CONTROLLER_AXIS_RSTICK_X],
        state->axis[CONTROLLER_AXIS_RSTICK_Y],
        state->axis[CONTROLLER_AXIS_LTRIG],
        state->axis[CONTROLLER_AXIS_RTRIG]);
}

void usb_xid_handle_reset(USBDevice *dev)
{
    USBXIDGamepadState *s = (USBXIDGamepadState *)dev;

    DPRINTF("xid reset\n");
    memset(&s->lightgun, 0, sizeof(s->lightgun));
    s->sbc_pointer_active = false;
    s->sbc_pointer_initialized = false;
    s->sbc_fallback_gear = -1;
    s->sbc_fallback_gear_up = false;
    s->sbc_fallback_gear_down = false;
}

void usb_xid_handle_control(USBDevice *dev, USBPacket *p,
               int request, int value, int index, int length, uint8_t *data)
{
    USBXIDGamepadState *s = (USBXIDGamepadState *)dev;

    DPRINTF("xid handle_control 0x%x 0x%x\n", request, value);

    int ret = usb_desc_handle_control(dev, p, request, value, index, length, data);
    if (ret >= 0) {
        DPRINTF("xid handled by usb_desc_handle_control: %d\n", ret);
        return;
    }

    switch (request) {
    /* HID requests */
    case ClassInterfaceRequest | HID_GET_REPORT:
        DPRINTF("xid GET_REPORT 0x%x\n", value);
        update_input(s);
        if (value == 0x0100) { /* input */
            if (length <= s->in_report_size) {
                memcpy(data, s->in_state, length);
                p->actual_length = length;
            } else {
                p->status = USB_RET_STALL;
            }
        } else {
            p->status = USB_RET_STALL;
        }
        break;
    case ClassInterfaceOutRequest | HID_SET_REPORT:
        DPRINTF("xid SET_REPORT 0x%x\n", value);
        if (value == 0x0200) { /* output */
            if (length == s->out_report_size) {
                memcpy(s->out_state, data, length);
                p->actual_length = length;
                update_output(s);
            } else {
                p->status = USB_RET_STALL;
            }
        } else if (value == 0x0201 && s->kind == XID_KIND_LIGHTGUN) {
            /* Light-gun calibration: the host pointer aim is already exact. */
            p->actual_length = length;
        } else {
            p->status = USB_RET_STALL;
        }
        break;
    /* XID requests */
    case VendorInterfaceRequest | USB_REQ_GET_DESCRIPTOR:
        DPRINTF("xid GET_DESCRIPTOR 0x%x\n", value);
        if (value == 0x4200) {
            int n = MIN(length, s->xid_desc->bLength);
            memcpy(data, s->xid_desc, n);
            p->actual_length = n;
        } else {
            p->status = USB_RET_STALL;
        }
        break;
    case VendorInterfaceRequest | XID_GET_CAPABILITIES:
        DPRINTF("xid XID_GET_CAPABILITIES 0x%x\n", value);
        if (value == 0x0100) {
            int n = MIN(length, s->in_report_size);
            memcpy(data, s->in_capabilities, n);
            p->actual_length = n;
        } else if (value == 0x0200) {
            int n = MIN(length, s->out_report_size);
            memcpy(data, s->out_capabilities, n);
            p->actual_length = n;
        } else {
            p->status = USB_RET_STALL;
        }
        break;
    case ((USB_DIR_IN|USB_TYPE_CLASS|USB_RECIP_DEVICE)<<8)
             | USB_REQ_GET_DESCRIPTOR:
        /* FIXME: ! */
        DPRINTF("xid unknown xpad request 0x%x: value = 0x%x\n",
                request, value);
        memset(data, 0x00, length);
        //FIXME: Intended for the hub: usbd_get_hub_descriptor, UT_READ_CLASS?!
        p->status = USB_RET_STALL;
        break;
    case ((USB_DIR_OUT|USB_TYPE_STANDARD|USB_RECIP_ENDPOINT)<<8)
             | USB_REQ_CLEAR_FEATURE:
        /* FIXME: ! */
        DPRINTF("xid unknown xpad request 0x%x: value = 0x%x\n",
                request, value);
        memset(data, 0x00, length);
        p->status = USB_RET_STALL;
        break;
    default:
        DPRINTF("xid USB stalled on request 0x%x value 0x%x\n", request, value);
        p->status = USB_RET_STALL;
        break;
    }
}

void usb_xbox_gamepad_unrealize(USBDevice *dev)
{
}
