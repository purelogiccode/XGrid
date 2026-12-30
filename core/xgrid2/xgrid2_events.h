/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - structured core
 * event ring for the shell's EVENTS and DIAGNOSTICS commands.
 */
#ifndef XGRID2_EVENTS_H
#define XGRID2_EVENTS_H

#include <stddef.h>
#include <stdint.h>

#include "xgrid-core/events/xgrid-events.h"

#ifdef __cplusplus
extern "C" {
#endif

/** Emits one coded event into the host ring. Safe from any core thread. */
void xgrid2_event_emit(uint32_t type, uint32_t level, uint32_t code,
                       const char *subsystem, int32_t value,
                       const char *message);

/** Emits a formatted log event into the host ring. */
void xgrid2_event_log(uint32_t level, const char *subsystem,
                      const char *format, ...);

/** Returns a malloc'd JSON array of events newer than `after`. */
char *xgrid2_events_to_json(uint32_t after, size_t *length);

/** Returns a malloc'd JSON array of the newest `limit` events. */
char *xgrid2_events_recent_json(uint32_t limit, size_t *length);

/** Returns the most recent event sequence number. */
uint32_t xgrid2_event_sequence(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_EVENTS_H */
