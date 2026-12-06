/*
 * XGrid separate-process control channel.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The standalone core opens a loopback TCP listener when the shell provides a
 * port file and token. The shell drives pause/step, snapshots,
 * disc changes and the other commands over a small line protocol. No picture
 * or guest memory travels over the channel.
 */

#ifndef XGRID_CONTROL_H
#define XGRID_CONTROL_H

#include <stdbool.h>

/**
 * Starts the control listener.
 *
 * @param port_file File that receives the bound loopback port.
 * @param token     Shared token the client sends in its first line.
 * @return True when the listener and its thread are running.
 */
bool xgrid_control_start(const char *port_file, const char *token);

/**
 * Starts the control listener with a reduced command table.
 *
 * @param port_file  File that receives the bound loopback port.
 * @param token      Shared token the client sends in its first line.
 * @param media_only True to register only MEDIA PROBE and MEDIA BROWSE; used
 *                   by the machine-less media service.
 * @return True when the listener and its thread are running.
 */
bool xgrid_control_start_ex(const char *port_file, const char *token,
                            bool media_only);

/** Stops the listener and joins its thread, releasing the port file. */
void xgrid_control_stop(void);

/**
 * Executes one line-protocol command and captures its response line.
 *
 * The HTTP transport uses this so both transports share the same command
 * decoding. The caller owns the returned string.
 *
 * @return The response line, or NULL before the listener has a registry.
 */
char *xgrid_control_execute_line(const char *line);

#endif /* XGRID_CONTROL_H */
