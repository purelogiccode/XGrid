/*
 * QEMU USB XID Devices
 *
 * Copyright (c) 2013 espes
 * Copyright (c) 2017 Jannik Vogel
 * Copyright (c) 2018-2021 Matt Borgerson
 * Copyright (c) 2023 Fred Hallock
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

// #define DEBUG_XID
#ifdef DEBUG_XID
#define DPRINTF printf
#else
#define DPRINTF(...)
#endif

#define USB_VENDOR_MICROSOFT 0x045e
#define USB_VENDOR_CAPCOM 0x0a7b
#define USB_PRODUCT_STEEL_BATTALION 0xd000

#define GAMEPAD_IN_ENDPOINT_ID 0x02
#define GAMEPAD_OUT_ENDPOINT_ID 0x02
#define SBC_OUT_ENDPOINT_ID 0x01

static const USBDescStrings desc_strings_sbc = {
    [STR_MANUFACTURER] = "XGrid",
    [STR_PRODUCT]      = "Steel Battalion Controller",
    [STR_SERIALNUMBER] = "1",
};

static const USBDescIface desc_iface_xbox_gamepad = {
    .bInterfaceNumber = 0,
    .bNumEndpoints = 2,
    .bInterfaceClass = USB_CLASS_XID,
    .bInterfaceSubClass = 0x42,
    .bInterfaceProtocol = 0x00,
    .eps =
        (USBDescEndpoint[]){
            {
                .bEndpointAddress = USB_DIR_IN | GAMEPAD_IN_ENDPOINT_ID,
                .bmAttributes = USB_ENDPOINT_XFER_INT,
                .wMaxPacketSize = 0x20,
                .bInterval = 4,
            },
            {
                .bEndpointAddress = USB_DIR_OUT | GAMEPAD_OUT_ENDPOINT_ID,
                .bmAttributes = USB_ENDPOINT_XFER_INT,
                .wMaxPacketSize = 0x20,
                .bInterval = 4,
            },
        },
};

static const USBDescDevice desc_device_xbox_gamepad = {
    .bcdUSB = 0x0110,
    .bMaxPacketSize0 = 0x40,
    .bNumConfigurations = 1,
    .confs =
        (USBDescConfig[]){
            {
                .bNumInterfaces = 1,
                .bConfigurationValue = 1,
                .bmAttributes = USB_CFG_ATT_ONE,
                .bMaxPower = 50,
                .nif = 1,
                .ifs = &desc_iface_xbox_gamepad,
            },
        },
};

static const USBDesc desc_xbox_gamepad = {
    .id = {
        .idVendor          = USB_VENDOR_MICROSOFT,
        .idProduct         = 0x0202,
        .bcdDevice         = 0x0100,
        .iManufacturer     = STR_MANUFACTURER,
        .iProduct          = STR_PRODUCT,
        .iSerialNumber     = STR_SERIALNUMBER,
    },
    .full = &desc_device_xbox_gamepad,
    .str  = desc_strings,
};

static const USBDesc desc_xbox_gamepad_s = {
    .id = {
        .idVendor          = USB_VENDOR_MICROSOFT,
        .idProduct         = 0x0289,
        .bcdDevice         = 0x0100,
        .iManufacturer     = STR_MANUFACTURER,
        .iProduct          = STR_PRODUCT,
        .iSerialNumber     = STR_SERIALNUMBER,
    },
    .full = &desc_device_xbox_gamepad,
    .str  = desc_strings,
};

static const USBDescIface desc_iface_xbox_sbc = {
    .bInterfaceNumber = 0,
    .bNumEndpoints = 2,
    .bInterfaceClass = USB_CLASS_XID,
    .bInterfaceSubClass = 0x42,
    .bInterfaceProtocol = 0x00,
    .eps =
        (USBDescEndpoint[]){
            {
                .bEndpointAddress = USB_DIR_IN | GAMEPAD_IN_ENDPOINT_ID,
                .bmAttributes = USB_ENDPOINT_XFER_INT,
                .wMaxPacketSize = 0x20,
                .bInterval = 4,
            },
            {
                .bEndpointAddress = USB_DIR_OUT | SBC_OUT_ENDPOINT_ID,
                .bmAttributes = USB_ENDPOINT_XFER_INT,
                .wMaxPacketSize = 0x20,
                .bInterval = 4,
            },
        },
};

static const USBDescDevice desc_device_xbox_sbc = {
    .bcdUSB = 0x0110,
    .bMaxPacketSize0 = 0x40,
    .bNumConfigurations = 1,
    .confs =
        (USBDescConfig[]){
            {
                .bNumInterfaces = 1,
                .bConfigurationValue = 1,
                .bmAttributes = USB_CFG_ATT_ONE,
                .bMaxPower = 50,
                .nif = 1,
                .ifs = &desc_iface_xbox_sbc,
            },
        },
};

static const USBDesc desc_xbox_sbc = {
    .id = {
        .idVendor          = USB_VENDOR_CAPCOM,
        .idProduct         = USB_PRODUCT_STEEL_BATTALION,
        .bcdDevice         = 0x0100,
        .iManufacturer     = STR_MANUFACTURER,
        .iProduct          = STR_PRODUCT,
        .iSerialNumber     = STR_SERIALNUMBER,
    },
    .full = &desc_device_xbox_sbc,
    .str  = desc_strings_sbc,
};

static const XIDDesc desc_xid_xbox_gamepad = {
    .bLength = 0x10,
    .bDescriptorType = USB_DT_XID,
    .bcdXid = 0x100,
    .bType = XID_DEVICETYPE_GAMEPAD,
    .bSubType = XID_DEVICESUBTYPE_GAMEPAD,
    .bMaxInputReportSize = 20,
    .bMaxOutputReportSize = 6,
    .wAlternateProductIds = { 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF },
};

static const XIDDesc desc_xid_xbox_gamepad_s = {
    .bLength = 0x10,
    .bDescriptorType = USB_DT_XID,
    .bcdXid = 0x100,
    .bType = XID_DEVICETYPE_GAMEPAD,
    .bSubType = XID_DEVICESUBTYPE_GAMEPAD_S,
    .bMaxInputReportSize = 20,
    .bMaxOutputReportSize = 6,
    .wAlternateProductIds = { 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF },
};

static const XIDDesc desc_xid_xbox_wheel = {
    .bLength = 0x10,
    .bDescriptorType = USB_DT_XID,
    .bcdXid = 0x100,
    .bType = XID_DEVICETYPE_GAMEPAD,
    .bSubType = XID_DEVICESUBTYPE_WHEEL,
    .bMaxInputReportSize = 20,
    .bMaxOutputReportSize = 6,
    .wAlternateProductIds = { 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF },
};

static const XIDDesc desc_xid_xbox_lightgun = {
    .bLength = 0x10,
    .bDescriptorType = USB_DT_XID,
    .bcdXid = 0x100,
    .bType = XID_DEVICETYPE_GAMEPAD,
    .bSubType = XID_DEVICESUBTYPE_LIGHTGUN,
    .bMaxInputReportSize = 20,
    .bMaxOutputReportSize = 6,
    .wAlternateProductIds = { 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF },
};

static const XIDDesc desc_xid_xbox_sbc = {
    .bLength = 0x10,
    .bDescriptorType = USB_DT_XID,
    .bcdXid = 0x100,
    .bType = XID_DEVICETYPE_STEEL_BATTALION,
    .bSubType = XID_DEVICESUBTYPE_STEEL_BATTALION,
    .bMaxInputReportSize = 26,
    .bMaxOutputReportSize = 22,
    .wAlternateProductIds = { 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF },
};

static void usb_xid_gamepad_handle_data(USBDevice *dev, USBPacket *p)
{
    USBXIDGamepadState *s = (USBXIDGamepadState *)dev;
    int out_ep = s->kind == XID_KIND_STEEL_BATTALION ? SBC_OUT_ENDPOINT_ID :
                                                        GAMEPAD_OUT_ENDPOINT_ID;

    DPRINTF("xid handle_gamepad_data 0x%x %d 0x%zx\n", p->pid, p->ep->nr,
            p->iov.size);

    switch (p->pid) {
    case USB_TOKEN_IN:
        if (p->ep->nr == GAMEPAD_IN_ENDPOINT_ID) {
            update_input(s);
            usb_packet_copy(p, s->in_state, s->in_report_size);
        } else {
            p->status = USB_RET_STALL;
        }
        break;
    case USB_TOKEN_OUT:
        if (p->ep->nr == out_ep) {
            usb_packet_copy(p, s->out_state, s->out_report_size);
            update_output(s);
        } else {
            p->status = USB_RET_STALL;
        }
        break;
    default:
        p->status = USB_RET_STALL;
        break;
    }
}

static void usb_xid_gamepad_class_init(ObjectClass *klass, const void *data)
{
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->handle_reset = usb_xid_handle_reset;
    uc->handle_control = usb_xid_handle_control;
    uc->handle_data = usb_xid_gamepad_handle_data;
    uc->handle_attach = usb_desc_attach;
}

static void usb_xbox_xid_realize(USBDevice *dev, XIDControllerKind kind,
                                 const XIDDesc *xid_desc)
{
    USBXIDGamepadState *s = (USBXIDGamepadState *)dev;

    usb_desc_create_serial(dev);
    usb_desc_init(dev);
    s->intr = usb_ep_get(dev, USB_TOKEN_IN, GAMEPAD_IN_ENDPOINT_ID);
    s->kind = kind;
    s->xid_desc = xid_desc;
    s->in_report_size = xid_desc->bMaxInputReportSize;
    s->out_report_size = xid_desc->bMaxOutputReportSize;

    memset(s->in_state, 0, sizeof(s->in_state));
    s->in_state[0] = 0;
    s->in_state[1] = s->in_report_size;

    memset(s->out_state, 0, sizeof(s->out_state));
    s->out_state[0] = 0;
    s->out_state[1] = s->out_report_size;

    memset(s->in_capabilities, 0xff, sizeof(s->in_capabilities));
    s->in_capabilities[0] = 0;
    s->in_capabilities[1] = s->in_report_size;

    memset(s->out_capabilities, 0xff, sizeof(s->out_capabilities));
    s->out_capabilities[0] = 0;
    s->out_capabilities[1] = s->out_report_size;

    memset(&s->lightgun, 0, sizeof(s->lightgun));
    s->sbc_pointer_active = false;
    s->sbc_pointer_initialized = false;
    s->sbc_pointer_x = 0.0f;
    s->sbc_pointer_y = 0.0f;
    s->sbc_fallback_gear = -1;
    s->sbc_fallback_gear_up = false;
    s->sbc_fallback_gear_down = false;
}

static void usb_xbox_gamepad_realize(USBDevice *dev, Error **errp)
{
    usb_xbox_xid_realize(dev, XID_KIND_GAMEPAD, &desc_xid_xbox_gamepad);
}

static void usb_xbox_gamepad_s_realize(USBDevice *dev, Error **errp)
{
    usb_xbox_xid_realize(dev, XID_KIND_GAMEPAD_S, &desc_xid_xbox_gamepad_s);
}

static void usb_xbox_wheel_realize(USBDevice *dev, Error **errp)
{
    usb_xbox_xid_realize(dev, XID_KIND_WHEEL, &desc_xid_xbox_wheel);
}

static void usb_xbox_lightgun_realize(USBDevice *dev, Error **errp)
{
    usb_xbox_xid_realize(dev, XID_KIND_LIGHTGUN, &desc_xid_xbox_lightgun);
}

static void usb_xbox_sbc_realize(USBDevice *dev, Error **errp)
{
    usb_xbox_xid_realize(dev, XID_KIND_STEEL_BATTALION, &desc_xid_xbox_sbc);
}

static const Property xid_properties[] = {
    DEFINE_PROP_UINT8("index", USBXIDGamepadState, device_index, 0),
};

static const VMStateDescription vmstate_usb_xbox = {
    .name = TYPE_USB_XID_GAMEPAD,
    .version_id = 1,
    .minimum_version_id = 1,
    .fields = (VMStateField[]){ VMSTATE_USB_DEVICE(dev, USBXIDGamepadState),
                                // FIXME
                                VMSTATE_END_OF_LIST() },
};

static const VMStateDescription vmstate_usb_xbox_s = {
    .name = TYPE_USB_XID_GAMEPAD_S,
    .version_id = 0,
    .minimum_version_id = 0,
    .fields = (VMStateField[]){ VMSTATE_USB_DEVICE(dev, USBXIDGamepadState),
                                // FIXME
                                VMSTATE_END_OF_LIST() },
};

static const VMStateDescription vmstate_usb_xbox_wheel = {
    .name = TYPE_USB_XID_WHEEL,
    .version_id = 1,
    .minimum_version_id = 1,
    .fields = (VMStateField[]){ VMSTATE_USB_DEVICE(dev, USBXIDGamepadState),
                                // FIXME
                                VMSTATE_END_OF_LIST() },
};

static const VMStateDescription vmstate_usb_xbox_lightgun = {
    .name = TYPE_USB_XID_LIGHTGUN,
    .version_id = 1,
    .minimum_version_id = 1,
    .fields = (VMStateField[]){ VMSTATE_USB_DEVICE(dev, USBXIDGamepadState),
                                // FIXME
                                VMSTATE_END_OF_LIST() },
};

static const VMStateDescription vmstate_usb_xbox_sbc = {
    .name = TYPE_USB_XID_STEEL_BATTALION,
    .version_id = 1,
    .minimum_version_id = 1,
    .fields = (VMStateField[]){ VMSTATE_USB_DEVICE(dev, USBXIDGamepadState),
                                // FIXME
                                VMSTATE_END_OF_LIST() },
};

static void usb_xbox_gamepad_class_init(ObjectClass *klass, const void *data)
{
    DeviceClass *dc = DEVICE_CLASS(klass);
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->product_desc = "Microsoft Xbox Controller";
    uc->usb_desc = &desc_xbox_gamepad;
    uc->realize = usb_xbox_gamepad_realize;
    uc->unrealize = usb_xbox_gamepad_unrealize;
    usb_xid_gamepad_class_init(klass, data);
    set_bit(DEVICE_CATEGORY_INPUT, dc->categories);
    dc->vmsd = &vmstate_usb_xbox;
    device_class_set_props(dc, xid_properties);
    dc->desc = "Microsoft Xbox Controller";
}

static void usb_xbox_gamepad_s_class_init(ObjectClass *klass, const void *data)
{
    DeviceClass *dc = DEVICE_CLASS(klass);
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->product_desc = "Microsoft Xbox Controller S";
    uc->usb_desc = &desc_xbox_gamepad_s;
    uc->realize = usb_xbox_gamepad_s_realize;
    uc->unrealize = usb_xbox_gamepad_unrealize;
    usb_xid_gamepad_class_init(klass, data);
    set_bit(DEVICE_CATEGORY_INPUT, dc->categories);
    dc->vmsd = &vmstate_usb_xbox_s;
    device_class_set_props(dc, xid_properties);
    dc->desc = "Microsoft Xbox Controller S";
}

static void usb_xbox_wheel_class_init(ObjectClass *klass, const void *data)
{
    DeviceClass *dc = DEVICE_CLASS(klass);
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->product_desc = "Xbox Steering Wheel";
    uc->usb_desc = &desc_xbox_gamepad;
    uc->realize = usb_xbox_wheel_realize;
    uc->unrealize = usb_xbox_gamepad_unrealize;
    usb_xid_gamepad_class_init(klass, data);
    set_bit(DEVICE_CATEGORY_INPUT, dc->categories);
    dc->vmsd = &vmstate_usb_xbox_wheel;
    device_class_set_props(dc, xid_properties);
    dc->desc = "Xbox Steering Wheel";
}

static void usb_xbox_lightgun_class_init(ObjectClass *klass, const void *data)
{
    DeviceClass *dc = DEVICE_CLASS(klass);
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->product_desc = "Xbox Light Gun";
    uc->usb_desc = &desc_xbox_gamepad;
    uc->realize = usb_xbox_lightgun_realize;
    uc->unrealize = usb_xbox_gamepad_unrealize;
    usb_xid_gamepad_class_init(klass, data);
    set_bit(DEVICE_CATEGORY_INPUT, dc->categories);
    dc->vmsd = &vmstate_usb_xbox_lightgun;
    device_class_set_props(dc, xid_properties);
    dc->desc = "Xbox Light Gun";
}

static void usb_xbox_sbc_class_init(ObjectClass *klass, const void *data)
{
    DeviceClass *dc = DEVICE_CLASS(klass);
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->product_desc = "Capcom Steel Battalion Controller";
    uc->usb_desc = &desc_xbox_sbc;
    uc->realize = usb_xbox_sbc_realize;
    uc->unrealize = usb_xbox_gamepad_unrealize;
    usb_xid_gamepad_class_init(klass, data);
    set_bit(DEVICE_CATEGORY_INPUT, dc->categories);
    dc->vmsd = &vmstate_usb_xbox_sbc;
    device_class_set_props(dc, xid_properties);
    dc->desc = "Capcom Steel Battalion Controller";
}

static const TypeInfo usb_xbox_gamepad_info = {
    .name = TYPE_USB_XID_GAMEPAD,
    .parent = TYPE_USB_DEVICE,
    .instance_size = sizeof(USBXIDGamepadState),
    .class_init = usb_xbox_gamepad_class_init,
};

static const TypeInfo usb_xbox_gamepad_s_info = {
    .name = TYPE_USB_XID_GAMEPAD_S,
    .parent = TYPE_USB_DEVICE,
    .instance_size = sizeof(USBXIDGamepadState),
    .class_init = usb_xbox_gamepad_s_class_init,
};

static const TypeInfo usb_xbox_wheel_info = {
    .name = TYPE_USB_XID_WHEEL,
    .parent = TYPE_USB_DEVICE,
    .instance_size = sizeof(USBXIDGamepadState),
    .class_init = usb_xbox_wheel_class_init,
};

static const TypeInfo usb_xbox_lightgun_info = {
    .name = TYPE_USB_XID_LIGHTGUN,
    .parent = TYPE_USB_DEVICE,
    .instance_size = sizeof(USBXIDGamepadState),
    .class_init = usb_xbox_lightgun_class_init,
};

static const TypeInfo usb_xbox_sbc_info = {
    .name = TYPE_USB_XID_STEEL_BATTALION,
    .parent = TYPE_USB_DEVICE,
    .instance_size = sizeof(USBXIDGamepadState),
    .class_init = usb_xbox_sbc_class_init,
};

static void usb_xid_register_types(void)
{
    type_register_static(&usb_xbox_gamepad_info);
    type_register_static(&usb_xbox_gamepad_s_info);
    type_register_static(&usb_xbox_wheel_info);
    type_register_static(&usb_xbox_lightgun_info);
    type_register_static(&usb_xbox_sbc_info);
}

type_init(usb_xid_register_types)
