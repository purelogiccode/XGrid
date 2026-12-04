/*
 * XGrid optional HTTP transport.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A second loopback listener exposes the same command registry and event ring
 * as the shell's line protocol. It binds another ephemeral port and writes it
 * to "<port_file>.http"; the token from the line channel is required in an
 * Authorization: Bearer header.
 */

#ifndef XGRID_HTTP_H
#define XGRID_HTTP_H

#include <stdbool.h>

/**
 * Starts the HTTP listener beside the line control channel.
 *
 * @param port_file Line-channel port file; the HTTP port is written to
 *                  "<port_file>.http".
 * @param token     Shared token from the line channel.
 * @return True when the listener and its thread are running.
 */
bool xgrid_http_start(const char *port_file, const char *token);

/** Stops the HTTP listener, joins its thread and removes its port file. */
void xgrid_http_stop(void);

#endif /* XGRID_HTTP_H */
