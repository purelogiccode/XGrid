/*
 * XGrid shared settings event bridge for Core2.
 *
 * The shared core settings resolver emits XGRID_EVENT_CONFIG events through
 * xgrid_event_emit(); Core2 owns its host event ring in xgrid2_events.c and
 * exposes it through EVENTS and DIAGNOSTICS.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#include "xgrid-core/events/xgrid-events.h"
#include "xgrid2_events.h"

void xgrid_event_emit(uint32_t type, uint32_t level, const char *subsystem,
                      int32_t value, const char *message)
{
    xgrid2_event_emit(type, level, XGRID_EVENT_CODE_NONE, subsystem, value,
                      message);
}
