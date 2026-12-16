/*
 * XGrid recording encode queue tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The queue is process-wide, so this binary uses one callback and resets the
 * queue between cases. The blocking mode fills the queue deterministically to
 * exercise the drop path.
 */

#include "qemu/osdep.h"

#include "xgrid-core/record/xgrid-record-queue.h"

static GMutex test_lock;
static GCond test_cond;
static bool block_encode;
static bool block_capture;
static int encoded_count;
static int64_t encoded_pts[128];
static int order_errors;
static int capture_acquires;
static int capture_releases;
static int barrier_calls;
static int encoded_before_barrier;
static int capture_marker;
static uint8_t capture_rgb[2 * 2 * 3];

static bool encode_frame(void *opaque, const uint8_t *rgb, int source_width,
                         int width, int height, int64_t pts_us, int64_t now_us,
                         bool live_due, bool replay_due)
{
    (void)opaque;
    (void)rgb;
    (void)now_us;
    (void)live_due;
    (void)replay_due;

    g_mutex_lock(&test_lock);
    while (block_encode) {
        g_cond_wait(&test_cond, &test_lock);
    }
    if (source_width != width || width != 2 || height != 2 ||
        encoded_count >= (int)G_N_ELEMENTS(encoded_pts)) {
        order_errors++;
    } else {
        encoded_pts[encoded_count] = pts_us;
        encoded_count++;
    }
    g_mutex_unlock(&test_lock);
    return true;
}

static void reset_counters(void)
{
    g_mutex_lock(&test_lock);
    block_encode = false;
    block_capture = false;
    encoded_count = 0;
    order_errors = 0;
    capture_acquires = 0;
    capture_releases = 0;
    barrier_calls = 0;
    encoded_before_barrier = -1;
    memset(encoded_pts, 0, sizeof(encoded_pts));
    g_cond_broadcast(&test_cond);
    g_mutex_unlock(&test_lock);
}

static void push_frames(XGridRecordQueue *queue, int count)
{
    uint8_t rgb[2 * 2 * 3] = { 0 };

    for (int i = 0; i < count; i++) {
        (void)xgrid_record_queue_push(queue, rgb, 2, 2, 2, (int64_t)i * 1000, 0,
                                      true, false);
    }
}

static const uint8_t *test_capture_acquire(void *opaque)
{
    g_assert_true(opaque == &capture_marker);
    g_mutex_lock(&test_lock);
    capture_acquires++;
    g_cond_broadcast(&test_cond);
    while (block_capture) {
        g_cond_wait(&test_cond, &test_lock);
    }
    g_mutex_unlock(&test_lock);
    return capture_rgb;
}

static void test_capture_release(void *opaque)
{
    g_assert_true(opaque == &capture_marker);
    g_mutex_lock(&test_lock);
    capture_releases++;
    g_mutex_unlock(&test_lock);
}

static XGridFrameCapture make_capture(void)
{
    XGridFrameCapture capture;

    capture.opaque = &capture_marker;
    capture.acquire = test_capture_acquire;
    capture.release = test_capture_release;
    return capture;
}

static void test_capture_lease(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);
    XGridFrameCapture capture = make_capture();

    reset_counters();
    xgrid_record_queue_reset(queue);
    g_assert_true(xgrid_record_queue_push_capture(
        queue, &capture, 2, 2, 2, 1000, 0, true, false));
    g_assert_true(xgrid_record_queue_push_capture(
        queue, &capture, 2, 2, 2, 2000, 0, true, false));
    xgrid_record_queue_drain(queue);

    g_assert_cmpint(encoded_count, ==, 2);
    g_assert_cmpint(order_errors, ==, 0);
    g_assert_cmpint(capture_acquires, ==, 2);
    g_assert_cmpint(capture_releases, ==, 2);
    g_assert_cmpint(encoded_pts[0], ==, 1000);
    g_assert_cmpint(encoded_pts[1], ==, 2000);
}

static void test_capture_rejected_keeps_owner(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);
    XGridFrameCapture capture = make_capture();
    uint64_t dropped = 0;
    int rejected = 0;

    reset_counters();
    xgrid_record_queue_reset(queue);
    g_mutex_lock(&test_lock);
    block_encode = true;
    g_mutex_unlock(&test_lock);

    for (int i = 0; i < 80; i++) {
        if (!xgrid_record_queue_push_capture(
                queue, &capture, 2, 2, 2, (int64_t)i * 1000, 0, true,
                false)) {
            rejected++;
        }
    }
    g_assert_cmpint(rejected, >, 0);
    /* Refused captures stay with the caller; the worker owns one at most. */
    g_assert_cmpint(capture_acquires, <=, 1);
    g_assert_cmpint(capture_releases, ==, 0);

    g_mutex_lock(&test_lock);
    block_encode = false;
    g_cond_broadcast(&test_cond);
    g_mutex_unlock(&test_lock);
    xgrid_record_queue_drain(queue);
    g_assert_cmpint(capture_acquires, ==, 80 - rejected);
    g_assert_cmpint(capture_releases, ==, 80 - rejected);
    xgrid_record_queue_stats(queue, NULL, &dropped);
    g_assert_cmpuint(dropped, >=, (uint64_t)rejected);
}

static void test_order(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);
    uint32_t depth = 0;

    reset_counters();
    xgrid_record_queue_reset(queue);
    push_frames(queue, 8);
    xgrid_record_queue_drain(queue);

    g_assert_cmpint(encoded_count, ==, 8);
    g_assert_cmpint(order_errors, ==, 0);
    for (int i = 0; i < encoded_count; i++) {
        g_assert_cmpint(encoded_pts[i], ==, (int64_t)i * 1000);
    }
    xgrid_record_queue_stats(queue, &depth, NULL);
    g_assert_cmpuint(depth, ==, 0);
}

static void test_drop_when_full(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);
    uint32_t depth = 0;
    uint64_t dropped = 0;

    reset_counters();
    xgrid_record_queue_reset(queue);

    g_mutex_lock(&test_lock);
    block_encode = true;
    g_mutex_unlock(&test_lock);

    /*
     * One frame may already be in the worker when the queue fills, so at most
     * capacity + 1 of these are accepted. Push enough to make a drop certain.
     */
    push_frames(queue, 80);

    g_mutex_lock(&test_lock);
    block_encode = false;
    g_cond_broadcast(&test_cond);
    g_mutex_unlock(&test_lock);

    xgrid_record_queue_drain(queue);
    xgrid_record_queue_stats(queue, &depth, &dropped);

    g_assert_cmpint(encoded_count + (int)dropped, ==, 80);
    g_assert_cmpint(encoded_count, >=, 64);
    g_assert_cmpint(encoded_count, <=, 65);
    g_assert_cmpint(order_errors, ==, 0);
    /* Drops leave gaps, but the worker must never reorder the survivors. */
    for (int i = 1; i < encoded_count; i++) {
        g_assert_cmpint(encoded_pts[i], >, encoded_pts[i - 1]);
    }
    g_assert_cmpuint(depth, ==, 0);
    g_assert_cmpuint(dropped, >=, 15);
}

static void test_barrier_callback(void *opaque)
{
    g_assert_true(opaque == &capture_marker);
    g_mutex_lock(&test_lock);
    barrier_calls++;
    encoded_before_barrier = encoded_count;
    g_mutex_unlock(&test_lock);
}

static void test_barrier_runs_after_queued_frames(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);

    reset_counters();
    xgrid_record_queue_reset(queue);
    push_frames(queue, 2);
    g_assert_true(xgrid_record_queue_push_barrier(
        queue, test_barrier_callback, &capture_marker));
    xgrid_record_queue_drain(queue);

    g_assert_cmpint(encoded_count, ==, 2);
    g_assert_cmpint(barrier_calls, ==, 1);
    g_assert_cmpint(encoded_before_barrier, ==, 2);
}

static void test_barrier_does_not_block_on_capture(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);
    XGridFrameCapture capture = make_capture();

    reset_counters();
    xgrid_record_queue_reset(queue);
    g_mutex_lock(&test_lock);
    block_capture = true;
    g_mutex_unlock(&test_lock);

    g_assert_true(xgrid_record_queue_push_capture(
        queue, &capture, 2, 2, 2, 1000, 0, true, false));
    g_assert_true(xgrid_record_queue_push_barrier(
        queue, test_barrier_callback, &capture_marker));

    g_mutex_lock(&test_lock);
    while (capture_acquires == 0) {
        g_cond_wait(&test_cond, &test_lock);
    }
    g_assert_cmpint(barrier_calls, ==, 0);
    block_capture = false;
    g_cond_broadcast(&test_cond);
    g_mutex_unlock(&test_lock);

    xgrid_record_queue_drain(queue);
    g_assert_cmpint(encoded_count, ==, 1);
    g_assert_cmpint(capture_releases, ==, 1);
    g_assert_cmpint(barrier_calls, ==, 1);
    g_assert_cmpint(encoded_before_barrier, ==, 1);
}

static void test_reset_clears_dropped(void)
{
    XGridRecordQueue *queue = xgrid_record_queue_get(encode_frame, NULL);
    uint64_t dropped = 1;

    reset_counters();
    xgrid_record_queue_reset(queue);
    xgrid_record_queue_stats(queue, NULL, &dropped);
    g_assert_cmpuint(dropped, ==, 0);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/record-queue/order", test_order);
    g_test_add_func("/xgrid/record-queue/drop", test_drop_when_full);
    g_test_add_func("/xgrid/record-queue/capture-lease", test_capture_lease);
    g_test_add_func("/xgrid/record-queue/capture-rejected",
                    test_capture_rejected_keeps_owner);
    g_test_add_func("/xgrid/record-queue/barrier-order",
                    test_barrier_runs_after_queued_frames);
    g_test_add_func("/xgrid/record-queue/barrier-capture",
                    test_barrier_does_not_block_on_capture);
    g_test_add_func("/xgrid/record-queue/reset", test_reset_clears_dropped);

    return g_test_run();
}
