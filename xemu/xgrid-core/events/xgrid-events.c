/*
 * XGrid core events.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See events/xgrid-events.h. The ring holds the last events for polling
 * transports; the callback delivers the same events in-process. Neither path
 * allocates, so an event can be emitted from any core thread.
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"
#include "qemu/timer.h"

#include "xgrid-events.h"

#include <stdarg.h>
#include <string.h>

#define XGRID_EVENT_RING 256u

static XGridEvent g_events[XGRID_EVENT_RING];
static QemuMutex g_events_lock;
static bool g_events_initialized;
static uint32_t g_sequence;
static XGridEventCallback g_callback;
static void *g_callback_opaque;

void xgrid_event_init(void)
{
    if (g_events_initialized) {
        return;
    }

    qemu_mutex_init(&g_events_lock);
    memset(g_events, 0, sizeof(g_events));
    g_sequence = 0;
    g_callback = NULL;
    g_callback_opaque = NULL;
    g_events_initialized = true;
}

void xgrid_event_set_callback(XGridEventCallback callback, void *opaque)
{
    xgrid_event_init();
    qemu_mutex_lock(&g_events_lock);
    g_callback = callback;
    g_callback_opaque = opaque;
    qemu_mutex_unlock(&g_events_lock);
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
    XGridEvent event;
    XGridEventCallback callback;
    void *opaque;

    xgrid_event_init();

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

    qemu_mutex_lock(&g_events_lock);
    event.sequence = ++g_sequence;
    g_events[event.sequence % XGRID_EVENT_RING] = event;
    callback = g_callback;
    opaque = g_callback_opaque;
    qemu_mutex_unlock(&g_events_lock);

    if (callback != NULL) {
        callback(&event, opaque);
    }
}

bool xgrid_event_has_callback(void)
{
    bool has_callback;

    xgrid_event_init();
    qemu_mutex_lock(&g_events_lock);
    has_callback = g_callback != NULL;
    qemu_mutex_unlock(&g_events_lock);
    return has_callback;
}

void xgrid_event_log(uint32_t level, const char *subsystem,
                     const char *format, ...)
{
    char message[XGRID_EVENT_MESSAGE_MAX];
    const char *name = subsystem != NULL ? subsystem : "core";
    va_list args;

    if (format == NULL) {
        message[0] = '\0';
    } else {
        va_start(args, format);
        vsnprintf(message, sizeof(message), format, args);
        va_end(args);
    }

    if (!xgrid_event_has_callback()) {
        fprintf(stderr, "[core:%s] %s\n", name, message);
    }

    xgrid_event_emit(XGRID_EVENT_LOG, level, name, 0, message);
}

uint32_t xgrid_event_sequence(void)
{
    uint32_t sequence;

    xgrid_event_init();
    qemu_mutex_lock(&g_events_lock);
    sequence = g_sequence;
    qemu_mutex_unlock(&g_events_lock);
    return sequence;
}

bool xgrid_event_get(uint32_t sequence, XGridEvent *event)
{
    bool found = false;

    if (event == NULL) {
        return false;
    }

    xgrid_event_init();
    qemu_mutex_lock(&g_events_lock);
    if (sequence != 0 && sequence <= g_sequence &&
        g_sequence - sequence < XGRID_EVENT_RING) {
        *event = g_events[sequence % XGRID_EVENT_RING];
        found = event->sequence == sequence;
    }
    qemu_mutex_unlock(&g_events_lock);
    return found;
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

char *xgrid_events_to_json(uint32_t after, size_t *length)
{
    GString *out = g_string_new("[");
    uint32_t current;
    uint32_t sequence;
    bool first = true;

    xgrid_event_init();
    current = xgrid_event_sequence();

    for (sequence = after + 1; sequence != 0 && sequence <= current;
         sequence++) {
        XGridEvent event;

        if (!xgrid_event_get(sequence, &event)) {
            /* A concurrent emit overwrote the slot; skip the gap. */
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
