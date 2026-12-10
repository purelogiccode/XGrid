/*
 * XGrid frame mailbox.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One published frame shared by the renderer (producer) and the frame sink
 * (consumer). The producer reserves the slot, renders, then publishes; the
 * consumer acquires the latest frame and releases it after sampling. A new
 * frame is dropped while the consumer holds the previous one, so presentation
 * never waits for the guest and the guest never waits for the display.
 *
 * The display texture is single-buffered, so "reserved" and "in use" are
 * exclusive: the consumer cannot acquire while a publish is in flight, and the
 * producer cannot start while the consumer holds the frame.
 */

#ifndef XGRID_FRAME_MAILBOX_H
#define XGRID_FRAME_MAILBOX_H

#include <stdbool.h>
#include <stdint.h>

#include "qemu/thread.h"

#include "xgrid-frame.h"

typedef struct XGridFrameMailbox {
    QemuMutex lock;
    bool initialized;
    bool valid;
    bool in_use;
    bool publishing;
    uint64_t sequence;
    XGridFrameSurface surface;
} XGridFrameMailbox;

/** Initializes the mailbox. Must run before any producer or consumer. */
void xgrid_frame_mailbox_init(XGridFrameMailbox *mailbox);

/** Destroys the mailbox. */
void xgrid_frame_mailbox_destroy(XGridFrameMailbox *mailbox);

/**
 * Reserves the slot for a publish.
 *
 * @return false when the consumer holds the frame or another publish is in
 *         flight; the caller drops this frame.
 */
bool xgrid_frame_mailbox_begin_publish(XGridFrameMailbox *mailbox);

/** Stores the rendered frame and releases the reservation. */
void xgrid_frame_mailbox_publish(XGridFrameMailbox *mailbox,
                                 const XGridFrameSurface *surface);

/** Releases a reservation without publishing (no surface this frame). */
void xgrid_frame_mailbox_abort_publish(XGridFrameMailbox *mailbox);

/**
 * Acquires the latest frame.
 *
 * @return false when no frame is available or a publish is in flight.
 */
bool xgrid_frame_mailbox_acquire(XGridFrameMailbox *mailbox,
                                 XGridFrameSurface *surface);

/** Releases the acquired frame. */
void xgrid_frame_mailbox_release(XGridFrameMailbox *mailbox);

/**
 * Drops the published frame.
 *
 * Used when the renderer that produced it is going away. A frame that is
 * currently held by a consumer is unaffected; the consumer still releases it
 * normally.
 */
void xgrid_frame_mailbox_discard(XGridFrameMailbox *mailbox);

/** Returns true while a frame is held or a publish is in flight. */
bool xgrid_frame_mailbox_in_use(XGridFrameMailbox *mailbox);

#endif /* XGRID_FRAME_MAILBOX_H */
