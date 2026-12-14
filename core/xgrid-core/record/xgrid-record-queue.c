/*
 * XGrid recording encode queue.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See xgrid-record-queue.h. The queue is process-wide: one worker serves the
 * live recording and the replay ring, and the backend decides which of them
 * receives the encoded sample.
 */

#include "xgrid-record-queue.h"

#include "qemu/osdep.h"

#define XGRID_RECORD_QUEUE_CAPACITY 64u
#define XGRID_RECORD_QUEUE_MAX_BYTES (64u * 1024u * 1024u)

typedef struct XGridRecordQueuedFrame {
    uint8_t *rgb;
    XGridFrameCapture capture;
    bool has_capture;
    int source_width;
    int width;
    int height;
    int64_t pts_us;
    int64_t now_us;
    bool live_due;
    bool replay_due;
} XGridRecordQueuedFrame;

struct XGridRecordQueue {
    GMutex lock;
    GCond cond;
    GThread *thread;
    XGridRecordQueuedFrame frames[XGRID_RECORD_QUEUE_CAPACITY];
    unsigned int head;
    unsigned int count;
    size_t bytes;
    bool busy;
    bool stopping;
    uint64_t dropped;
    XGridRecordEncodeFrame encode;
    void *opaque;
};

static gpointer xgrid_record_queue_worker(gpointer opaque)
{
    XGridRecordQueue *queue = opaque;

    for (;;) {
        XGridRecordQueuedFrame frame;

        g_mutex_lock(&queue->lock);
        while (queue->count == 0 && !queue->stopping) {
            g_cond_wait(&queue->cond, &queue->lock);
        }
        if (queue->stopping && queue->count == 0) {
            g_mutex_unlock(&queue->lock);
            break;
        }

        frame = queue->frames[queue->head];
        queue->head = (queue->head + 1) % XGRID_RECORD_QUEUE_CAPACITY;
        queue->count--;
        queue->bytes -= (size_t)frame.source_width * (size_t)frame.height * 3u;
        queue->busy = true;
        g_cond_broadcast(&queue->cond);
        g_mutex_unlock(&queue->lock);

        if (frame.has_capture) {
            const uint8_t *rgb = frame.capture.acquire(frame.capture.opaque);

            if (rgb != NULL) {
                queue->encode(queue->opaque, rgb, frame.source_width,
                              frame.width, frame.height, frame.pts_us,
                              frame.now_us, frame.live_due, frame.replay_due);
            }
            frame.capture.release(frame.capture.opaque);
        } else {
            queue->encode(queue->opaque, frame.rgb, frame.source_width,
                          frame.width, frame.height, frame.pts_us, frame.now_us,
                          frame.live_due, frame.replay_due);
            g_free(frame.rgb);
        }

        g_mutex_lock(&queue->lock);
        queue->busy = false;
        g_cond_broadcast(&queue->cond);
        g_mutex_unlock(&queue->lock);
    }

    return NULL;
}

static XGridRecordQueue *record_queue_singleton;
static gsize record_queue_ready;

XGridRecordQueue *xgrid_record_queue_get(XGridRecordEncodeFrame encode,
                                         void *opaque)
{
    if (g_once_init_enter(&record_queue_ready)) {
        XGridRecordQueue *queue = g_new0(XGridRecordQueue, 1);

        g_mutex_init(&queue->lock);
        g_cond_init(&queue->cond);
        queue->encode = encode;
        queue->opaque = opaque;
        queue->thread =
            g_thread_new("xgrid-record", xgrid_record_queue_worker, queue);
        g_atomic_pointer_set(&record_queue_singleton, queue);
        g_once_init_leave(&record_queue_ready, 1);
    }

    return xgrid_record_queue_peek();
}

XGridRecordQueue *xgrid_record_queue_peek(void)
{
    return g_atomic_pointer_get(&record_queue_singleton);
}

bool xgrid_record_queue_push(XGridRecordQueue *queue, const uint8_t *rgb,
                             int source_width, int width, int height,
                             int64_t pts_us, int64_t now_us, bool live_due,
                             bool replay_due)
{
    XGridRecordQueuedFrame frame;
    size_t size;

    if (queue == NULL || rgb == NULL || width <= 0 || height <= 0 ||
        source_width < width) {
        return false;
    }

    size = (size_t)source_width * (size_t)height * 3u;
    if (size / 3u != (size_t)source_width * (size_t)height) {
        return false;
    }

    /*
     * Reject early while the queue is already full: a sustained overload must
     * not make the render thread allocate and copy a frame it will drop.
     */
    g_mutex_lock(&queue->lock);
    if (queue->stopping || queue->count == XGRID_RECORD_QUEUE_CAPACITY ||
        queue->bytes + size > XGRID_RECORD_QUEUE_MAX_BYTES) {
        queue->dropped++;
        g_mutex_unlock(&queue->lock);
        return false;
    }
    g_mutex_unlock(&queue->lock);

    frame.rgb = g_try_malloc(size);
    if (frame.rgb == NULL) {
        g_mutex_lock(&queue->lock);
        queue->dropped++;
        g_mutex_unlock(&queue->lock);
        return false;
    }
    memcpy(frame.rgb, rgb, size);
    frame.source_width = source_width;
    frame.width = width;
    frame.height = height;
    frame.pts_us = pts_us;
    frame.now_us = now_us;
    frame.live_due = live_due;
    frame.replay_due = replay_due;
    frame.has_capture = false;
    xgrid_frame_capture_init(&frame.capture);

    g_mutex_lock(&queue->lock);
    if (queue->stopping || queue->count == XGRID_RECORD_QUEUE_CAPACITY ||
        queue->bytes + size > XGRID_RECORD_QUEUE_MAX_BYTES) {
        queue->dropped++;
        g_mutex_unlock(&queue->lock);
        g_free(frame.rgb);
        return false;
    }

    queue->frames[(queue->head + queue->count) % XGRID_RECORD_QUEUE_CAPACITY] =
        frame;
    queue->count++;
    queue->bytes += size;
    g_cond_broadcast(&queue->cond);
    g_mutex_unlock(&queue->lock);
    return true;
}

bool xgrid_record_queue_push_capture(XGridRecordQueue *queue,
                                     const XGridFrameCapture *capture,
                                     int source_width, int width, int height,
                                     int64_t pts_us, int64_t now_us,
                                     bool live_due, bool replay_due)
{
    XGridRecordQueuedFrame frame;
    size_t size;

    if (queue == NULL || !xgrid_frame_capture_valid(capture) || width <= 0 ||
        height <= 0 || source_width < width) {
        return false;
    }

    size = (size_t)source_width * (size_t)height * 3u;
    if (size / 3u != (size_t)source_width * (size_t)height) {
        return false;
    }

    g_mutex_lock(&queue->lock);
    if (queue->stopping || queue->count == XGRID_RECORD_QUEUE_CAPACITY ||
        queue->bytes + size > XGRID_RECORD_QUEUE_MAX_BYTES) {
        queue->dropped++;
        g_mutex_unlock(&queue->lock);
        return false;
    }

    memset(&frame, 0, sizeof(frame));
    frame.capture = *capture;
    frame.has_capture = true;
    frame.source_width = source_width;
    frame.width = width;
    frame.height = height;
    frame.pts_us = pts_us;
    frame.now_us = now_us;
    frame.live_due = live_due;
    frame.replay_due = replay_due;

    queue->frames[(queue->head + queue->count) % XGRID_RECORD_QUEUE_CAPACITY] =
        frame;
    queue->count++;
    queue->bytes += size;
    g_cond_broadcast(&queue->cond);
    g_mutex_unlock(&queue->lock);
    return true;
}

void xgrid_record_queue_drain(XGridRecordQueue *queue)
{
    if (queue == NULL) {
        return;
    }

    g_mutex_lock(&queue->lock);
    while (queue->count > 0 || queue->busy) {
        g_cond_wait(&queue->cond, &queue->lock);
    }
    g_mutex_unlock(&queue->lock);
}

void xgrid_record_queue_reset(XGridRecordQueue *queue)
{
    if (queue == NULL) {
        return;
    }

    xgrid_record_queue_drain(queue);
    g_mutex_lock(&queue->lock);
    queue->dropped = 0;
    g_mutex_unlock(&queue->lock);
}

void xgrid_record_queue_stats(XGridRecordQueue *queue, uint32_t *depth,
                              uint64_t *dropped)
{
    if (depth != NULL) {
        *depth = 0;
    }
    if (dropped != NULL) {
        *dropped = 0;
    }
    if (queue == NULL) {
        return;
    }

    g_mutex_lock(&queue->lock);
    if (depth != NULL) {
        *depth = queue->count;
    }
    if (dropped != NULL) {
        *dropped = queue->dropped;
    }
    g_mutex_unlock(&queue->lock);
}
