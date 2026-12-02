/*
 * xemu notification sinks.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core has no user interface: messages that used to become on-screen
 * toasts are written to the core log instead, and the shell owns anything the
 * user should see. The declarations live in xemu-notifications.h so the rest
 * of the core keeps a single call site.
 */

#include "qemu/osdep.h"
#include "xemu-notifications.h"

#include <stdio.h>

static void xemu_notify_line(const char *kind, const char *msg)
{
    fprintf(stderr, "xemu: %s%s\n", kind != NULL ? kind : "",
            msg != NULL ? msg : "");
    fflush(stderr);
}

void xemu_queue_notification(const char *msg)
{
    xemu_notify_line(NULL, msg);
}

void xemu_queue_notification_warning(const char *msg)
{
    xemu_notify_line("warning: ", msg);
}

void xemu_queue_error_message(const char *msg)
{
    xemu_notify_line("error: ", msg);
}
