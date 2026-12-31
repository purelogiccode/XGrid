/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - optional HTTP
 * control transport.
 *
 * One request per connection on a loopback listener. The body of POST
 * /command is the same text line the shell sends over the line channel, and
 * every route calls the host's line-protocol dispatcher, so the two transports
 * cannot drift. Mirrors core/xgrid-core/control/xgrid-http.c without GLib so
 * the host unit tests do not need the emulator build.
 */
#include "xgrid2_http.h"

#include "xgrid2_control.h"

#include <ctype.h>
#include <errno.h>
#include <limits.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdatomic.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <io.h>
typedef SOCKET http_socket_t;
typedef int http_socklen_t;
#define HTTP_INVALID_SOCKET INVALID_SOCKET
#define http_close closesocket
#define http_select_nfds(fd) 0
#define http_last_error() WSAGetLastError()
#define HTTP_EINTR WSAEINTR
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
#define http_last_error() errno
#define HTTP_EINTR EINTR
#endif

#define XGRID2_HTTP_REQUEST_MAX 16384u
#define XGRID2_HTTP_BODY_MAX 8192u
#define XGRID2_HTTP_TOKEN_MAX 128u
#define XGRID2_HTTP_TARGET_MAX 512u
#define XGRID2_HTTP_READ_TIMEOUT_SECONDS 5

typedef struct HttpRequest {
    char method[8];
    char target[XGRID2_HTTP_TARGET_MAX];
    char token[XGRID2_HTTP_TOKEN_MAX];
    const char *body;
    size_t body_length;
} HttpRequest;

typedef struct HttpBuffer {
    char *data;
    size_t length;
    size_t capacity;
    bool failed;
} HttpBuffer;

static http_socket_t g_listen_fd = HTTP_INVALID_SOCKET;
static pthread_t g_thread;
static bool g_started;
static bool g_thread_started;
static atomic_int g_stop;
#ifdef _WIN32
static bool g_wsa_started;
#endif
static char *g_port_file;
static char g_token[XGRID2_HTTP_TOKEN_MAX];
static Xgrid2HttpExecuteLine g_execute;
static void *g_execute_opaque;

static uint64_t http_now_us(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000ull +
           (uint64_t)ts.tv_nsec / 1000ull;
}

static bool http_ascii_space(unsigned char c)
{
    return c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '\f' ||
           c == '\r';
}

static int http_ascii_lower(int c)
{
    return c >= 'A' && c <= 'Z' ? c - 'A' + 'a' : c;
}

static bool http_name_equal(const char *text, const char *name, size_t length)
{
    for (size_t i = 0; i < length; i++) {
        if (http_ascii_lower((unsigned char)text[i]) !=
            http_ascii_lower((unsigned char)name[i])) {
            return false;
        }
        if (name[i] == '\0') {
            return false;
        }
    }
    return name[length] == '\0';
}

static void http_buffer_reserve(HttpBuffer *buffer, size_t extra)
{
    if (buffer->failed) {
        return;
    }
    if (buffer->length + extra + 1u <= buffer->capacity) {
        return;
    }
    size_t next = buffer->capacity != 0 ? buffer->capacity : 128u;
    while (next < buffer->length + extra + 1u) {
        next *= 2u;
    }
    char *grown = realloc(buffer->data, next);
    if (grown == NULL) {
        buffer->failed = true;
        return;
    }
    buffer->data = grown;
    buffer->capacity = next;
}

static void http_buffer_append(HttpBuffer *buffer, const char *text,
                               size_t length)
{
    http_buffer_reserve(buffer, length);
    if (buffer->failed) {
        return;
    }
    memcpy(buffer->data + buffer->length, text, length);
    buffer->length += length;
    buffer->data[buffer->length] = '\0';
}

static void http_buffer_puts(HttpBuffer *buffer, const char *text)
{
    http_buffer_append(buffer, text, strlen(text));
}

static void http_buffer_append_char(HttpBuffer *buffer, char c)
{
    http_buffer_append(buffer, &c, 1u);
}

static void http_json_append_string(HttpBuffer *buffer, const char *text,
                                    size_t length)
{
    http_buffer_append_char(buffer, '"');
    for (size_t i = 0; i < length; i++) {
        unsigned char c = (unsigned char)text[i];
        switch (c) {
        case '"':
            http_buffer_puts(buffer, "\\\"");
            break;
        case '\\':
            http_buffer_puts(buffer, "\\\\");
            break;
        case '\b':
            http_buffer_puts(buffer, "\\b");
            break;
        case '\f':
            http_buffer_puts(buffer, "\\f");
            break;
        case '\n':
            http_buffer_puts(buffer, "\\n");
            break;
        case '\r':
            http_buffer_puts(buffer, "\\r");
            break;
        case '\t':
            http_buffer_puts(buffer, "\\t");
            break;
        default:
            if (c < 0x20u) {
                char escaped[8];
                snprintf(escaped, sizeof(escaped), "\\u%04x", (unsigned)c);
                http_buffer_puts(buffer, escaped);
            } else {
                http_buffer_append_char(buffer, (char)c);
            }
            break;
        }
    }
    http_buffer_append_char(buffer, '"');
}

static bool http_utf8_valid(const unsigned char *data, size_t length)
{
    size_t i = 0;
    while (i < length) {
        unsigned char c = data[i];
        if (c < 0x80u) {
            i++;
            continue;
        }
        size_t need;
        uint32_t code_point;
        if (c >= 0xC2u && c <= 0xDFu) {
            need = 1u;
            code_point = c & 0x1Fu;
        } else if (c >= 0xE0u && c <= 0xEFu) {
            need = 2u;
            code_point = c & 0x0Fu;
        } else if (c >= 0xF0u && c <= 0xF4u) {
            need = 3u;
            code_point = c & 0x07u;
        } else {
            return false;
        }
        if (i + need >= length) {
            return false;
        }
        for (size_t k = 1; k <= need; k++) {
            unsigned char next = data[i + k];
            if ((next & 0xC0u) != 0x80u) {
                return false;
            }
            code_point = (code_point << 6) | (next & 0x3Fu);
        }
        if (need == 2u &&
            (code_point < 0x800u ||
             (code_point >= 0xD800u && code_point <= 0xDFFFu))) {
            return false;
        }
        if (need == 3u && (code_point < 0x10000u || code_point > 0x10FFFFu)) {
            return false;
        }
        i += need + 1u;
    }
    return true;
}

static char *http_dup_payload(const char *payload)
{
    char *encoded = strdup(payload);
    if (encoded == NULL) {
        return NULL;
    }
    size_t length = strlen(encoded);
    while (length > 0 && http_ascii_space((unsigned char)encoded[length - 1])) {
        encoded[--length] = '\0';
    }
    return encoded;
}

char *xgrid2_http_response_json(const char *response, size_t *length_out)
{
    if (length_out != NULL) {
        *length_out = 0;
    }
    if (response == NULL || strncmp(response, "OK ", 3) != 0) {
        return NULL;
    }
    char *encoded = http_dup_payload(response + 3);
    if (encoded == NULL) {
        return NULL;
    }
    size_t decoded_length = 0;
    unsigned char *decoded = xgrid2_base64_decode(encoded, &decoded_length);
    free(encoded);
    if (decoded == NULL || decoded_length <= 1u) {
        free(decoded);
        return NULL;
    }
    if (!http_utf8_valid(decoded, decoded_length) ||
        (decoded[0] != '[' && decoded[0] != '{')) {
        free(decoded);
        return NULL;
    }
    char *json = malloc(decoded_length + 1u);
    if (json == NULL) {
        free(decoded);
        return NULL;
    }
    memcpy(json, decoded, decoded_length);
    json[decoded_length] = '\0';
    if (length_out != NULL) {
        *length_out = decoded_length;
    }
    free(decoded);
    return json;
}

char *xgrid2_http_response_envelope(const char *response)
{
    if (response == NULL) {
        return strdup("{\"ok\":false,\"error\":\"no response\"}");
    }
    if (strncmp(response, "ERR ", 4) == 0) {
        char *end = NULL;
        errno = 0;
        long value = strtol(response + 4, &end, 10);
        if (errno == 0 && end != response + 4 &&
            (*end == '\0' || *end == '\n')) {
            char json[64];
            snprintf(json, sizeof(json), "{\"ok\":false,\"status\":%ld}",
                     value);
            return strdup(json);
        }
        return strdup("{\"ok\":false}");
    }
    if (strcmp(response, "OK") == 0 || strcmp(response, "OK\n") == 0) {
        return strdup("{\"ok\":true}");
    }
    if (strncmp(response, "OK ", 3) != 0) {
        return strdup("{\"ok\":false,\"error\":\"unexpected response\"}");
    }

    const char *payload = response + 3;
    char *end = NULL;
    errno = 0;
    long value = strtol(payload, &end, 10);
    if (errno == 0 && end != payload && (*end == '\0' || *end == '\n')) {
        char json[64];
        snprintf(json, sizeof(json), "{\"ok\":true,\"value\":%ld}", value);
        return strdup(json);
    }

    char *encoded = http_dup_payload(payload);
    if (encoded == NULL) {
        return NULL;
    }
    size_t encoded_length = strlen(encoded);
    size_t decoded_length = 0;
    unsigned char *decoded =
        xgrid2_base64_decode(encoded, &decoded_length);
    HttpBuffer out = {0};
    if (decoded != NULL && decoded_length > 0) {
        if (http_utf8_valid(decoded, decoded_length)) {
            size_t text_length = 0;
            while (text_length < decoded_length && decoded[text_length] != 0) {
                text_length++;
            }
            while (text_length > 0 &&
                   http_ascii_space(decoded[text_length - 1])) {
                text_length--;
            }
            if (text_length > 1u &&
                (decoded[0] == '{' || decoded[0] == '[') &&
                (decoded[text_length - 1] == '}' ||
                 decoded[text_length - 1] == ']')) {
                http_buffer_puts(&out, "{\"ok\":true,\"json\":");
                http_buffer_append(&out, (const char *)decoded, text_length);
                http_buffer_append_char(&out, '}');
            } else {
                http_buffer_puts(&out, "{\"ok\":true,\"text\":");
                http_json_append_string(&out, (const char *)decoded,
                                        text_length);
                http_buffer_append_char(&out, '}');
            }
        } else {
            http_buffer_puts(&out, "{\"ok\":true,\"data\":\"");
            http_buffer_append(&out, encoded, encoded_length);
            http_buffer_puts(&out, "\"}");
        }
        free(decoded);
    } else {
        free(decoded);
        http_buffer_puts(&out, "{\"ok\":true,\"text\":");
        http_json_append_string(&out, encoded, encoded_length);
        http_buffer_append_char(&out, '}');
    }
    free(encoded);
    if (out.failed) {
        free(out.data);
        return NULL;
    }
    return out.data;
}

static int http_send_bytes(http_socket_t fd, const void *data, size_t length)
{
    const char *bytes = data;
    size_t sent = 0;
    while (sent < length) {
        int result;
#ifdef MSG_NOSIGNAL
        result = (int)send(fd, bytes + sent, (int)(length - sent),
                           MSG_NOSIGNAL);
#else
        result = (int)send(fd, bytes + sent, (int)(length - sent), 0);
#endif
        if (result < 0 && http_last_error() == HTTP_EINTR) {
            continue;
        }
        if (result <= 0) {
            return -1;
        }
        sent += (size_t)result;
    }
    return 0;
}

static int http_send_response(http_socket_t fd, int status, const char *reason,
                              const char *content_type, const char *body,
                              size_t length)
{
    char header[512];
    int header_length = snprintf(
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
    HttpBuffer json = {0};
    http_buffer_puts(&json, "{\"ok\":false,\"error\":");
    http_json_append_string(&json, message, strlen(message));
    http_buffer_append_char(&json, '}');
    if (json.failed) {
        free(json.data);
        return -1;
    }
    int result = http_send_json(fd, status, json.data);
    free(json.data);
    return result;
}

static char *http_header_value(const char *headers, size_t length,
                               const char *name)
{
    size_t pos = 0;
    while (pos < length) {
        size_t end = pos;
        while (end + 1u < length &&
               !(headers[end] == '\r' && headers[end + 1u] == '\n')) {
            end++;
        }
        if (end + 1u >= length) {
            end = length;
        }
        size_t line_length = end - pos;
        if (line_length > 0) {
            const char *colon = memchr(headers + pos, ':', line_length);
            if (colon != NULL) {
                size_t name_end = (size_t)(colon - (headers + pos));
                while (name_end > 0 &&
                       isspace((unsigned char)headers[pos + name_end - 1])) {
                    name_end--;
                }
                if (http_name_equal(headers + pos, name, name_end)) {
                    size_t value_start = (size_t)(colon - headers) + 1u;
                    size_t value_end = pos + line_length;
                    while (value_start < value_end &&
                           isspace((unsigned char)headers[value_start])) {
                        value_start++;
                    }
                    while (value_end > value_start &&
                           isspace((unsigned char)headers[value_end - 1])) {
                        value_end--;
                    }
                    size_t value_length = value_end - value_start;
                    char *value = malloc(value_length + 1u);
                    if (value == NULL) {
                        return NULL;
                    }
                    memcpy(value, headers + value_start, value_length);
                    value[value_length] = '\0';
                    return value;
                }
            }
        }
        if (end + 1u >= length) {
            break;
        }
        pos = end + 2u;
    }
    return NULL;
}

static bool http_parse_content_length(const char *text, size_t *length_out)
{
    if (text == NULL || text[0] == '\0') {
        return false;
    }
    size_t value = 0;
    for (const char *p = text; *p != '\0'; p++) {
        if (*p < '0' || *p > '9') {
            return false;
        }
        value = value * 10u + (size_t)(*p - '0');
        if (value > XGRID2_HTTP_BODY_MAX) {
            return false;
        }
    }
    *length_out = value;
    return true;
}

static int http_read_request(http_socket_t fd, char *buffer, size_t capacity,
                             size_t *length_out, const char **body_out,
                             size_t *body_length_out)
{
    size_t used = 0;
    const char *header_end = NULL;
    size_t header_length = 0;
    size_t content_length = 0;
    const uint64_t deadline =
        http_now_us() + (uint64_t)XGRID2_HTTP_READ_TIMEOUT_SECONDS * 1000000ull;

    while (used + 1u < capacity) {
        if (atomic_load(&g_stop)) {
            return -1;
        }
        uint64_t now = http_now_us();
        if (now >= deadline) {
            return -1;
        }
        uint64_t remaining = deadline - now;
        if (remaining > 250000ull) {
            remaining = 250000ull;
        }

        fd_set read_fds;
        FD_ZERO(&read_fds);
        FD_SET(fd, &read_fds);
        struct timeval timeout;
        timeout.tv_sec = (long)(remaining / 1000000ull);
        timeout.tv_usec = (long)(remaining % 1000000ull);
        int ready =
            select(http_select_nfds(fd), &read_fds, NULL, NULL, &timeout);
        if (ready < 0) {
            if (http_last_error() == HTTP_EINTR) {
                continue;
            }
            return -1;
        }
        if (ready == 0) {
            continue;
        }

        int received = (int)recv(fd, buffer + used,
                                 (int)(capacity - 1u - used), 0);
        if (received <= 0) {
            return -1;
        }
        used += (size_t)received;
        buffer[used] = '\0';

        if (header_end == NULL) {
            char *terminator = strstr(buffer, "\r\n\r\n");
            if (terminator != NULL) {
                header_end = terminator + 4;
                header_length = (size_t)(header_end - buffer);
                char *value = http_header_value(buffer, header_length,
                                                "Content-Length");
                if (value != NULL) {
                    bool ok = http_parse_content_length(value, &content_length);
                    free(value);
                    if (!ok) {
                        return -1;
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
    if (strlen(value) >= 7u && http_name_equal(value, "bearer ", 7u)) {
        value += 7;
    }
    return strcmp(value, g_token) == 0;
}

static int http_execute_and_send(http_socket_t fd, const char *line,
                                 bool raw_json)
{
    char *response = g_execute != NULL ? g_execute(line, g_execute_opaque)
                                       : NULL;
    if (response == NULL) {
        return http_send_error(fd, 500, "command dispatcher is unavailable");
    }

    if (raw_json && strncmp(response, "OK ", 3) == 0) {
        size_t raw_length = 0;
        char *raw = xgrid2_http_response_json(response, &raw_length);
        if (raw != NULL) {
            int result = http_send_response(fd, 200, "OK", "application/json",
                                            raw, raw_length);
            free(raw);
            free(response);
            return result;
        }
    }

    char *json = xgrid2_http_response_envelope(response);
    free(response);
    if (json == NULL) {
        return http_send_error(fd, 500, "command response is unavailable");
    }
    int result = http_send_json(fd, 200, json);
    free(json);
    return result;
}

static char *http_dup_line(const char *buffer)
{
    size_t length = strcspn(buffer, "\r\n");
    char *line = malloc(length + 1u);
    if (line == NULL) {
        return NULL;
    }
    memcpy(line, buffer, length);
    line[length] = '\0';
    return line;
}

static void http_copy_truncated(char *dest, size_t size, const char *source)
{
    if (size == 0) {
        return;
    }
    size_t length = strlen(source);
    if (length >= size) {
        length = size - 1u;
    }
    memcpy(dest, source, length);
    dest[length] = '\0';
}

static bool http_parse_after(const char *text, unsigned long long *out)
{
    if (text == NULL || text[0] == '\0') {
        return false;
    }
    unsigned long long value = 0;
    for (const char *p = text; *p != '\0'; p++) {
        if (*p < '0' || *p > '9') {
            return false;
        }
        unsigned digit = (unsigned)(*p - '0');
        if (value > (ULLONG_MAX - digit) / 10ull) {
            return false;
        }
        value = value * 10ull + digit;
    }
    *out = value;
    return true;
}

static void http_connection(http_socket_t fd)
{
    char buffer[XGRID2_HTTP_REQUEST_MAX];
    size_t length = 0;
    const char *body = NULL;
    size_t body_length = 0;
    HttpRequest request;
    char *line = NULL;
    const char *method;
    const char *target;
    const char *version;

    memset(&request, 0, sizeof(request));
    if (http_read_request(fd, buffer, sizeof(buffer), &length, &body,
                          &body_length) != 0) {
        if (!atomic_load(&g_stop)) {
            (void)http_send_error(fd, 400, "malformed HTTP request");
        }
        return;
    }

    line = http_dup_line(buffer);
    if (line == NULL) {
        (void)http_send_error(fd, 500, "out of memory");
        return;
    }
    char *first_space = strchr(line, ' ');
    if (first_space == NULL) {
        free(line);
        (void)http_send_error(fd, 400, "malformed request line");
        return;
    }
    *first_space = '\0';
    char *rest = first_space + 1;
    char *second_space = strchr(rest, ' ');
    if (second_space == NULL) {
        free(line);
        (void)http_send_error(fd, 400, "malformed request line");
        return;
    }
    *second_space = '\0';
    method = line;
    target = rest;
    version = second_space + 1;

    if (strcmp(version, "HTTP/1.1") != 0 &&
        strcmp(version, "HTTP/1.0") != 0) {
        free(line);
        (void)http_send_error(fd, 400, "unsupported HTTP version");
        return;
    }
    if (strlen(target) >= sizeof(request.target) ||
        strlen(method) >= sizeof(request.method)) {
        free(line);
        (void)http_send_error(fd, 414, "request target is too long");
        return;
    }

    http_copy_truncated(request.method, sizeof(request.method), method);
    http_copy_truncated(request.target, sizeof(request.target), target);
    request.body = body;
    request.body_length = body_length;

    size_t header_bytes = (size_t)(body - buffer);
    char *authorization =
        http_header_value(buffer, header_bytes, "Authorization");
    char *xgrid_token =
        http_header_value(buffer, header_bytes, "X-XGrid-Token");
    if (authorization != NULL) {
        http_copy_truncated(request.token, sizeof(request.token),
                            authorization);
    } else if (xgrid_token != NULL) {
        http_copy_truncated(request.token, sizeof(request.token), xgrid_token);
    }
    free(authorization);
    free(xgrid_token);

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
        (strcmp(request.target, "/events") == 0 ||
         strncmp(request.target, "/events?", 8) == 0)) {
        const char *query = strchr(request.target, '?');
        unsigned long long after = 0;
        if (query != NULL && strncmp(query + 1, "after=", 6) == 0) {
            if (!http_parse_after(query + 7, &after)) {
                (void)http_send_error(fd, 400, "invalid after value");
                goto out;
            }
        }
        char command[64];
        snprintf(command, sizeof(command), "EVENTS %llu", after);
        (void)http_execute_and_send(fd, command, true);
        goto out;
    }

    if (strcmp(request.method, "POST") == 0 &&
        strcmp(request.target, "/command") == 0) {
        if (body_length == 0) {
            (void)http_send_error(fd, 400, "empty command body");
            goto out;
        }
        char *command = malloc(body_length + 1u);
        if (command == NULL) {
            (void)http_send_error(fd, 500, "out of memory");
            goto out;
        }
        memcpy(command, body, body_length);
        command[body_length] = '\0';
        char *start = command;
        while (*start != '\0' && http_ascii_space((unsigned char)*start)) {
            start++;
        }
        size_t command_length = strlen(start);
        while (command_length > 0 &&
               http_ascii_space((unsigned char)start[command_length - 1])) {
            start[--command_length] = '\0';
        }
        if (start[0] == '\0') {
            free(command);
            (void)http_send_error(fd, 400, "empty command body");
            goto out;
        }
        (void)http_execute_and_send(fd, start, false);
        free(command);
        goto out;
    }

    (void)http_send_error(fd, 404, "not found");

out:
    free(line);
}

static void *http_thread(void *arg)
{
    (void)arg;
    while (!atomic_load(&g_stop)) {
        fd_set read_fds;
        FD_ZERO(&read_fds);
        FD_SET(g_listen_fd, &read_fds);
        struct timeval timeout = {0, 250000};
        int ready = select(http_select_nfds(g_listen_fd), &read_fds, NULL,
                           NULL, &timeout);
        if (ready <= 0) {
            if (atomic_load(&g_stop)) {
                break;
            }
            if (ready < 0) {
                if (http_last_error() == HTTP_EINTR) {
                    continue;
                }
                break;
            }
            continue;
        }
        http_socket_t client = accept(g_listen_fd, NULL, NULL);
        if (client == HTTP_INVALID_SOCKET) {
            if (atomic_load(&g_stop)) {
                break;
            }
            continue;
        }
        http_connection(client);
        http_close(client);
    }
    return NULL;
}

bool xgrid2_http_start(const char *port_file, const char *token,
                       Xgrid2HttpExecuteLine execute, void *opaque)
{
    if (g_started) {
        return true;
    }
    if (port_file == NULL || port_file[0] == '\0' || token == NULL ||
        token[0] == '\0' || strlen(token) >= sizeof(g_token) ||
        execute == NULL) {
        return false;
    }

#ifdef _WIN32
    WSADATA data;
    if (WSAStartup(MAKEWORD(2, 2), &data) != 0) {
        return false;
    }
    bool wsa_started = true;
#else
    bool wsa_started = false;
    (void)wsa_started;
#endif

    http_socket_t listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listener == HTTP_INVALID_SOCKET) {
        goto fail;
    }
    int reuse = 1;
    setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, (const char *)&reuse,
               sizeof(reuse));
    struct sockaddr_in address;
    memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    address.sin_port = 0;
    if (bind(listener, (struct sockaddr *)&address, sizeof(address)) != 0 ||
        listen(listener, 4) != 0) {
        goto fail;
    }
    http_socklen_t address_length = sizeof(address);
    if (getsockname(listener, (struct sockaddr *)&address, &address_length) !=
        0) {
        goto fail;
    }
    unsigned port = ntohs(address.sin_port);
    size_t port_path_size = strlen(port_file) + sizeof(".http");
    char *port_path = malloc(port_path_size);
    if (port_path == NULL) {
        goto fail;
    }
    snprintf(port_path, port_path_size, "%s.http", port_file);
    char port_text[32];
    snprintf(port_text, sizeof(port_text), "%u\n", port);
    FILE *file = fopen(port_path, "wb");
    if (file == NULL) {
        remove(port_path);
        free(port_path);
        goto fail;
    }
    bool wrote = fputs(port_text, file) >= 0 && fflush(file) == 0;
    if (fclose(file) != 0) {
        wrote = false;
    }
    if (!wrote) {
        remove(port_path);
        free(port_path);
        goto fail;
    }

    g_listen_fd = listener;
    g_execute = execute;
    g_execute_opaque = opaque;
    http_copy_truncated(g_token, sizeof(g_token), token);
    atomic_store(&g_stop, 0);
    if (pthread_create(&g_thread, NULL, http_thread, NULL) != 0) {
        g_listen_fd = HTTP_INVALID_SOCKET;
        g_execute = NULL;
        g_execute_opaque = NULL;
        g_token[0] = '\0';
        remove(port_path);
        free(port_path);
        goto fail;
    }
    g_thread_started = true;
    g_started = true;
    g_port_file = port_path;
#ifdef _WIN32
    g_wsa_started = wsa_started;
    wsa_started = false;
#endif
    return true;

fail:
    if (listener != HTTP_INVALID_SOCKET) {
        http_close(listener);
    }
#ifdef _WIN32
    if (wsa_started) {
        WSACleanup();
    }
#endif
    return false;
}

void xgrid2_http_stop(void)
{
    atomic_store(&g_stop, 1);
    if (g_thread_started) {
        pthread_join(g_thread, NULL);
        g_thread_started = false;
    }
    if (g_listen_fd != HTTP_INVALID_SOCKET) {
        http_close(g_listen_fd);
        g_listen_fd = HTTP_INVALID_SOCKET;
    }
    if (g_port_file != NULL) {
        remove(g_port_file);
        free(g_port_file);
        g_port_file = NULL;
    }
#ifdef _WIN32
    if (g_wsa_started) {
        WSACleanup();
        g_wsa_started = false;
    }
#endif
    g_execute = NULL;
    g_execute_opaque = NULL;
    g_token[0] = '\0';
    g_started = false;
}
