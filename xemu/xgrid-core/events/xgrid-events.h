/*
 * XGrid core events.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One bounded event ring for logs, state changes, renderer notices and effective
 * settings. Hosts either subscribe in-process (a callback on the emitting
 * thread) or poll the ring by sequence number over a transport. The struct is
 * fixed width so it can be serialized without a schema generator.
 */

#ifndef XGRID_EVENTS_H
#define XGRID_EVENTS_H

#include <stdbool.h>
#include <stdint.h>

/** Event layout version. Bump only for a breaking change. */
#define XGRID_EVENT_VERSION 1u

/** Maximum UTF-8 subsystem name, including the terminator. */
#define XGRID_EVENT_SUBSYSTEM_MAX 24u

/** Maximum UTF-8 message, including the terminator. */
#define XGRID_EVENT_MESSAGE_MAX 256u

/** Event categories. */
typedef enum XGridEventType {
    XGRID_EVENT_LOG = 0,
    XGRID_EVENT_STATE = 1,
    XGRID_EVENT_RENDERER = 2,
    XGRID_EVENT_CRASH = 3,
    XGRID_EVENT_CONFIG = 4,
} XGridEventType;

/** Event severity. */
typedef enum XGridEventLevel {
    XGRID_EVENT_INFO = 0,
    XGRID_EVENT_WARNING = 1,
    XGRID_EVENT_ERROR = 2,
} XGridEventLevel;

/**
 * Stable event codes. The numeric values are wire values; add new codes at the
 * end and never renumber an existing one. `value` carries the code-specific
 * integer (the renderer id, the disc status, ...).
 */
typedef enum XGridEventCode {
    XGRID_EVENT_CODE_NONE = 0,
    XGRID_EVENT_CODE_RENDERER_DEVICE_LOST = 1,
    XGRID_EVENT_CODE_RENDERER_FALLBACK = 2,
    XGRID_EVENT_CODE_FIRMWARE_MISSING = 3,
    XGRID_EVENT_CODE_DISC_INVALID = 4,
    XGRID_EVENT_CODE_SNAPSHOT_MISMATCH = 5,
    XGRID_EVENT_CODE_CONTROL_AUTH = 6,
    XGRID_EVENT_CODE_CONFIG_INVALID = 7,
    XGRID_EVENT_CODE_CRASH = 8,
    XGRID_EVENT_CODE_MACHINE_CLAIMED = 9,
    XGRID_EVENT_CODE__COUNT
} XGridEventCode;

/** One event. Fixed width and pointer-free so a transport can copy it. */
typedef struct XGridEvent {
    uint32_t version;
    uint32_t type;
    uint32_t level;
    uint32_t sequence;
    uint64_t timestamp_ms;
    int32_t value;
    uint32_t code;
    char subsystem[XGRID_EVENT_SUBSYSTEM_MAX];
    char message[XGRID_EVENT_MESSAGE_MAX];
} XGridEvent;

/** Called on the emitting thread. Must not block or re-enter the emitter. */
typedef void (*XGridEventCallback)(const XGridEvent *event, void *opaque);

/** Initializes the ring. Idempotent. */
void xgrid_event_init(void);

/**
 * Sets the in-process subscriber. Called after `xgrid_event_init` and before
 * the machine starts; only one subscriber is supported.
 */
void xgrid_event_set_callback(XGridEventCallback callback, void *opaque);

/** Emits one event. Safe to call from any core thread after init. */
void xgrid_event_emit(uint32_t type, uint32_t level, const char *subsystem,
                      int32_t value, const char *message);

/**
 * Emits one event with a stable code. See XGridEventCode.
 */
void xgrid_event_emit_code(uint32_t type, uint32_t level, uint32_t code,
                           const char *subsystem, int32_t value,
                           const char *message);

/**
 * Formats a log line and emits it as a log event. When no in-process
 * subscriber is registered, the same line also goes to stderr as the fallback
 * sink.
 */
void xgrid_event_log(uint32_t level, const char *subsystem,
                     const char *format, ...);

/** Returns true when an in-process subscriber is registered. */
bool xgrid_event_has_callback(void);

/** Returns the most recent sequence number (0 before the first event). */
uint32_t xgrid_event_sequence(void);

/**
 * Copies the event with @p sequence into @p event.
 *
 * @return true when the event is still in the ring.
 */
bool xgrid_event_get(uint32_t sequence, XGridEvent *event);

/**
 * Builds a JSON array of the events after @p after.
 *
 * The caller owns the returned string. An empty selection returns `[]`.
 */
char *xgrid_events_to_json(uint32_t after, size_t *length);

#endif /* XGRID_EVENTS_H */
