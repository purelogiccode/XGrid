/*
 * XGrid control-line parser.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Turns one shell request line into a command id, its arguments and its
 * response shape. The parser is independent of the socket transport and of the
 * command registry: it only validates the line, so it can be unit tested and
 * fuzzed on its own. The result is owned by the caller and released with
 * xgrid_control_request_clear().
 */

#ifndef XGRID_CONTROL_PARSE_H
#define XGRID_CONTROL_PARSE_H

#include <stdbool.h>
#include <stdint.h>

#include "../protocol/xgrid-protocol.h"

/** Response shape a parsed command writes. */
typedef enum XGridControlResultKind {
    /** "OK" when the dispatcher status is zero, otherwise "ERR <status>". */
    XGRID_CONTROL_RESULT_PLAIN = 0,
    /** "OK <value>" for a query. */
    XGRID_CONTROL_RESULT_INT,
    /** "OK <base64 text>" for a string query. */
    XGRID_CONTROL_RESULT_STRING,
    /** "OK <base64 data>" for a binary query. */
    XGRID_CONTROL_RESULT_DATA,
} XGridControlResultKind;

/** One validated control request. */
typedef struct XGridControlRequest {
    /** XGRID_CMD_* id to dispatch. */
    uint32_t id;
    /** Number of valid entries in @c args, at most XGRID_COMMAND_MAX_ARGS. */
    uint32_t argc;
    /** Command arguments. */
    int32_t args[XGRID_COMMAND_MAX_ARGS];
    /** Owned text payload, or NULL. Decoded paths and names are UTF-8. */
    char *text;
    /** Response shape. */
    XGridControlResultKind result;
    /** The line was QUIT: reply OK and close the connection. */
    bool quit;
} XGridControlRequest;

/**
 * Parses one LF-stripped control line.
 *
 * Leading and trailing ASCII whitespace is ignored. On success the request is
 * filled, including an owned @c text for commands that carry one.
 *
 * @return 0 on success, -1 on a malformed or unknown line.
 */
int xgrid_control_parse_line(const char *line, XGridControlRequest *request);

/** Releases the owned payload of @p request and zeroes it. */
void xgrid_control_request_clear(XGridControlRequest *request);

#endif /* XGRID_CONTROL_PARSE_H */
