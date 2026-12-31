/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - optional HTTP
 * control transport beside the shell's loopback line channel.
 *
 * Mirrors core/xgrid-core/control/xgrid-http: one request per connection on a
 * loopback listener, token-authenticated, with the port written to
 * "<port_file>.http". Every request runs through the host's line-protocol
 * dispatcher so both transports share one command path.
 */
#ifndef XGRID2_HTTP_H
#define XGRID2_HTTP_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Executes one line-protocol command for the HTTP transport.
 *
 * @param line   One command line without a trailing newline.
 * @param opaque Caller state passed to xgrid2_http_start().
 * @return A malloc'd response line ("OK ...\n" or "ERR ...\n"), or NULL.
 */
typedef char *(*Xgrid2HttpExecuteLine)(const char *line, void *opaque);

/**
 * Starts the optional HTTP listener beside the line control channel.
 *
 * @param port_file Line-channel port file; the HTTP port is written to
 *                  "<port_file>.http".
 * @param token     Shared token from the line channel.
 * @param execute   Line-protocol dispatcher used for /command, /stats,
 *                  /config and /events.
 * @param opaque    Caller state passed to execute.
 * @return True when the listener and its thread are running.
 */
bool xgrid2_http_start(const char *port_file, const char *token,
                       Xgrid2HttpExecuteLine execute, void *opaque);

/** Stops the HTTP listener, joins its thread and removes its port file. */
void xgrid2_http_stop(void);

/**
 * Builds the JSON envelope for one line-channel response.
 *
 * @param response A line-protocol response ("OK ...\n" or "ERR ...\n").
 * @return A malloc'd JSON string, or NULL on allocation failure.
 */
char *xgrid2_http_response_envelope(const char *response);

/**
 * Extracts a raw JSON document from a line response whose base64 payload is a
 * JSON array or object. Used by the /events, /stats and /config routes.
 *
 * @param response   A line-protocol response.
 * @param length_out Optional decoded length.
 * @return A malloc'd string, or NULL when the response is not JSON.
 */
char *xgrid2_http_response_json(const char *response, size_t *length_out);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_HTTP_H */
