/*
 * xemu notification sinks.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core has no user interface: messages that used to become on-screen
 * toasts become core events and log lines, and the shell decides what to show.
 */

#include "qemu/osdep.h"
#include "xemu-notifications.h"

#include <stdio.h>

#include "../xgrid-core/events/xgrid-events.h"

static void xemu_notify_line(const char *kind, const char *msg, uint32_t level)
{
    xgrid_event_emit(XGRID_EVENT_LOG, level, "core", 0, msg);
    fprintf(stderr, "xemu: %s%s\n", kind != NULL ? kind : "",
            msg != NULL ? msg : "");
    fflush(stderr);
}

void xemu_queue_notification(const char *msg)
{
    xemu_notify_line(NULL, msg, XGRID_EVENT_INFO);
}

void xemu_queue_notification_warning(const char *msg)
{
    xemu_notify_line("warning: ", msg, XGRID_EVENT_WARNING);
}

void xemu_queue_error_message(const char *msg)
{
    xemu_notify_line("error: ", msg, XGRID_EVENT_ERROR);
}
