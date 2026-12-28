/*
 * XGrid core-drawn presentation overlay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The shell selects the frame-rate and diagnostics overlays through the ABI or
 * the control channel; the core draws them over its own picture. This module
 * owns the counters, the text and the rasterised panel so the OpenGL and
 * Vulkan presenters only upload one RGBA texture and composite it.
 *
 * The overlay is not part of the emulated picture: it is never published to the
 * display sink, recorded, or written into a screenshot.
 */

#ifndef XEMU_OVERLAY_H
#define XEMU_OVERLAY_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** One rasterised overlay panel in framebuffer pixels. */
typedef struct XemuOverlayFrame {
    /** RGBA8 pixels, top row first, width * height * 4 bytes. */
    const uint8_t *pixels;
    int width;
    int height;
    /** Left edge in framebuffer pixels. */
    int x;
    /** Top edge in framebuffer pixels. */
    int y;
    /** Changes whenever the pixels change, so presenters can cache uploads. */
    uint32_t serial;
} XemuOverlayFrame;

/**
 * Returns true when an enabled overlay (or a speed badge that is visible or
 * just changed) needs a periodic presented frame to refresh or clear itself.
 * Does not count or rasterise a presentation.
 */
bool xemu_overlay_refresh_due(void);

/**
 * Counts one presented frame and returns the panel to composite over it.
 *
 * Called once per presented frame on the presenter's thread, after the picture
 * has been drawn. Returns false when both overlays are off.
 */
bool xemu_overlay_frame(int surface_width, int surface_height,
                        int picture_width, int picture_height,
                        XemuOverlayFrame *frame);

/** Releases the cached panel. */
void xemu_overlay_shutdown(void);

/** Snapshot of the rolling presented-frame cadence published by the core. */
typedef struct XemuOverlayCadence {
    /** Presented frames counted since the overlay module started. */
    uint64_t frames;
    /** Number of intervals in the rolling window; zero until two presents. */
    uint32_t samples;
    uint32_t p50_us;
    uint32_t p95_us;
    uint32_t p99_us;
    uint32_t max_us;
    uint32_t mean_us;
} XemuOverlayCadence;

/**
 * Copies the latest rolling presented-frame cadence. Safe to call from the
 * control thread while the presenter counts frames.
 */
void xemu_overlay_present_cadence(XemuOverlayCadence *out);

#ifdef __cplusplus
}
#endif

#endif /* XEMU_OVERLAY_H */
