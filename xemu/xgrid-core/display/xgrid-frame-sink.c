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

bool xgrid_frame_sink_read_bgra(const XGridFrameSurface *frame, bool flip,
                                void **pixels, int *width, int *height,
                                int *stride)
{
    if (frame == NULL || g_sink.read_bgra == NULL) {
        return false;
    }

    return g_sink.read_bgra(g_sink.opaque, frame, flip, pixels, width, height,
                            stride);
}

bool xgrid_frame_sink_thumbnail_png(const XGridFrameSurface *frame, void **png,
                                    size_t *size)
{
    if (frame == NULL || g_sink.thumbnail_png == NULL) {
        return false;
    }

    return g_sink.thumbnail_png(g_sink.opaque, frame, png, size);
}
