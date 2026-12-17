/*
 * XGrid frame mailbox tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/display/xgrid-frame-mailbox.h"

static XGridFrameSurface make_surface(intptr_t handle)
{
    XGridFrameSurface surface;

    xgrid_frame_surface_init(&surface);
    surface.kind = XGRID_FRAME_KIND_MEMORY;
    surface.handle = handle;
    surface.width = 640;
    surface.height = 480;
    return surface;
}

static void test_publish_acquire_release(void)
{
    XGridFrameMailbox mailbox;
    XGridFrameSurface surface;

    xgrid_frame_mailbox_init(&mailbox);

    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    surface = make_surface(1);
    xgrid_frame_mailbox_publish(&mailbox, &surface);

    g_assert_true(xgrid_frame_mailbox_acquire(&mailbox, &surface));
    g_assert_true(surface.handle == 1);
    g_assert_cmpuint(surface.width, ==, 640);

    /* A frame in use cannot be acquired twice. */
    g_assert_false(xgrid_frame_mailbox_acquire(&mailbox, &surface));

    xgrid_frame_mailbox_release(&mailbox);

    /*
     * Acquire consumes the published frame: re-acquiring without a new publish
     * returns nothing, so the host asks the renderer for a fresh frame instead
     * of re-presenting the old one.
     */
    g_assert_false(xgrid_frame_mailbox_acquire(&mailbox, &surface));

    xgrid_frame_mailbox_destroy(&mailbox);
}

static void test_publish_dropped_while_in_use(void)
{
    XGridFrameMailbox mailbox;
    XGridFrameSurface surface;

    xgrid_frame_mailbox_init(&mailbox);

    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    surface = make_surface(1);
    xgrid_frame_mailbox_publish(&mailbox, &surface);
    g_assert_true(xgrid_frame_mailbox_acquire(&mailbox, &surface));

    /* The host still samples the frame, so the renderer must drop a late one. */
    g_assert_false(xgrid_frame_mailbox_begin_publish(&mailbox));
    g_assert_true(xgrid_frame_mailbox_in_use(&mailbox));

    xgrid_frame_mailbox_release(&mailbox);
    g_assert_false(xgrid_frame_mailbox_in_use(&mailbox));
    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    xgrid_frame_mailbox_abort_publish(&mailbox);

    xgrid_frame_mailbox_destroy(&mailbox);
}

static void test_abort_publish(void)
{
    XGridFrameMailbox mailbox;
    XGridFrameSurface surface;

    xgrid_frame_mailbox_init(&mailbox);

    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    xgrid_frame_mailbox_abort_publish(&mailbox);

    g_assert_false(xgrid_frame_mailbox_acquire(&mailbox, &surface));
    g_assert_false(xgrid_frame_mailbox_in_use(&mailbox));

    /* An aborted publish does not wedge the mailbox. */
    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    surface = make_surface(7);
    xgrid_frame_mailbox_publish(&mailbox, &surface);
    g_assert_true(xgrid_frame_mailbox_acquire(&mailbox, &surface));
    g_assert_true(surface.handle == 7);

    xgrid_frame_mailbox_release(&mailbox);
    xgrid_frame_mailbox_destroy(&mailbox);
}

static void test_discard_published_frame(void)
{
    XGridFrameMailbox mailbox;
    XGridFrameSurface surface;

    xgrid_frame_mailbox_init(&mailbox);

    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    surface = make_surface(11);
    xgrid_frame_mailbox_publish(&mailbox, &surface);

    /* A renderer switch drops the old backend's frame before it is sampled. */
    xgrid_frame_mailbox_discard(&mailbox);
    g_assert_false(xgrid_frame_mailbox_acquire(&mailbox, &surface));
    g_assert_false(xgrid_frame_mailbox_in_use(&mailbox));

    /* The mailbox still accepts the new backend's next frame. */
    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    surface = make_surface(12);
    xgrid_frame_mailbox_publish(&mailbox, &surface);
    g_assert_true(xgrid_frame_mailbox_acquire(&mailbox, &surface));
    g_assert_true(surface.handle == 12);

    xgrid_frame_mailbox_release(&mailbox);
    xgrid_frame_mailbox_destroy(&mailbox);
}

static void test_discard_keeps_acquired_frame(void)
{
    XGridFrameMailbox mailbox;
    XGridFrameSurface surface;

    xgrid_frame_mailbox_init(&mailbox);

    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    surface = make_surface(21);
    xgrid_frame_mailbox_publish(&mailbox, &surface);
    g_assert_true(xgrid_frame_mailbox_acquire(&mailbox, &surface));

    /* The consumer still owns the surface; the switch must wait for release. */
    xgrid_frame_mailbox_discard(&mailbox);
    g_assert_true(xgrid_frame_mailbox_in_use(&mailbox));
    g_assert_false(xgrid_frame_mailbox_acquire(&mailbox, &surface));

    xgrid_frame_mailbox_release(&mailbox);
    g_assert_false(xgrid_frame_mailbox_in_use(&mailbox));
    g_assert_false(xgrid_frame_mailbox_acquire(&mailbox, &surface));

    xgrid_frame_mailbox_destroy(&mailbox);
}

static void test_mailboxes_are_independent(void)
{
    XGridFrameMailbox first;
    XGridFrameMailbox second;
    XGridFrameSurface surface;

    xgrid_frame_mailbox_init(&first);
    xgrid_frame_mailbox_init(&second);

    g_assert_true(xgrid_frame_mailbox_begin_publish(&first));
    surface = make_surface(3);
    xgrid_frame_mailbox_publish(&first, &surface);

    g_assert_true(xgrid_frame_mailbox_acquire(&first, &surface));
    g_assert_true(surface.handle == 3);
    g_assert_false(xgrid_frame_mailbox_acquire(&second, &surface));

    xgrid_frame_mailbox_release(&first);
    xgrid_frame_mailbox_destroy(&first);
    xgrid_frame_mailbox_destroy(&second);
}

static void test_init_over_uninitialized_storage(void)
{
    XGridFrameMailbox mailbox;

    /* Callers may hand init raw storage; it must not read the old flags. */
    memset(&mailbox, 0xA5, sizeof(mailbox));
    xgrid_frame_mailbox_init(&mailbox);

    g_assert_false(xgrid_frame_mailbox_in_use(&mailbox));
    g_assert_true(xgrid_frame_mailbox_begin_publish(&mailbox));
    xgrid_frame_mailbox_abort_publish(&mailbox);
    xgrid_frame_mailbox_destroy(&mailbox);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/mailbox/acquire",
                    test_publish_acquire_release);
    g_test_add_func("/xgrid/mailbox/drop",
                    test_publish_dropped_while_in_use);
    g_test_add_func("/xgrid/mailbox/abort", test_abort_publish);
    g_test_add_func("/xgrid/mailbox/discard",
                    test_discard_published_frame);
    g_test_add_func("/xgrid/mailbox/discard-in-use",
                    test_discard_keeps_acquired_frame);
    g_test_add_func("/xgrid/mailbox/independent",
                    test_mailboxes_are_independent);
    g_test_add_func("/xgrid/mailbox/init-uninitialized",
                    test_init_over_uninitialized_storage);

    return g_test_run();
}
