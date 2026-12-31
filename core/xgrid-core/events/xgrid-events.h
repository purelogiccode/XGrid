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
#include <stddef.h>
#include <stdint.h>

/* Keep the printf annotation optional for freestanding includes. */
#ifndef XGRID_PRINTF
#ifdef G_GNUC_PRINTF
#define XGRID_PRINTF(format_index, first_arg) \
    G_GNUC_PRINTF(format_index, first_arg)
#else
#define XGRID_PRINTF(format_index, first_arg)
#endif
#endif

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
    XGRID_EVENT_CODE_LIFECYCLE_FAILED = 10,
    XGRID_EVENT_CODE_STATS_TICK = 11,
    /** Esc was pressed in the core's own window; the shell runs its sequence. */
    XGRID_EVENT_CODE_HOST_ESCAPE = 12,
    /** A media worker request reached a new stage (0, 25, 50 or 100). */
    XGRID_EVENT_CODE_MEDIA_PROGRESS = 13,
    /** A media worker request exceeded its timeout. */
    XGRID_EVENT_CODE_MEDIA_TIMEOUT = 14,
    /** The core game window gained (value 1) or lost (value 0) focus. */
    XGRID_EVENT_CODE_HOST_FOCUS = 15,
    /** The core game window was minimized (value 1) or restored (value 0). */
    XGRID_EVENT_CODE_HOST_MINIMIZE = 16,
    /** A shell shortcut was pressed in the game window (value is the action). */
    XGRID_EVENT_CODE_HOST_SHORTCUT = 17,
    /**
     * The guest asked for the disc to be changed: value 1 is an explicit tray
     * eject request and value 0 is a repeated disc read/tray-state probe. The
     * shell uses it to prompt for the next playlist disc when one is running.
     */
    XGRID_EVENT_CODE_DISC_SWAP_REQUEST = 18,
    /**
     * The running program changed in-process (a guest relaunch, a title update
     * or a dashboard launch). value is the running XBE's title id; message
     * names the XBE path.
     */
    XGRID_EVENT_CODE_TITLE_CHANGED = 19,
    /**
     * The Xbox dashboard is running again after a game returned to firmware.
     * value is the dashboard XBE's title id.
     */
    XGRID_EVENT_CODE_DASHBOARD_SHOWN = 20,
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

/** One independent event ring, owned by a core context. */
typedef struct XGridEventRing XGridEventRing;

/** Creates an initialized ring, or NULL on allocation failure. */
XGridEventRing *xgrid_event_ring_create(void);

/** Destroys a ring created by xgrid_event_ring_create(). */
void xgrid_event_ring_destroy(XGridEventRing *ring);

/** Initializes the built-in event ring. Idempotent. */
void xgrid_event_ring_init(XGridEventRing *ring);

/** Selects the ring the compatibility wrappers use. NULL selects the default. */
void xgrid_event_select_ring(XGridEventRing *ring);

/** Sets the in-process subscriber for one ring. */
void xgrid_event_ring_set_callback(XGridEventRing *ring,
                                   XGridEventCallback callback, void *opaque);

/** Emits one coded event into @p ring. */
void xgrid_event_ring_emit(XGridEventRing *ring, uint32_t type, uint32_t level,
                           uint32_t code, const char *subsystem, int32_t value,
                           const char *message);

/** Returns a ring's most recent sequence number. */
uint32_t xgrid_event_ring_sequence(XGridEventRing *ring);

/** Copies one event from @p ring by sequence. */
bool xgrid_event_ring_get(XGridEventRing *ring, uint32_t sequence,
                          XGridEvent *event);

/** Builds a JSON array from @p ring. */
char *xgrid_event_ring_to_json(XGridEventRing *ring, uint32_t after,
                               size_t *length);

/** Returns true when @p ring has an in-process subscriber. */
bool xgrid_event_ring_has_callback(XGridEventRing *ring);

/** Formats and emits one log event into @p ring. */
void xgrid_event_ring_log(XGridEventRing *ring, uint32_t level,
                          const char *subsystem, const char *format, ...)
    XGRID_PRINTF(4, 5);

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
                     const char *format, ...) XGRID_PRINTF(3, 4);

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
