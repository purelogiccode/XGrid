/*
 * XGrid recording encode queue.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The render thread copies a frame into a bounded queue and returns. One worker
 * encodes the frames in order and writes the container, so x264/JPEG work and
 * disk writes never block presentation. A full queue drops the newest frame and
 * counts it; callers drain the queue before a recording or replay is finalized.
 */

#ifndef XGRID_RECORD_QUEUE_H
#define XGRID_RECORD_QUEUE_H

#include <stdbool.h>
#include <stdint.h>

#include "../display/xgrid-frame-capture.h"

#ifdef __cplusplus
extern "C" {
#endif

/** Encodes one queued frame. The queue calls this on its worker thread. */
typedef bool (*XGridRecordEncodeFrame)(void *opaque, const uint8_t *rgb,
                                       int source_width, int width, int height,
                                       int64_t pts_us, int64_t now_us,
                                       bool live_due, bool replay_due);

/** Runs one worker-ordered callback behind every frame queued before it. */
typedef void (*XGridRecordQueueBarrier)(void *opaque);

typedef struct XGridRecordQueue XGridRecordQueue;

/** Creates the queue once; later calls return the same queue. */
XGridRecordQueue *xgrid_record_queue_get(XGridRecordEncodeFrame encode,
                                         void *opaque);

/** Returns the queue when it exists, or NULL without creating it. */
XGridRecordQueue *xgrid_record_queue_peek(void);

/**
 * Copies one frame into the queue. Returns false when the queue is full or the
 * frame is invalid; the caller keeps its own buffer.
 */
bool xgrid_record_queue_push(XGridRecordQueue *queue, const uint8_t *rgb,
                             int source_width, int width, int height,
                             int64_t pts_us, int64_t now_us, bool live_due,
                             bool replay_due);

/**
 * Queues one asynchronous capture lease without copying pixels or allocating a
 * CPU buffer. The worker calls acquire() before encoding and release() after
 * encoding. On failure the caller still owns the lease and must release it.
 */
bool xgrid_record_queue_push_capture(XGridRecordQueue *queue,
                                     const XGridFrameCapture *capture,
                                     int source_width, int width, int height,
                                     int64_t pts_us, int64_t now_us,
                                     bool live_due, bool replay_due);

/**
 * Queues a worker callback behind every frame already queued, without
 * blocking the caller. Use this to finalize a recording or drop a replay ring
 * from the render thread when pending frames may still hold asynchronous
 * capture leases whose readback needs that same thread's capture poll.
 * Returns false when no barrier slot is available.
 */
bool xgrid_record_queue_push_barrier(XGridRecordQueue *queue,
                                     XGridRecordQueueBarrier callback,
                                     void *opaque);

/** Waits until every queued frame and the current encode have finished. */
void xgrid_record_queue_drain(XGridRecordQueue *queue);

/** Drains the queue and clears the dropped-frame counter. */
void xgrid_record_queue_reset(XGridRecordQueue *queue);

/** Returns the queued frame count and the dropped-frame count. */
void xgrid_record_queue_stats(XGridRecordQueue *queue, uint32_t *depth,
                              uint64_t *dropped);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_RECORD_QUEUE_H */
