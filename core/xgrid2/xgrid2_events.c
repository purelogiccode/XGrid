/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - structured core
 * event ring for the shell's EVENTS and DIAGNOSTICS commands.
 */
#include "xgrid2_events.h"

#include <pthread.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#define XGRID2_EVENT_RING 256u

static pthread_mutex_t g_event_lock = PTHREAD_MUTEX_INITIALIZER;
static XGridEvent g_events[XGRID2_EVENT_RING];
static uint32_t g_event_sequence;

static uint64_t now_ms(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_REALTIME, &ts);
    return (uint64_t)ts.tv_sec * 1000u + (uint64_t)ts.tv_nsec / 1000000u;
}

void xgrid2_event_emit(uint32_t type, uint32_t level, uint32_t code,
                       const char *subsystem, int32_t value,
                       const char *message)
{
    pthread_mutex_lock(&g_event_lock);
    const uint32_t sequence = g_event_sequence + 1u;
    if (sequence == 0) {
        /* (sequence zero is reserved for "start of ring") */
        g_event_sequence = 1u;
    }
    g_event_sequence = sequence;
    XGridEvent *event = &g_events[sequence % XGRID2_EVENT_RING];
    memset(event, 0, sizeof(*event));
    event->version = XGRID_EVENT_VERSION;
    event->type = type;
    event->level = level;
    event->code = code;
    event->sequence = sequence;
    event->timestamp_ms = now_ms();
    event->value = value;
    snprintf(event->subsystem, sizeof(event->subsystem), "%s",
             subsystem != NULL ? subsystem : "core");
    snprintf(event->message, sizeof(event->message), "%s",
             message != NULL ? message : "");
    pthread_mutex_unlock(&g_event_lock);
}

void xgrid2_event_log(uint32_t level, const char *subsystem,
                      const char *format, ...)
{
    char message[XGRID_EVENT_MESSAGE_MAX];
    if (format != NULL) {
        va_list args;
        va_start(args, format);
        vsnprintf(message, sizeof(message), format, args);
        va_end(args);
    } else {
        message[0] = '\0';
    }
    xgrid2_event_emit(XGRID_EVENT_LOG, level, XGRID_EVENT_CODE_NONE,
                      subsystem, 0, message);
}

uint32_t xgrid2_event_sequence(void)
{
    pthread_mutex_lock(&g_event_lock);
    const uint32_t sequence = g_event_sequence;
    pthread_mutex_unlock(&g_event_lock);
    return sequence;
}

typedef struct JsonBuf {
    char *p;
    size_t len, cap;
    bool failed;
} JsonBuf;

static bool json_reserve(JsonBuf *b, size_t extra)
{
    if (b->failed) {
        return false;
    }
    if (b->len + extra + 1u <= b->cap) {
        return true;
    }
    size_t next = b->cap ? b->cap : 1024u;
    while (next < b->len + extra + 1u) {
        next *= 2u;
    }
    char *grown = realloc(b->p, next);
    if (grown == NULL) {
        b->failed = true;
        return false;
    }
    b->p = grown;
    b->cap = next;
    return true;
}

static void json_append(JsonBuf *b, const char *text, size_t n)
{
    if (!json_reserve(b, n)) {
        return;
    }
    memcpy(b->p + b->len, text, n);
    b->len += n;
    b->p[b->len] = '\0';
}

static void json_puts(JsonBuf *b, const char *text)
{
    json_append(b, text, strlen(text));
}

static void json_append_string(JsonBuf *b, const char *text)
{
    json_append(b, "\"", 1);
    const unsigned char *p = (const unsigned char *)(text != NULL ? text : "");
    for (; *p != '\0'; p++) {
        char esc[8];
        switch (*p) {
        case '"':
            json_append(b, "\\\"", 2);
            break;
        case '\\':
            json_append(b, "\\\\", 2);
            break;
        case '\b':
            json_append(b, "\\b", 2);
            break;
        case '\f':
            json_append(b, "\\f", 2);
            break;
        case '\n':
            json_append(b, "\\n", 2);
            break;
        case '\r':
            json_append(b, "\\r", 2);
            break;
        case '\t':
            json_append(b, "\\t", 2);
            break;
        default:
            if (*p < 0x20) {
                snprintf(esc, sizeof(esc), "\\u%04x", (unsigned)*p);
                json_puts(b, esc);
            } else {
                json_append(b, (const char *)p, 1);
            }
            break;
        }
    }
    json_append(b, "\"", 1);
}

static char *build_json(uint32_t first, uint32_t last)
{
    const uint32_t count = last >= first ? last - first + 1u : 0u;
    XGridEvent *copy = count ? calloc(count, sizeof(*copy)) : NULL;
    if (count && copy == NULL) {
        return NULL;
    }

    pthread_mutex_lock(&g_event_lock);
    for (uint32_t i = 0; i < count; i++) {
        const uint32_t seq = first + i;
        const XGridEvent *e = &g_events[seq % XGRID2_EVENT_RING];
        if (e->sequence == seq) {
            copy[i] = *e;
        }
    }
    pthread_mutex_unlock(&g_event_lock);

    JsonBuf out = {0};
    json_append(&out, "[", 1);
    bool first_item = true;
    for (uint32_t i = 0; i < count; i++) {
        if (copy[i].sequence == 0) {
            continue;
        }
        if (!first_item) {
            json_append(&out, ",", 1);
        }
        first_item = false;
        char head[192];
        snprintf(head, sizeof(head),
                 "{\"version\":%u,\"type\":%u,\"level\":%u,\"sequence\":%u,"
                 "\"timestampMs\":%llu,\"value\":%d,\"code\":%u,\"subsystem\":",
                 copy[i].version, copy[i].type, copy[i].level,
                 copy[i].sequence, (unsigned long long)copy[i].timestamp_ms,
                 (int)copy[i].value, copy[i].code);
        json_puts(&out, head);
        json_append_string(&out, copy[i].subsystem);
        json_puts(&out, ",\"message\":");
        json_append_string(&out, copy[i].message);
        json_puts(&out, "}");
    }
    json_append(&out, "]", 1);
    free(copy);

    if (out.failed) {
        free(out.p);
        return NULL;
    }
    return out.p;
}

char *xgrid2_events_to_json(uint32_t after, size_t *length)
{
    pthread_mutex_lock(&g_event_lock);
    const uint32_t current = g_event_sequence;
    uint32_t start = after + 1u;
    if (start == 0) {
        start = 1;
    }
    if (current >= XGRID2_EVENT_RING) {
        const uint32_t oldest = current - XGRID2_EVENT_RING + 1u;
        if (start < oldest) {
            start = oldest;
        }
    }
    if (current == 0 || start == 0 || start > current) {
        pthread_mutex_unlock(&g_event_lock);
        char *empty = strdup("[]");
        if (length != NULL && empty != NULL) {
            *length = 2;
        }
        return empty;
    }
    const uint32_t end = current;
    pthread_mutex_unlock(&g_event_lock);

    char *json = build_json(start, end);
    if (length != NULL && json != NULL) {
        *length = strlen(json);
    }
    return json;
}

char *xgrid2_events_recent_json(uint32_t limit, size_t *length)
{
    if (limit == 0) {
        char *empty = strdup("[]");
        if (length != NULL && empty != NULL) {
            *length = 2;
        }
        return empty;
    }
    pthread_mutex_lock(&g_event_lock);
    const uint32_t current = g_event_sequence;
    uint32_t first = current >= limit ? current - limit + 1u : 1u;
    if (current >= XGRID2_EVENT_RING) {
        const uint32_t oldest = current - XGRID2_EVENT_RING + 1u;
        if (first < oldest) {
            first = oldest;
        }
    }
    pthread_mutex_unlock(&g_event_lock);

    char *json = current == 0 ? strdup("[]") : build_json(first, current);
    if (length != NULL && json != NULL) {
        *length = strlen(json);
    }
    return json;
}
