/*
 * XGrid frame sink.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The render loop hands one XGridFrameSurface to the registered sink. The sink
 * owns filtering and presentation for the surface kind it supports; today that
 * is the GL sink in `ui/xemu.c`, and a Vulkan sink can be added without
 * changing the render loop.
 *
 * A sink is core-internal: the shell never receives a frame.
 */

#ifndef XGRID_FRAME_SINK_H
#define XGRID_FRAME_SINK_H

#include <stdbool.h>

#include "xgrid-frame.h"

/** Sink layout version. */
#define XGRID_FRAME_SINK_VERSION 1u

typedef struct XGridFrameSink {
    uint32_t version;
    void *opaque;

    /**
     * Presents one frame in a window of @p width by @p height.
     *
     * @return true when the sink consumed the frame.
     */
    bool (*present)(void *opaque, const XGridFrameSurface *frame, int width,
                    int height, bool flip);

    /** Writes the frame as a PNG screenshot when the sink supports it. */
    bool (*save_screenshot)(void *opaque, const XGridFrameSurface *frame,
                            bool flip);

    /**
     * Copies the frame to a newly allocated top-down RGB8 buffer.
     *
     * The buffer has three bytes per pixel and is owned by the caller, which
     * frees it with g_free(). Returns NULL when the surface is unsupported.
     */
    uint8_t *(*read_rgb)(void *opaque, const XGridFrameSurface *frame,
                         bool flip, int *width, int *height);
} XGridFrameSink;

/** Registers the sink for this process. Pass NULL to clear it. */
void xgrid_frame_sink_register(const XGridFrameSink *sink);

/** Returns the registered sink, or NULL. */
const XGridFrameSink *xgrid_frame_sink_get(void);

/**
 * Presents @p frame through the registered sink.
 *
 * @return true when a sink consumed the frame.
 */
bool xgrid_frame_sink_present(const XGridFrameSurface *frame, int width,
                              int height, bool flip);

/** Writes @p frame as a screenshot through the registered sink. */
bool xgrid_frame_sink_screenshot(const XGridFrameSurface *frame, bool flip);

/**
 * Copies @p frame to a top-down RGB8 buffer through the registered sink.
 * The caller owns the returned buffer with g_free().
 */
uint8_t *xgrid_frame_sink_read_rgb(const XGridFrameSurface *frame, bool flip,
                                   int *width, int *height);

#endif /* XGRID_FRAME_SINK_H */
