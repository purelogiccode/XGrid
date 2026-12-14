/*
 * XGrid frame sink.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See display/xgrid-frame-sink.h. Registration happens once during display
 * start and is read on the render loop, so the pointer is never freed.
 */

#include "qemu/osdep.h"

#include "xgrid-frame-sink.h"

static XGridFrameSink g_sink;

void xgrid_frame_sink_register(const XGridFrameSink *sink)
{
    if (sink == NULL) {
        memset(&g_sink, 0, sizeof(g_sink));
        return;
    }

    g_sink = *sink;
}

const XGridFrameSink *xgrid_frame_sink_get(void)
{
    return g_sink.present != NULL ? &g_sink : NULL;
}

bool xgrid_frame_sink_present(const XGridFrameSurface *frame, int width,
                              int height, bool flip)
{
    if (frame == NULL || g_sink.present == NULL) {
        return false;
    }

    return g_sink.present(g_sink.opaque, frame, width, height, flip);
}

bool xgrid_frame_sink_screenshot(const XGridFrameSurface *frame, bool flip)
{
    if (frame == NULL || g_sink.save_screenshot == NULL) {
        return false;
    }

    return g_sink.save_screenshot(g_sink.opaque, frame, flip);
}

uint8_t *xgrid_frame_sink_read_rgb(const XGridFrameSurface *frame, bool flip,
                                   int *width, int *height)
{
    if (width != NULL) {
        *width = 0;
    }
    if (height != NULL) {
        *height = 0;
    }
    if (frame == NULL || g_sink.read_rgb == NULL) {
        return NULL;
    }

    return g_sink.read_rgb(g_sink.opaque, frame, flip, width, height);
}

bool xgrid_frame_sink_capture(const XGridFrameSurface *frame, bool flip,
                              XGridFrameCapture *capture, int *width,
                              int *height)
{
    if (width != NULL) {
        *width = 0;
    }
    if (height != NULL) {
        *height = 0;
    }
    if (capture != NULL) {
        xgrid_frame_capture_init(capture);
    }
    if (frame == NULL || capture == NULL || width == NULL || height == NULL ||
        g_sink.capture == NULL) {
        return false;
    }

    return g_sink.capture(g_sink.opaque, frame, flip, capture, width, height);
}

void xgrid_frame_sink_capture_poll(void)
{
    if (g_sink.capture_poll != NULL) {
        g_sink.capture_poll(g_sink.opaque);
    }
}
