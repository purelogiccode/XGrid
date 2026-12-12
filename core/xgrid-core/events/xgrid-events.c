/*
 * XGrid core events.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See events/xgrid-events.h. The ring holds the last events for polling
 * transports; the callback delivers the same events in-process. Neither path
 * allocates, so an event can be emitted from any core thread. A context owns
 * one ring; the compatibility wrappers use the context's ring or a default.
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"
#include "qemu/timer.h"

#include "xgrid-events.h"

#include <stdarg.h>
#include <string.h>

#define XGRID_EVENT_RING 256u

struct XGridEventRing {
    XGridEvent events[XGRID_EVENT_RING];
    QemuMutex lock;
    bool initialized;
    uint32_t sequence;
    XGridEventCallback callback;
    void *callback_opaque;
};

static XGridEventRing g_default_ring;
static XGridEventRing *g_current_ring;

static XGridEventRing *xgrid_event_ring_current(void)
{
    XGridEventRing *ring = g_current_ring;

    if (ring == NULL) {
        ring = &g_default_ring;
        xgrid_event_ring_init(ring);
    }
    return ring;
}

void xgrid_event_ring_init(XGridEventRing *ring)
{
    if (ring == NULL || ring->initialized) {
        return;
    }

    qemu_mutex_init(&ring->lock);
    memset(ring->events, 0, sizeof(ring->events));
    ring->sequence = 0;
    ring->callback = NULL;
    ring->callback_opaque = NULL;
    ring->initialized = true;
}

XGridEventRing *xgrid_event_ring_create(void)
{
    XGridEventRing *ring = g_malloc0(sizeof(*ring));

    xgrid_event_ring_init(ring);
    return ring;
}

void xgrid_event_ring_destroy(XGridEventRing *ring)
{
    if (ring == NULL) {
        return;
    }

    if (ring->initialized) {
        qemu_mutex_destroy(&ring->lock);
    }
    g_free(ring);
}

void xgrid_event_select_ring(XGridEventRing *ring)
{
    g_current_ring = ring;
}

void xgrid_event_ring_set_callback(XGridEventRing *ring,
                                   XGridEventCallback callback, void *opaque)
{
    xgrid_event_ring_init(ring);
    if (ring == NULL) {
        return;
    }

    qemu_mutex_lock(&ring->lock);
    ring->callback = callback;
    ring->callback_opaque = opaque;
    qemu_mutex_unlock(&ring->lock);
}

void xgrid_event_ring_emit(XGridEventRing *ring, uint32_t type, uint32_t level,
                           uint32_t code, const char *subsystem, int32_t value,
                           const char *message)
{
    XGridEvent event;
    XGridEventCallback callback;
    void *opaque;

    xgrid_event_ring_init(ring);
    if (ring == NULL) {
        return;
    }

    memset(&event, 0, sizeof(event));
    event.version = XGRID_EVENT_VERSION;
    event.type = type;
    event.level = level;
    event.code = code;
    event.timestamp_ms = (uint64_t)qemu_clock_get_ms(QEMU_CLOCK_REALTIME);
    event.value = value;
    g_strlcpy(event.subsystem, subsystem != NULL ? subsystem : "",
              sizeof(event.subsystem));
    g_strlcpy(event.message, message != NULL ? message : "",
              sizeof(event.message));

    qemu_mutex_lock(&ring->lock);
    event.sequence = ++ring->sequence;
    ring->events[event.sequence % XGRID_EVENT_RING] = event;
    callback = ring->callback;
    opaque = ring->callback_opaque;
    qemu_mutex_unlock(&ring->lock);

    if (callback != NULL) {
        callback(&event, opaque);
    }
}

uint32_t xgrid_event_ring_sequence(XGridEventRing *ring)
{
    uint32_t sequence;

    xgrid_event_ring_init(ring);
    if (ring == NULL) {
        return 0;
    }

    qemu_mutex_lock(&ring->lock);
    sequence = ring->sequence;
    qemu_mutex_unlock(&ring->lock);
    return sequence;
}

bool xgrid_event_ring_get(XGridEventRing *ring, uint32_t sequence,
                          XGridEvent *event)
{
    bool found = false;

    if (event == NULL) {
        return false;
    }

    xgrid_event_ring_init(ring);
    if (ring == NULL) {
        return false;
    }

    qemu_mutex_lock(&ring->lock);
    if (sequence != 0 && sequence <= ring->sequence &&
        ring->sequence - sequence < XGRID_EVENT_RING) {
        *event = ring->events[sequence % XGRID_EVENT_RING];
        found = event->sequence == sequence;
    }
    qemu_mutex_unlock(&ring->lock);
    return found;
}

bool xgrid_event_ring_has_callback(XGridEventRing *ring)
{
    bool has_callback;

    xgrid_event_ring_init(ring);
    if (ring == NULL) {
        return false;
    }

    qemu_mutex_lock(&ring->lock);
    has_callback = ring->callback != NULL;
    qemu_mutex_unlock(&ring->lock);
    return has_callback;
}

static void xgrid_event_ring_logv(XGridEventRing *ring, uint32_t level,
                                  const char *subsystem, const char *format,
                                  va_list args) G_GNUC_PRINTF(4, 0);

static void xgrid_event_ring_logv(XGridEventRing *ring, uint32_t level,
                                  const char *subsystem, const char *format,
                                  va_list args)
{
    char message[XGRID_EVENT_MESSAGE_MAX];
    const char *name = subsystem != NULL ? subsystem : "core";

    if (format == NULL) {
        message[0] = '\0';
    } else {
        vsnprintf(message, sizeof(message), format, args);
    }

    if (!xgrid_event_ring_has_callback(ring)) {
        fprintf(stderr, "[core:%s] %s\n", name, message);
    }

    xgrid_event_ring_emit(ring, XGRID_EVENT_LOG, level, XGRID_EVENT_CODE_NONE,
                          name, 0, message);
}

void xgrid_event_ring_log(XGridEventRing *ring, uint32_t level,
                          const char *subsystem, const char *format, ...)
{
    va_list args;

    va_start(args, format);
    xgrid_event_ring_logv(ring, level, subsystem, format, args);
    va_end(args);
}

static void append_json_string(GString *out, const char *text)
{
    const unsigned char *p = (const unsigned char *)text;

    g_string_append_c(out, '"');
    for (; *p != '\0'; p++) {
        switch (*p) {
        case '"':
            g_string_append(out, "\\\"");
            break;
        case '\\':
            g_string_append(out, "\\\\");
            break;
        case '\b':
            g_string_append(out, "\\b");
            break;
        case '\f':
            g_string_append(out, "\\f");
            break;
        case '\n':
            g_string_append(out, "\\n");
            break;
        case '\r':
            g_string_append(out, "\\r");
            break;
        case '\t':
            g_string_append(out, "\\t");
            break;
        default:
            if (*p < 0x20) {
                g_string_append_printf(out, "\\u%04x", (unsigned int)*p);
            } else {
                g_string_append_c(out, (char)*p);
            }
            break;
        }
    }
    g_string_append_c(out, '"');
}

char *xgrid_event_ring_to_json(XGridEventRing *ring, uint32_t after,
                               size_t *length)
{
    GString *out = g_string_new("[");
    uint32_t current;
    uint32_t sequence;
    bool first = true;

    xgrid_event_ring_init(ring);
    current = xgrid_event_ring_sequence(ring);

    uint32_t start = after + 1;
    if (start == 0) {
        start = 1;
    }
    if (current >= XGRID_EVENT_RING) {
        uint32_t oldest = current - XGRID_EVENT_RING + 1;
        if (start < oldest) {
            start = oldest;
        }
    }

    for (sequence = start; sequence != 0 && sequence <= current;
         sequence++) {
        XGridEvent event;

        if (!xgrid_event_ring_get(ring, sequence, &event)) {
            continue;
        }

        if (!first) {
            g_string_append_c(out, ',');
        }
        first = false;

        g_string_append_printf(
            out,
            "{\"version\":%u,\"sequence\":%u,\"timestampMs\":%llu,"
            "\"type\":%u,\"level\":%u,\"code\":%u,\"value\":%d,\"subsystem\":",
            event.version, event.sequence,
            (unsigned long long)event.timestamp_ms, event.type, event.level,
            event.code, event.value);
        append_json_string(out, event.subsystem);
        g_string_append(out, ",\"message\":");
        append_json_string(out, event.message);
        g_string_append_c(out, '}');
    }

    g_string_append_c(out, ']');
    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, FALSE);
}

void xgrid_event_init(void)
{
    xgrid_event_ring_init(xgrid_event_ring_current());
}

void xgrid_event_set_callback(XGridEventCallback callback, void *opaque)
{
    xgrid_event_ring_set_callback(xgrid_event_ring_current(), callback, opaque);
}

void xgrid_event_emit(uint32_t type, uint32_t level, const char *subsystem,
                      int32_t value, const char *message)
{
    xgrid_event_emit_code(type, level, XGRID_EVENT_CODE_NONE, subsystem, value,
                          message);
}

void xgrid_event_emit_code(uint32_t type, uint32_t level, uint32_t code,
                           const char *subsystem, int32_t value,
                           const char *message)
{
    xgrid_event_ring_emit(xgrid_event_ring_current(), type, level, code,
                          subsystem, value, message);
}

uint32_t xgrid_event_sequence(void)
{
    return xgrid_event_ring_sequence(xgrid_event_ring_current());
}

bool xgrid_event_get(uint32_t sequence, XGridEvent *event)
{
    return xgrid_event_ring_get(xgrid_event_ring_current(), sequence, event);
}

char *xgrid_events_to_json(uint32_t after, size_t *length)
{
    return xgrid_event_ring_to_json(xgrid_event_ring_current(), after, length);
}

bool xgrid_event_has_callback(void)
{
    return xgrid_event_ring_has_callback(xgrid_event_ring_current());
}

void xgrid_event_log(uint32_t level, const char *subsystem,
                     const char *format, ...)
{
    va_list args;

    va_start(args, format);
    xgrid_event_ring_logv(xgrid_event_ring_current(), level, subsystem, format,
                          args);
    va_end(args);
}
