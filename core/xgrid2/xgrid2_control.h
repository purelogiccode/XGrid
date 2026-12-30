/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - XGrid control
 * channel line parser and response encoder.
 *
 * The wire protocol mirrors core/xgrid-core/control: one LF-terminated
 * command per line, base64 for text/binary result payloads, and the same
 * XGridCommandId values. This module is independent of sockets and SDL so it
 * can be unit tested on its own.
 */
#ifndef XGRID2_CONTROL_H
#define XGRID2_CONTROL_H

#include <stddef.h>
#include <stdint.h>

#include "xgrid-core/protocol/xgrid-protocol.h"

#ifdef __cplusplus
extern "C" {
#endif

/** Result encoding selected by the parsed command. */
typedef enum Xgrid2ControlResultKind {
    XGRID2_RESULT_PLAIN = 0,
    XGRID2_RESULT_INT = 1,
    XGRID2_RESULT_STRING = 2,
    XGRID2_RESULT_DATA = 3,
} Xgrid2ControlResultKind;

/** One parsed control request. `text` and `data` are owned by the request. */
typedef struct Xgrid2ControlRequest {
    uint32_t id;
    uint32_t argc;
    int32_t args[XGRID_COMMAND_MAX_ARGS];
    char *text;
    unsigned char *data;
    size_t data_length;
    Xgrid2ControlResultKind result;
    int quit_connection;
} Xgrid2ControlRequest;

/** One command result before wire encoding. Pointers are borrowed. */
typedef struct Xgrid2ControlResponse {
    int32_t status;
    int32_t value;
    const void *data;
    size_t size;
    const char *text;
} Xgrid2ControlResponse;

/** Parses one command line. Returns 0 on success, -1 for an invalid line. */
int xgrid2_control_parse_line(const char *line,
                              Xgrid2ControlRequest *request);

/** Releases the request's decoded text. */
void xgrid2_control_request_clear(Xgrid2ControlRequest *request);

/**
 * Formats one response line (including the trailing LF) as a malloc buffer.
 * Returns 0 on success, -1 on allocation failure.
 */
int xgrid2_control_format_response(const Xgrid2ControlRequest *request,
                                   const Xgrid2ControlResponse *response,
                                   char **line_out);

/** Base64 helpers shared with tests and the screenshot/event results. */
char *xgrid2_base64_encode(const void *data, size_t length);
unsigned char *xgrid2_base64_decode(const char *text, size_t *length_out);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_CONTROL_H */
