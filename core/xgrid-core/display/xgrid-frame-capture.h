/*
 * XGrid asynchronous frame capture.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A frame sink may capture a published frame into a persistent ring slot
 * without waiting for the GPU or allocating a CPU buffer on the render thread.
 * The resulting lease is handed to the recording queue; its worker calls
 * acquire() to wait for the copy and obtain top-down RGB8 pixels, encodes the
 * frame and calls release() to return the slot to the ring. If the queue
 * refuses the capture, release() is called on the render thread instead.
 */

#ifndef XGRID_FRAME_CAPTURE_H
#define XGRID_FRAME_CAPTURE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* One capture ring slot leased to the recording path. */
typedef struct XGridFrameCapture {
    void *opaque;

    /**
     * Waits for the asynchronous copy and returns top-down RGB8 pixels.
     *
     * Called on the recording worker thread. The pointer stays owned by the
     * capture slot and is valid until release() is called. Returns NULL when
     * the slot could not be read (a device or context failure).
     */
    const uint8_t *(*acquire)(void *opaque);

    /**
     * Releases the slot back to its ring. Safe on the worker thread after
     * acquire() and on the render thread when a capture is discarded before
     * it is queued.
     */
    void (*release)(void *opaque);
} XGridFrameCapture;

/** Initializes a capture lease to the empty value. */
static inline void xgrid_frame_capture_init(XGridFrameCapture *capture)
{
    if (capture == NULL) {
        return;
    }

    capture->opaque = NULL;
    capture->acquire = NULL;
    capture->release = NULL;
}

/** Returns true when @p capture holds a live slot lease. */
static inline bool xgrid_frame_capture_valid(const XGridFrameCapture *capture)
{
    return capture != NULL && capture->opaque != NULL &&
           capture->acquire != NULL && capture->release != NULL;
}

#ifdef __cplusplus
}
#endif

#endif /* XGRID_FRAME_CAPTURE_H */
