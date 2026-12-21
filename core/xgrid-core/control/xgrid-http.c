/*
 * XGrid optional HTTP transport.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One request per connection on a loopback listener. The body of POST
 * /command is the same text line the shell sends over the line channel, so the
 * two transports share xgrid_control_execute_line() and the command registry.
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"
#include "qemu/thread.h"

#include <glib/gstdio.h>

#include <errno.h>
#include <stdio.h>
#include <string.h>

#include "../events/xgrid-events.h"
#include "xgrid-control.h"
#include "xgrid-http.h"

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#include <io.h>
typedef int http_socket_t;
typedef int http_socklen_t;
#define HTTP_INVALID_SOCKET (-1)
#define http_close close
#define http_select_nfds(fd) 0
#define http_native_socket(fd) ((SOCKET)_get_osfhandle(fd))
#define http_select_error() WSAGetLastError()
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <unistd.h>
typedef int http_socket_t;
typedef socklen_t http_socklen_t;
#define HTTP_INVALID_SOCKET (-1)
#define http_close close
#define http_select_nfds(fd) ((int)(fd) + 1)
#define http_native_socket(fd) (fd)
#define http_select_error() errno
#endif

#define XGRID_HTTP_REQUEST_MAX 16384u
#define XGRID_HTTP_BODY_MAX 8192u
#define XGRID_HTTP_TOKEN_MAX 128u
#define XGRID_HTTP_TARGET_MAX 512u
#define XGRID_HTTP_READ_TIMEOUT_SECONDS 5

typedef struct HttpRequest {
    char method[8];
    char target[XGRID_HTTP_TARGET_MAX];
    char token[XGRID_HTTP_TOKEN_MAX];
    const char *body;
    size_t body_length;
} HttpRequest;

static http_socket_t g_listen_fd = HTTP_INVALID_SOCKET;
static QemuThread g_thread;
static bool g_started;
static bool g_thread_started;
static int g_stop;
#ifdef _WIN32
static bool g_wsa_started;
#endif
static char *g_port_file;
static char g_token[XGRID_HTTP_TOKEN_MAX];

static int http_send_bytes(http_socket_t fd, const void *data, size_t length)
{
    const char *bytes = data;
    size_t sent = 0;

    while (sent < length) {
        int result = send(fd, bytes + sent, (int)(length - sent), 0);
        if (result <= 0) {
            return -1;
        }
        sent += (size_t)result;
    }
    return 0;
}

static bool http_json_append_string(GString *out, const char *text,
                                    size_t length)
{
    g_string_append_c(out, '"');
    for (size_t i = 0; i < length; i++) {
        unsigned char c = (unsigned char)text[i];

        switch (c) {
        case '"':
            g_string_append(out, "\\\"");
            break;
        case '\\':
            g_string_append(out, "\\\\");
            break;
        case '\b':
            g_string_append(out, "\\b");
            break;
        case '\f':
            g_string_append(out, "\\f");
            break;
        case '\n':
            g_string_append(out, "\\n");
            break;
        case '\r':
            g_string_append(out, "\\r");
            break;
        case '\t':
            g_string_append(out, "\\t");
            break;
        default:
            if (c < 0x20) {
                g_string_append_printf(out, "\\u%04x", c);
            } else {
                g_string_append_c(out, (char)c);
            }
            break;
        }
    }
    g_string_append_c(out, '"');
    return true;
}

static char *http_command_response_json(const char *response)
{
    GString *json = g_string_new(NULL);
    const char *payload;
    char *end = NULL;
    long value;

    if (response == NULL) {
        return g_strdup("{\"ok\":false,\"error\":\"no response\"}");
    }

    if (g_str_has_prefix(response, "ERR ")) {
        value = strtol(response + 4, &end, 10);
        if (end != response + 4 && (*end == '\0' || *end == '\n')) {
            g_string_append_printf(json, "{\"ok\":false,\"status\":%ld}",
                                   value);
        } else {
            g_string_append(json, "{\"ok\":false}");
        }
        return g_string_free(json, FALSE);
    }

    if (strcmp(response, "OK") == 0 || strcmp(response, "OK\n") == 0) {
        return g_strdup("{\"ok\":true}");
    }

    if (!g_str_has_prefix(response, "OK ")) {
        g_string_append(json, "{\"ok\":false,\"error\":\"unexpected response\"}");
        return g_string_free(json, FALSE);
    }

    payload = response + 3;
    value = strtol(payload, &end, 10);
    if (end != payload && (*end == '\0' || *end == '\n')) {
        g_string_append_printf(json, "{\"ok\":true,\"value\":%ld}", value);
        return g_string_free(json, FALSE);
    }

    {
        char *encoded = g_strdup(payload);
        gsize decoded_length = 0;
        guchar *decoded;

        g_strchomp(encoded);
        decoded = g_base64_decode(encoded, &decoded_length);

        if (decoded != NULL && decoded_length > 0) {
            if (g_utf8_validate((const char *)decoded, decoded_length, NULL)) {
                char *text = g_strndup((const char *)decoded, decoded_length);
                const char *trimmed = text;
                size_t trimmed_length = strlen(text);

                while (trimmed_length > 0 &&
                       g_ascii_isspace(trimmed[trimmed_length - 1])) {
                    trimmed_length--;
                }
                if ((trimmed[0] == '{' || trimmed[0] == '[') &&
                    trimmed_length > 1 &&
                    (trimmed[trimmed_length - 1] == '}' ||
                     trimmed[trimmed_length - 1] == ']')) {
                    g_string_append(json, "{\"ok\":true,\"json\":");
                    g_string_append_len(json, trimmed, trimmed_length);
                    g_string_append_c(json, '}');
                } else {
                    g_string_append(json, "{\"ok\":true,\"text\":");
                    http_json_append_string(json, trimmed, trimmed_length);
                    g_string_append_c(json, '}');
                }
                g_free(text);
            } else {
                g_string_append(json, "{\"ok\":true,\"data\":\"");
                g_string_append(json, encoded);
                g_string_append(json, "\"}");
            }
            g_free(decoded);
        } else {
            g_free(decoded);
            g_string_append(json, "{\"ok\":true,\"text\":");
            http_json_append_string(json, encoded, strlen(encoded));
            g_string_append_c(json, '}');
        }
        g_free(encoded);
    }

    return g_string_free(json, FALSE);
}

static int http_send_response(http_socket_t fd, int status, const char *reason,
                              const char *content_type, const char *body,
                              size_t length)
{
    char header[512];
    int header_length = g_snprintf(
        header, sizeof(header),
        "HTTP/1.1 %d %s\r\n"
        "Content-Type: %s\r\n"
        "Content-Length: %u\r\n"
        "Connection: close\r\n"
        "%s"
        "\r\n",
        status, reason, content_type, (unsigned)length,
        status == 401 ? "WWW-Authenticate: Bearer\r\n" : "");

    if (header_length < 0 || (size_t)header_length >= sizeof(header)) {
        return -1;
    }
    if (http_send_bytes(fd, header, (size_t)header_length) != 0) {
        return -1;
    }
    if (length > 0 && http_send_bytes(fd, body, length) != 0) {
        return -1;
    }
    return 0;
}

static int http_send_json(http_socket_t fd, int status, const char *json)
{
    return http_send_response(fd, status, status == 200 ? "OK" : "Error",
                              "application/json", json, strlen(json));
}

static int http_send_error(http_socket_t fd, int status, const char *message)
{
    GString *json = g_string_new("{\"ok\":false,\"error\":");
    int result;

    http_json_append_string(json, message, strlen(message));
    g_string_append_c(json, '}');
    result = http_send_json(fd, status, json->str);
    g_string_free(json, TRUE);
    return result;
}

static char *http_header_value(const char *headers, size_t length,
                               const char *name)
{
    size_t pos = 0;

    while (pos < length) {
        size_t end = pos;
        size_t line_length;
        char *value = NULL;
        const char *colon;
        size_t name_end;

        while (end + 1 < length && !(headers[end] == '\r' &&
                                     headers[end + 1] == '\n')) {
            end++;
        }
        line_length = end - pos;
        if (line_length > 0) {
            colon = memchr(headers + pos, ':', line_length);
            if (colon != NULL) {
                name_end = (size_t)(colon - (headers + pos));
                while (name_end > 0 &&
                       g_ascii_isspace(headers[pos + name_end - 1])) {
                    name_end--;
                }
                if (name_end == strlen(name) &&
                    g_ascii_strncasecmp(headers + pos, name, name_end) == 0) {
                    size_t value_start = (size_t)(colon - headers) + 1;
                    while (value_start < pos + line_length &&
                           g_ascii_isspace(headers[value_start])) {
                        value_start++;
                    }
                    value = g_strndup(headers + value_start,
                                      pos + line_length - value_start);
                    g_strstrip(value);
                    return value;
                }
            }
        }
        pos = end + 2;
    }
    return NULL;
}

static int http_read_request(http_socket_t fd, char *buffer, size_t capacity,
                             size_t *length_out, const char **body_out,
                             size_t *body_length_out)
{
    size_t used = 0;
    const char *header_end = NULL;
    size_t header_length = 0;
    size_t content_length = 0;
    gint64 deadline =
        g_get_monotonic_time() + XGRID_HTTP_READ_TIMEOUT_SECONDS * G_USEC_PER_SEC;

    while (used + 1 < capacity) {
        fd_set read_fds;
        struct timeval timeout;
        int ready;
        int received;
        char *end;
        gint64 remaining;

        if (qatomic_read(&g_stop)) {
            return -1;
        }

        remaining = deadline - g_get_monotonic_time();
        if (remaining <= 0) {
            return -1;
        }

        FD_ZERO(&read_fds);
        FD_SET(http_native_socket(fd), &read_fds);
        remaining = MIN(remaining, 250 * G_USEC_PER_SEC / 1000);
        timeout.tv_sec = (long)(remaining / G_USEC_PER_SEC);
        timeout.tv_usec = (long)(remaining % G_USEC_PER_SEC);
        ready = select(http_select_nfds(fd), &read_fds, NULL, NULL, &timeout);
        if (ready < 0) {
#ifdef _WIN32
            if (http_select_error() == WSAEINTR) {
                continue;
            }
#else
            if (http_select_error() == EINTR) {
                continue;
            }
#endif
            return -1;
        }
        if (ready == 0) {
            continue;
        }

        received = recv(fd, buffer + used, (int)(capacity - 1 - used), 0);
        if (received <= 0) {
            return -1;
        }
        used += (size_t)received;
        buffer[used] = '\0';

        if (header_end == NULL) {
            end = strstr(buffer, "\r\n\r\n");
            if (end != NULL) {
                header_end = end + 4;
                header_length = (size_t)(header_end - buffer);
                {
                    char *value = http_header_value(buffer, header_length,
                                                    "Content-Length");
                    if (value != NULL) {
                        char *parse_end = NULL;
                        unsigned long long parsed =
                            g_ascii_strtoull(value, &parse_end, 10);
                        if (parse_end == value || *parse_end != '\0' ||
                            parsed > XGRID_HTTP_BODY_MAX) {
                            g_free(value);
                            return -1;
                        }
                        content_length = (size_t)parsed;
                        g_free(value);
                    }
                }
            }
        }

        if (header_end != NULL && used >= header_length + content_length) {
            *length_out = used;
            *body_out = buffer + header_length;
            *body_length_out = content_length;
            return 0;
        }
    }

    return -1;
}

static bool http_authorized(const HttpRequest *request)
{
    const char *value = request->token;

    if (value == NULL || value[0] == '\0') {
        return false;
    }
    if (g_ascii_strncasecmp(value, "Bearer ", 7) == 0) {
        value += 7;
    }
    return strcmp(value, g_token) == 0;
}

static int http_execute_and_send(http_socket_t fd, const char *line,
                                 bool raw_json)
{
    char *response = xgrid_control_execute_line(line);
    char *json;
    int result;

    if (response == NULL) {
        return http_send_error(fd, 500, "command dispatcher is unavailable");
    }

    if (raw_json && g_str_has_prefix(response, "OK ")) {
        char *encoded = g_strdup(response + 3);
        gsize decoded_length = 0;
        guchar *decoded;

        g_strchomp(encoded);
        decoded = g_base64_decode(encoded, &decoded_length);
        g_free(encoded);

        if (decoded != NULL && decoded_length > 1 &&
            g_utf8_validate((const char *)decoded, decoded_length, NULL) &&
            (decoded[0] == '[' || decoded[0] == '{')) {
            result = http_send_response(fd, 200, "OK", "application/json",
                                        (const char *)decoded, decoded_length);
            g_free(decoded);
            g_free(response);
            return result;
        }
        g_free(decoded);
    }

    json = http_command_response_json(response);
    result = http_send_json(fd, 200, json);
    g_free(json);
    g_free(response);
    return result;
}

static void http_connection(http_socket_t fd)
{
    char buffer[XGRID_HTTP_REQUEST_MAX];
    size_t length = 0;
    const char *body = NULL;
    size_t body_length = 0;
    HttpRequest request;
    char *line;
    char *method;
    char *target;
    char *version;
    char *authorization;
    char *xgrid_token;

    memset(&request, 0, sizeof(request));

    if (http_read_request(fd, buffer, sizeof(buffer), &length, &body,
                          &body_length) != 0) {
        if (!qatomic_read(&g_stop)) {
            (void)http_send_error(fd, 400, "malformed HTTP request");
        }
        return;
    }

    line = g_strndup(buffer, strcspn(buffer, "\r\n"));
    {
        char **parts = g_strsplit(line, " ", 3);
        if (g_strv_length(parts) != 3) {
            g_strfreev(parts);
            g_free(line);
            (void)http_send_error(fd, 400, "malformed request line");
            return;
        }
        method = g_strdup(parts[0]);
        target = g_strdup(parts[1]);
        version = g_strdup(parts[2]);
        g_strfreev(parts);
    }
    g_free(line);

    if (strcmp(version, "HTTP/1.1") != 0 && strcmp(version, "HTTP/1.0") != 0) {
        (void)http_send_error(fd, 400, "unsupported HTTP version");
        goto out;
    }

    if (strlen(target) >= sizeof(request.target) ||
        strlen(method) >= sizeof(request.method)) {
        (void)http_send_error(fd, 414, "request target is too long");
        goto out;
    }

    g_strlcpy(request.method, method, sizeof(request.method));
    g_strlcpy(request.target, target, sizeof(request.target));
    request.body = body;
    request.body_length = body_length;

    authorization = http_header_value(buffer, (size_t)(body - buffer),
                                      "Authorization");
    xgrid_token = http_header_value(buffer, (size_t)(body - buffer),
                                    "X-XGrid-Token");
    if (authorization != NULL) {
        g_strlcpy(request.token, authorization, sizeof(request.token));
    } else if (xgrid_token != NULL) {
        g_strlcpy(request.token, xgrid_token, sizeof(request.token));
    }
    g_free(authorization);
    g_free(xgrid_token);

    if (!http_authorized(&request)) {
        (void)http_send_error(fd, 401, "missing or invalid token");
        goto out;
    }

    if (strcmp(request.method, "GET") == 0 &&
        strcmp(request.target, "/health") == 0) {
        (void)http_send_json(fd, 200, "{\"ok\":true}");
        goto out;
    }

    if (strcmp(request.method, "GET") == 0 &&
        strcmp(request.target, "/stats") == 0) {
        (void)http_execute_and_send(fd, "STATS", true);
        goto out;
    }

    if (strcmp(request.method, "GET") == 0 &&
        strcmp(request.target, "/config") == 0) {
        (void)http_execute_and_send(fd, "CONFIG", true);
        goto out;
    }

    if (strcmp(request.method, "GET") == 0 &&
        g_str_has_prefix(request.target, "/events")) {
        const char *query = strchr(request.target, '?');
        unsigned long long after = 0;

        if (query != NULL && g_str_has_prefix(query + 1, "after=")) {
            char *end = NULL;
            after = g_ascii_strtoull(query + 7, &end, 10);
            if (end == query + 7 || *end != '\0') {
                (void)http_send_error(fd, 400, "invalid after value");
                goto out;
            }
        }

        {
            char *command = g_strdup_printf("EVENTS %llu", after);
            (void)http_execute_and_send(fd, command, true);
            g_free(command);
        }
        goto out;
    }

    if (strcmp(request.method, "POST") == 0 &&
        strcmp(request.target, "/command") == 0) {
        char *command;

        if (body_length == 0) {
            (void)http_send_error(fd, 400, "empty command body");
            goto out;
        }
        command = g_strndup(body, body_length);
        g_strstrip(command);
        if (command[0] == '\0') {
            g_free(command);
            (void)http_send_error(fd, 400, "empty command body");
            goto out;
        }
        (void)http_execute_and_send(fd, command, false);
        g_free(command);
        goto out;
    }

    (void)http_send_error(fd, 404, "not found");

out:
    g_free(method);
    g_free(target);
    g_free(version);
}

static void *http_thread(void *opaque)
{
    http_socket_t listener = (http_socket_t)(uintptr_t)opaque;

    while (!qatomic_read(&g_stop)) {
        fd_set read_fds;
        struct timeval timeout;
        int ready;

        FD_ZERO(&read_fds);
        FD_SET(http_native_socket(listener), &read_fds);
        timeout.tv_sec = 1;
        timeout.tv_usec = 0;
        ready = select(http_select_nfds(listener), &read_fds, NULL, NULL,
                       &timeout);
        if (ready <= 0) {
            if (qatomic_read(&g_stop)) {
                break;
            }
            if (ready < 0) {
                int error = http_select_error();
#ifdef _WIN32
                if (error == WSAEINTR) {
                    continue;
                }
#else
                if (error == EINTR) {
                    continue;
                }
#endif
                break;
            }
            continue;
        }

        {
            http_socket_t fd = accept(listener, NULL, NULL);

            if (fd == HTTP_INVALID_SOCKET) {
                if (qatomic_read(&g_stop)) {
                    break;
                }
                continue;
            }
            http_connection(fd);
            http_close(fd);
        }
    }

    return NULL;
}

bool xgrid_http_start(const char *port_file, const char *token)
{
    struct sockaddr_in address;
    http_socklen_t address_length = sizeof(address);
    guint16 port;
    char port_text[32];
    int reuse = 1;

    if (g_started) {
        return true;
    }

    if (port_file == NULL || port_file[0] == '\0' || token == NULL ||
        token[0] == '\0' || strlen(token) >= sizeof(g_token)) {
        return false;
    }

#ifdef _WIN32
    {
        WSADATA data;

        if (WSAStartup(MAKEWORD(2, 2), &data) != 0) {
            return false;
        }
        g_wsa_started = true;
    }
#endif

    g_listen_fd = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (g_listen_fd == HTTP_INVALID_SOCKET) {
        goto fail;
    }

    setsockopt(g_listen_fd, SOL_SOCKET, SO_REUSEADDR, (const char *)&reuse,
               sizeof(reuse));

    memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    address.sin_port = 0;

    if (bind(g_listen_fd, (struct sockaddr *)&address, sizeof(address)) != 0 ||
        listen(g_listen_fd, 4) != 0 ||
        getsockname(g_listen_fd, (struct sockaddr *)&address,
                    &address_length) != 0) {
        goto fail;
    }

    port = ntohs(address.sin_port);
    g_port_file = g_strdup_printf("%s.http", port_file);
    g_strlcpy(g_token, token, sizeof(g_token));
    g_snprintf(port_text, sizeof(port_text), "%u\n", (unsigned)port);
    if (!g_file_set_contents(g_port_file, port_text, -1, NULL)) {
        goto fail;
    }

    qatomic_set(&g_stop, false);
    qemu_thread_create(&g_thread, "xgrid-http", http_thread,
                       (void *)(uintptr_t)g_listen_fd, QEMU_THREAD_JOINABLE);
    g_thread_started = true;
    g_started = true;
    return true;

fail:
    if (g_listen_fd != HTTP_INVALID_SOCKET) {
        http_close(g_listen_fd);
        g_listen_fd = HTTP_INVALID_SOCKET;
    }
    g_free(g_port_file);
    g_port_file = NULL;
#ifdef _WIN32
    if (g_wsa_started) {
        WSACleanup();
        g_wsa_started = false;
    }
#endif
    return false;
}

void xgrid_http_stop(void)
{
    if (!g_started) {
        return;
    }

    qatomic_set(&g_stop, true);
    if (g_thread_started) {
        qemu_thread_join(&g_thread);
        g_thread_started = false;
    }
    if (g_listen_fd != HTTP_INVALID_SOCKET) {
        http_close(g_listen_fd);
        g_listen_fd = HTTP_INVALID_SOCKET;
    }

    if (g_port_file != NULL) {
        g_remove(g_port_file);
        g_free(g_port_file);
        g_port_file = NULL;
    }
#ifdef _WIN32
    if (g_wsa_started) {
        WSACleanup();
        g_wsa_started = false;
    }
#endif
    g_started = false;
}
