/*
 * XGrid frame mailbox.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See display/xgrid-frame-mailbox.h.
 */

#include "qemu/osdep.h"

#include "xgrid-frame-mailbox.h"

void xgrid_frame_mailbox_init(XGridFrameMailbox *mailbox)
{
    if (mailbox == NULL || mailbox->initialized) {
        return;
    }

    qemu_mutex_init(&mailbox->lock);
    xgrid_frame_surface_init(&mailbox->surface);
    mailbox->valid = false;
    mailbox->in_use = false;
    mailbox->publishing = false;
    mailbox->sequence = 0;
    mailbox->initialized = true;
}

void xgrid_frame_mailbox_destroy(XGridFrameMailbox *mailbox)
{
    if (mailbox == NULL || !mailbox->initialized) {
        return;
    }

    qemu_mutex_destroy(&mailbox->lock);
    mailbox->initialized = false;
}

bool xgrid_frame_mailbox_begin_publish(XGridFrameMailbox *mailbox)
{
    bool allowed = false;

    if (mailbox == NULL || !mailbox->initialized) {
        return false;
    }

    qemu_mutex_lock(&mailbox->lock);
    if (!mailbox->in_use && !mailbox->publishing) {
        mailbox->publishing = true;
        allowed = true;
    }
    qemu_mutex_unlock(&mailbox->lock);
    return allowed;
}

void xgrid_frame_mailbox_publish(XGridFrameMailbox *mailbox,
                                 const XGridFrameSurface *surface)
{
    if (mailbox == NULL || !mailbox->initialized || surface == NULL) {
        return;
    }

    qemu_mutex_lock(&mailbox->lock);
    if (mailbox->publishing) {
        mailbox->surface = *surface;
        mailbox->valid = true;
        mailbox->publishing = false;
        mailbox->sequence++;
    }
    qemu_mutex_unlock(&mailbox->lock);
}

void xgrid_frame_mailbox_abort_publish(XGridFrameMailbox *mailbox)
{
    if (mailbox == NULL || !mailbox->initialized) {
        return;
    }

    qemu_mutex_lock(&mailbox->lock);
    mailbox->publishing = false;
    qemu_mutex_unlock(&mailbox->lock);
}

bool xgrid_frame_mailbox_acquire(XGridFrameMailbox *mailbox,
                                 XGridFrameSurface *surface)
{
    bool acquired = false;

    if (mailbox == NULL || !mailbox->initialized || surface == NULL) {
        return false;
    }

    qemu_mutex_lock(&mailbox->lock);
    if (mailbox->valid && !mailbox->in_use && !mailbox->publishing) {
        *surface = mailbox->surface;
        /*
         * Acquire consumes the published frame. The next request triggers a
         * new render instead of re-presenting this one; the renderer publishes
         * the replacement after the host releases it.
         */
        mailbox->valid = false;
        mailbox->in_use = true;
        acquired = true;
    }
    qemu_mutex_unlock(&mailbox->lock);
    return acquired;
}

void xgrid_frame_mailbox_release(XGridFrameMailbox *mailbox)
{
    if (mailbox == NULL || !mailbox->initialized) {
        return;
    }

    qemu_mutex_lock(&mailbox->lock);
    mailbox->in_use = false;
    qemu_mutex_unlock(&mailbox->lock);
}

void xgrid_frame_mailbox_discard(XGridFrameMailbox *mailbox)
{
    if (mailbox == NULL || !mailbox->initialized) {
        return;
    }

    qemu_mutex_lock(&mailbox->lock);
    mailbox->valid = false;
    qemu_mutex_unlock(&mailbox->lock);
}

bool xgrid_frame_mailbox_in_use(XGridFrameMailbox *mailbox)
{
    bool busy;

    if (mailbox == NULL || !mailbox->initialized) {
        return false;
    }

    qemu_mutex_lock(&mailbox->lock);
    busy = mailbox->in_use || mailbox->publishing;
    qemu_mutex_unlock(&mailbox->lock);
    return busy;
}
