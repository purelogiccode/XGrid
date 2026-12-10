/*
 * XGrid core diagnostics snapshot.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core service exposes one JSON snapshot for host bug reports: build
 * identity, host and renderer strings, the most recent structured events and
 * the newest crash-report path. The shell adds its own .NET environment
 * details and submits the report; the core never sends anything itself.
 */

#ifndef XGRID_DIAGNOSTICS_H
#define XGRID_DIAGNOSTICS_H

#include <stddef.h>

/**
 * Sets the active renderer name shown by the diagnostics snapshot.
 * Safe from any thread.
 */
void xgrid_diagnostics_set_renderer(const char *renderer);

/**
 * Sets the active graphics backend and device strings shown by the snapshot.
 * Safe from any thread. Missing values become empty strings.
 */
void xgrid_diagnostics_set_graphics(const char *backend, const char *vendor,
                                    const char *device, const char *version);

/**
 * Builds the diagnostics JSON. The caller owns the returned string (g_free),
 * and @p length receives its byte length when not NULL.
 */
char *xgrid_diagnostics_to_json(size_t *length);

#endif /* XGRID_DIAGNOSTICS_H */
