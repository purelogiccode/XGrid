/*
 * QEMU USB Xbox Live Communicator (XBLC) Device
 *
 * Copyright (c) 2022 Ryan Wendland
 * Copyright (c) 2025 Fred Hallock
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

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qemu/error-report.h"
#include "qemu/timer.h"
#include "migration/vmstate.h"
#include "hw/usb.h"
#include "hw/usb/desc.h"

#include "ui/xemu-settings.h"
#include "xgrid-core/audio/xgrid-host-audio.h"
#include "xgrid-core/audio/xgrid-xblc.h"

/* #define DEBUG_XBLC */
#ifdef DEBUG_XBLC
#define DPRINTF(fmt, ...) printf("[XBLC] " fmt "\n", ##__VA_ARGS__)
#else
#define DPRINTF(...)
#endif

#define TYPE_USB_XBLC "usb-xblc"
#define USB_XBLC(obj) OBJECT_CHECK(USBXBLCState, (obj), TYPE_USB_XBLC)

#define XBLC_VENDOR_ID 0x045e
#define XBLC_PRODUCT_ID 0x0283
#define XBLC_DEVICE_VERSION 0x0110

#define XBLC_STR "Microsoft Xbox Live Communicator"
#define XBLC_INTERFACE_CLASS 0x78
#define XBLC_INTERFACE_SUBCLASS 0x00
#define XBLC_EP_OUT 0x04
#define XBLC_EP_IN 0x05

#define XBLC_SET_SAMPLE_RATE 0x00
#define XBLC_SET_AGC 0x01

#define XBLC_MAX_PACKET 48
#define XBLC_QUEUE_SIZE_MS 100 /* 100 ms */
#define XBLC_OUTPUT_QUEUE_SIZE_MS 200 /* 200 ms */
#define XBLC_BYTES_PER_SAMPLE 2 /* 16-bit */

/* According to Ryzee119, the XBLC appears to default to 16KHz
 * https://github.com/Ryzee119/hawk/blob/5ab6f63b280425edd9ee121f5b5520dd8e891990/src/usbd/xblc.c#L143
 */
#define XBLC_DEFAULT_SAMPLE_RATE 16000

typedef struct USBXBLCState {
    USBDevice dev;
    uint16_t sample_rate;
    uint64_t in_frames;
    bool in_attempted;
    bool out_attempted;

    XGridHostAudioStream *in;
    XGridHostAudioStream *out;
    QEMUTimer *capture_timer;
} USBXBLCState;

enum {
    STR_MANUFACTURER = 1,
    STR_PRODUCT,
    STR_SERIALNUMBER,
};

static const USBDescStrings desc_strings = {
    [STR_MANUFACTURER] = "xemu",
    [STR_PRODUCT] = XBLC_STR,
    [STR_SERIALNUMBER] = "1",
};

static const USBDescIface desc_iface[] = {
    {
        .bInterfaceNumber = 0,
        .bNumEndpoints = 1,
        .bInterfaceClass = XBLC_INTERFACE_CLASS,
        .bInterfaceSubClass = XBLC_INTERFACE_SUBCLASS,
        .bInterfaceProtocol = 0x00,
        .eps = (USBDescEndpoint[]){ {
            .bEndpointAddress = USB_DIR_OUT | XBLC_EP_OUT,
            .bmAttributes = USB_ENDPOINT_XFER_ISOC,
            .wMaxPacketSize = XBLC_MAX_PACKET,
            .is_audio = 1,
            .bInterval = 1,
            .bRefresh = 0,
            .bSynchAddress = 0,
        } },
    },
    {
        .bInterfaceNumber = 1,
        .bNumEndpoints = 1,
        .bInterfaceClass = XBLC_INTERFACE_CLASS,
        .bInterfaceSubClass = XBLC_INTERFACE_SUBCLASS,
        .bInterfaceProtocol = 0x00,
        .eps = (USBDescEndpoint[]){ {
            .bEndpointAddress = USB_DIR_IN | XBLC_EP_IN,
            .bmAttributes = USB_ENDPOINT_XFER_ISOC,
            .wMaxPacketSize = XBLC_MAX_PACKET,
            .is_audio = 1,
            .bInterval = 1,
            .bRefresh = 0,
            .bSynchAddress = 0,
        } },
    }
};

static const USBDescDevice desc_device = {
    .bcdUSB = 0x0110,
    .bMaxPacketSize0 = 8,
    .bNumConfigurations = 1,
    .confs =
        (USBDescConfig[]){
            {
                .bNumInterfaces = 2,
                .bConfigurationValue = 1,
                .bmAttributes = USB_CFG_ATT_ONE,
                .bMaxPower = 100,
                .nif = ARRAY_SIZE(desc_iface),
                .ifs = desc_iface,
            },
        },
};

static const USBDesc desc_xblc = {
    .id = {
        .idVendor = XBLC_VENDOR_ID,
        .idProduct = XBLC_PRODUCT_ID,
        .bcdDevice = XBLC_DEVICE_VERSION,
        .iManufacturer = STR_MANUFACTURER,
        .iProduct = STR_PRODUCT,
        .iSerialNumber = STR_SERIALNUMBER,
    },
    .full = &desc_device,
    .str = desc_strings,
};

static bool xblc_channel_enabled(bool capture)
{
    return capture ? g_config.audio.xblc.microphone
                   : g_config.audio.xblc.earpiece;
}

static float xblc_channel_gain(bool capture)
{
    return xgrid_xblc_effective_gain(
        xblc_channel_enabled(capture),
        capture ? g_config.audio.xblc.microphone_gain
                : g_config.audio.xblc.earpiece_gain);
}

static void xblc_audio_channel_update_format(USBXBLCState *s)
{
    if (s->in != NULL) {
        xgrid_host_audio_set_format(s->in, 1, s->sample_rate);
        xgrid_host_audio_set_gain(s->in, xblc_channel_gain(true));
    }
    if (s->out != NULL) {
        xgrid_host_audio_set_format(s->out, 1, s->sample_rate);
        xgrid_host_audio_set_gain(s->out, xblc_channel_gain(false));
    }
}

static XGridHostAudioStream *xblc_ensure_stream(USBXBLCState *s, bool capture)
{
    XGridHostAudioStream **channel = capture ? &s->in : &s->out;
    bool *attempted = capture ? &s->in_attempted : &s->out_attempted;

    if (*channel != NULL) {
        return *channel;
    }
    if (*attempted) {
        return NULL;
    }
    *attempted = true;

    char error[256];
    *channel = xgrid_host_audio_open(
        capture ? XGRID_HOST_AUDIO_CAPTURE : XGRID_HOST_AUDIO_PLAYBACK, 1,
        s->sample_rate, error, sizeof(error));
    if (*channel == NULL) {
        warn_report("XBLC: %s host audio stream unavailable: %s",
                    capture ? "microphone" : "earpiece", error);
        return NULL;
    }

    xgrid_host_audio_set_format(*channel, 1, s->sample_rate);
    xgrid_host_audio_set_gain(*channel, xblc_channel_gain(capture));
    xgrid_host_audio_resume(*channel);
    return *channel;
}

/*
 * The guest normally drains the capture stream every isochronous IN packet.
 * If it stops polling (or has not started yet), keep SDL's capture queue
 * bounded with the same 100 ms limit the packet path applies.
 */
static void xblc_capture_timer(void *opaque)
{
    USBXBLCState *s = opaque;

    if (s->in != NULL) {
        int limit = s->sample_rate * XBLC_BYTES_PER_SAMPLE *
                    XBLC_QUEUE_SIZE_MS / 1000;
        int available = xgrid_host_audio_available(s->in);
        if (available > limit) {
            DPRINTF("Capture queue exceeded max threshold. Clearing stream.");
            xgrid_host_audio_clear(s->in);
        }
    }
    if (s->capture_timer != NULL) {
        timer_mod(s->capture_timer,
                  qemu_clock_get_ms(QEMU_CLOCK_REALTIME) + XBLC_QUEUE_SIZE_MS);
    }
}

static void xblc_handle_reset(USBDevice *dev)
{
    USBXBLCState *s = USB_XBLC(dev);

    DPRINTF("Reset");

    s->in_frames = 0;
    if (s->in != NULL) {
        xgrid_host_audio_clear(s->in);
    } else {
        s->in_attempted = false;
    }
    if (s->out != NULL) {
        xgrid_host_audio_clear(s->out);
    } else {
        s->out_attempted = false;
    }
}

static void xblc_set_sample_rate(USBXBLCState *s, uint16_t sample_rate)
{
    s->sample_rate = sample_rate;
    s->in_frames = 0;
    xblc_audio_channel_update_format(s);
    if (s->in != NULL) {
        xgrid_host_audio_clear(s->in);
    }
    if (s->out != NULL) {
        xgrid_host_audio_clear(s->out);
    }
    if (xblc_channel_enabled(true)) {
        xblc_ensure_stream(s, true);
    }
    if (xblc_channel_enabled(false)) {
        xblc_ensure_stream(s, false);
    }
}

static void xblc_handle_control(USBDevice *dev, USBPacket *p, int request,
                                int value, int index, int length, uint8_t *data)
{
    USBXBLCState *s = USB_XBLC(dev);

    if (usb_desc_handle_control(dev, p, request, value, index, length, data) >=
        0) {
        DPRINTF("USB Control request handled by usb_desc_handle_control");
        return;
    }

    switch (request) {
    case VendorInterfaceOutRequest | USB_REQ_SET_FEATURE:
        if (index == XBLC_SET_SAMPLE_RATE) {
            int new_sample_rate =
                xgrid_xblc_sample_rate_for_index(value & 0xFF);
            if (new_sample_rate > 0) {
                xblc_set_sample_rate(s, new_sample_rate);
                return;
            }
            DPRINTF("Invalid sample rate index %d", value & 0xFF);
        } else if (index == XBLC_SET_AGC) {
            DPRINTF("Set Auto Gain Control to %d", value);
            return;
        }
        break;
    default:
        break;
    }

    DPRINTF("USB stalled on request 0x%x value 0x%x", request, value);
    p->status = USB_RET_STALL;
}

static void xblc_handle_data(USBDevice *dev, USBPacket *p)
{
    USBXBLCState *s = USB_XBLC(dev);

    switch (p->pid) {
    case USB_TOKEN_IN: {
        if (p->ep->nr != XBLC_EP_IN) {
            DPRINTF("Unexpected USB endpoint for USB_TOKEN_IN");
            break;
        }

        uint8_t packet[XBLC_MAX_PACKET] = { 0 };
        size_t frame_bytes =
            (size_t)xgrid_xblc_frame_samples(s->sample_rate, s->in_frames++) *
            XBLC_BYTES_PER_SAMPLE;
        if (frame_bytes > p->iov.size) {
            frame_bytes = p->iov.size;
        }
        if (frame_bytes > sizeof(packet)) {
            frame_bytes = sizeof(packet);
        }

        if (xblc_channel_enabled(true) && frame_bytes > 0) {
            XGridHostAudioStream *stream = xblc_ensure_stream(s, true);
            if (stream != NULL) {
                int available = xgrid_host_audio_available(stream);
                if (available < 0) {
                    DPRINTF("Host audio availability query failed");
                    available = 0;
                }

                int max_queued_data = s->sample_rate * XBLC_BYTES_PER_SAMPLE *
                                      XBLC_QUEUE_SIZE_MS / 1000;
                if (available > max_queued_data) {
                    DPRINTF("Available data exceeded max threshold. Clearing stream.");
                    xgrid_host_audio_clear(stream);
                    available = 0;
                }

                size_t wanted = MIN(frame_bytes, (size_t)available);
                size_t copied = 0;
                while (copied < wanted) {
                    int chunk_len = xgrid_host_audio_read(
                        stream, packet + copied, wanted - copied);
                    if (chunk_len <= 0) {
                        if (chunk_len < 0) {
                            DPRINTF("Host audio read failed");
                        }
                        break;
                    }
                    copied += (size_t)chunk_len;
                }
            }
        }

        if (frame_bytes > 0) {
            usb_packet_copy(p, (void *)packet, frame_bytes);
        }
        break;
    }
    case USB_TOKEN_OUT:
        if (p->ep->nr != XBLC_EP_OUT) {
            DPRINTF("Unexpected USB endpoint for USB_TOKEN_OUT");
            break;
        }
        if (xblc_channel_enabled(false) && p->iov.size > 0) {
            XGridHostAudioStream *stream = xblc_ensure_stream(s, false);
            if (stream != NULL) {
                int max_queued_data = s->sample_rate * XBLC_BYTES_PER_SAMPLE *
                                      XBLC_OUTPUT_QUEUE_SIZE_MS / 1000;
                int queued = xgrid_host_audio_queued(stream);
                if (queued > max_queued_data) {
                    DPRINTF("Playback queue exceeded max threshold. Clearing stream.");
                    xgrid_host_audio_clear(stream);
                }
                if (!xgrid_host_audio_write(stream, p->iov.iov->iov_base,
                                            p->iov.size)) {
                    DPRINTF("Host audio write failed");
                }
            }
        }
        break;
    default:
        DPRINTF("Unexpected USB token pid %d for XBLC device", p->pid);
        break;
    }

    if (p->pid == USB_TOKEN_OUT && p->iov.size > p->actual_length) {
        usb_packet_skip(p, p->iov.size - p->actual_length);
    }
}

static void xblc_realize(USBDevice *dev, Error **errp)
{
    USBXBLCState *s = USB_XBLC(dev);

    (void)errp;

    usb_desc_create_serial(dev);
    usb_desc_init(dev);

    s->in = NULL;
    s->out = NULL;
    s->sample_rate = XBLC_DEFAULT_SAMPLE_RATE;
    s->in_frames = 0;
    s->in_attempted = false;
    s->out_attempted = false;
    s->capture_timer =
        timer_new_ms(QEMU_CLOCK_REALTIME, xblc_capture_timer, s);
    if (s->capture_timer != NULL) {
        timer_mod(s->capture_timer,
                  qemu_clock_get_ms(QEMU_CLOCK_REALTIME) + XBLC_QUEUE_SIZE_MS);
    }
}

static void xblc_unrealize(USBDevice *dev)
{
    USBXBLCState *s = USB_XBLC(dev);

    if (s->capture_timer != NULL) {
        timer_free(s->capture_timer);
        s->capture_timer = NULL;
    }
    if (s->in) {
        xgrid_host_audio_close(s->in);
        s->in = NULL;
    }
    s->in_attempted = false;

    if (s->out) {
        xgrid_host_audio_close(s->out);
        s->out = NULL;
    }
    s->out_attempted = false;
}

static int xblc_post_load(void *opaque, int version_id)
{
    USBXBLCState *s = USB_XBLC(opaque);

    s->in_frames = 0;
    if (s->in == NULL) {
        s->in_attempted = false;
    }
    if (s->out == NULL) {
        s->out_attempted = false;
    }
    xblc_audio_channel_update_format(s);

    return 0;
}

static const VMStateDescription xblc_vmstate = {
    .name = TYPE_USB_XBLC,
    .version_id = 2,
    .minimum_version_id = 1,
    .post_load = xblc_post_load,
    .fields = (VMStateField[]){ VMSTATE_USB_DEVICE(dev, USBXBLCState),
                                VMSTATE_UINT16(sample_rate, USBXBLCState),
                                VMSTATE_END_OF_LIST() },
};

static void xblc_class_init(ObjectClass *klass, const void *data)
{
    DeviceClass *dc = DEVICE_CLASS(klass);
    USBDeviceClass *uc = USB_DEVICE_CLASS(klass);

    uc->product_desc = XBLC_STR;
    uc->usb_desc = &desc_xblc;
    uc->realize = xblc_realize;
    uc->unrealize = xblc_unrealize;
    uc->handle_reset = xblc_handle_reset;
    uc->handle_control = xblc_handle_control;
    uc->handle_data = xblc_handle_data;
    uc->handle_attach = usb_desc_attach;

    set_bit(DEVICE_CATEGORY_INPUT, dc->categories);
    dc->vmsd = &xblc_vmstate;
    dc->desc = XBLC_STR;
}

static const TypeInfo info_xblc = {
    .name = TYPE_USB_XBLC,
    .parent = TYPE_USB_DEVICE,
    .instance_size = sizeof(USBXBLCState),
    .class_init = xblc_class_init,
};

static void xblc_register_types(void)
{
    type_register_static(&info_xblc);
}

type_init(xblc_register_types)
