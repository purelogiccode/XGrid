/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - loopback line
 * control server beside the shell's process.
 *
 * One authenticated connection at a time; each LF-terminated line is passed
 * to the host's command dispatcher and its response line is written back.
 * The listener writes its port to the port file before returning from start,
 * so callers wait with a file check rather than a readiness race.
 */
#ifndef XGRID2_SERVER_H
#define XGRID2_SERVER_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Executes one line-protocol command for the line server.
 *
 * @param line             One command line without its line ending.
 * @param close_connection Set true when the connection must close after the
 *                         response (QUIT).
 * @param opaque           Caller state passed to xgrid2_server_start().
 * @return A malloc'd response line ("OK ...\n" or "ERR ...\n"), or NULL when
 *         no response should be written.
 */
typedef char *(*Xgrid2ServerExecuteLine)(const char *line,
                                         bool *close_connection,
                                         void *opaque);

/**
 * Starts the loopback line-protocol listener.
 *
 * @param port_file File to receive the bound loopback TCP port.
 * @param token     Shared token required by the HELLO handshake.
 * @param execute   Dispatcher used for commands after HELLO.
 * @param opaque    Caller state passed to execute.
 * @return True when the listener is bound, the port file is written and its
 *         thread is running.
 */
bool xgrid2_server_start(const char *port_file, const char *token,
                         Xgrid2ServerExecuteLine execute, void *opaque);

/** Stops the listener, closes its client and removes its port file. */
void xgrid2_server_stop(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_SERVER_H */
