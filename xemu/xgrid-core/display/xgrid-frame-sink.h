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
#include <stddef.h>

#include "xgrid-frame.h"

#ifdef __cplusplus
extern "C" {
#endif

/** Sink layout version. */
#define XGRID_FRAME_SINK_VERSION 2u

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
     * Reads the last presented picture as BGRA. The caller owns the returned
     * buffer (g_free). Used by the headless display sink.
     */
    bool (*read_bgra)(void *opaque, const XGridFrameSurface *frame, bool flip,
                      void **pixels, int *width, int *height, int *stride);

    /**
     * Encodes the last presented picture as a PNG thumbnail. The caller owns
     * the returned buffer (g_free).
     */
    bool (*thumbnail_png)(void *opaque, const XGridFrameSurface *frame,
                          void **png, size_t *size);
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

/** Reads the presented picture as BGRA through the registered sink. */
bool xgrid_frame_sink_read_bgra(const XGridFrameSurface *frame, bool flip,
                                void **pixels, int *width, int *height,
                                int *stride);

/** Encodes the presented picture as a PNG thumbnail through the sink. */
bool xgrid_frame_sink_thumbnail_png(const XGridFrameSurface *frame, void **png,
                                    size_t *size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_FRAME_SINK_H */
