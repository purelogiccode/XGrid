/*
 * XGrid separate-process control channel.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A loopback TCP listener accepts one shell connection at a time. The protocol
 * is one LF-terminated command per line and one LF-terminated response. Strings
 * (snapshot names, disc paths and errors) are base64 encoded so they can carry
 * any path or error text without escaping rules.
 *
 * The channel runs every request through the same command dispatcher as any
 * other host transport. Each request is therefore queued on the QEMU main loop
 * with the same locking and BQL rules.
 *
 * This file deliberately uses plain sockets instead of GIO: release builds
 * disable auto features, and the core must keep the channel on those builds.
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"
#include "qemu/thread.h"

#include <glib/gstdio.h>

#include <errno.h>
#include <stdio.h>
#include <string.h>

#include "../command/xgrid-command.h"
#include "../command/xgrid-commands.h"
#include "../context/xgrid-context.h"
#include "../events/xgrid-events.h"

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#include <io.h>
typedef int control_socket_t;
typedef int control_socklen_t;
#define CONTROL_INVALID_SOCKET (-1)
#define control_close close
#define control_select_nfds(fd) 0
#define control_native_socket(fd) ((SOCKET)_get_osfhandle(fd))
#define control_select_error() WSAGetLastError()
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <unistd.h>
typedef int control_socket_t;
typedef socklen_t control_socklen_t;
#define CONTROL_INVALID_SOCKET (-1)
#define control_close close
#define control_select_nfds(fd) ((int)(fd) + 1)
#define control_native_socket(fd) (fd)
#define control_select_error() errno
#endif

#include "xgrid-control.h"
#include "xgrid-control-parse.h"
#include "xgrid-http.h"

#define XGRID_CONTROL_TOKEN_MAX 128u
#define XGRID_CONTROL_BUFFER 16384u

typedef struct ControlClient {
    control_socket_t fd;
    char buffer[XGRID_CONTROL_BUFFER];
    size_t start;
    size_t end;
    /* Non-NULL when a transport captures one response instead of writing it. */
    GString *capture;
} ControlClient;

static control_socket_t g_listen_fd = CONTROL_INVALID_SOCKET;
static QemuThread g_thread;
static XGridCommandRegistry *g_registry;
static bool g_started;
static bool g_thread_started;
static int g_stop;
static char *g_port_file;
static char g_token[XGRID_CONTROL_TOKEN_MAX];


static int control_send_bytes(control_socket_t fd, const void *data, int length)
{
    return send(fd, data, length, 0);
}

static int control_receive_bytes(control_socket_t fd, void *data, int length)
{
    return recv(fd, data, length, 0);
}

static bool control_write_all(ControlClient *client, const char *line,
                              size_t length)
{
    size_t sent = 0;

    if (client->capture != NULL) {
        g_string_append_len(client->capture, line, length);
        return true;
    }

    while (sent < length) {
        int result =
            control_send_bytes(client->fd, line + sent, (int)(length - sent));
        if (result <= 0) {
            return false;
        }
        sent += (size_t)result;
    }

    return true;
}

static bool control_write_line(ControlClient *client, const char *line)
{
    return control_write_all(client, line, strlen(line));
}

static bool control_write_ok(ControlClient *client)
{
    return control_write_line(client, "OK\n");
}

static bool control_write_ok_int(ControlClient *client, int value)
{
    char line[64];

    g_snprintf(line, sizeof(line), "OK %d\n", value);
    return control_write_line(client, line);
}

static bool control_write_error(ControlClient *client, int status)
{
    char line[64];

    g_snprintf(line, sizeof(line), "ERR %d\n", status);
    return control_write_line(client, line);
}

static bool control_write_ok_string(ControlClient *client, const char *text);
static bool control_write_ok_data(ControlClient *client, const void *data,
                                  size_t length);

/*
 * Runs one command and writes its response.
 */
static bool control_run(ControlClient *client, uint32_t id, uint32_t argc,
                        const int32_t *args, const char *text,
                        XGridControlResultKind kind)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = id,
        .argc = argc,
        .text = text,
    };
    XGridCommandResult result;
    int status;

    for (uint32_t i = 0; i < argc; i++) {
        command.args[i] = args[i];
    }

    status = xgrid_command_registry_dispatch(g_registry, NULL, &command,
                                             &result);
    if (status != XGRID_STATUS_OK) {
        xgrid_command_result_release(&result);
        return control_write_error(client, -2);
    }

    bool ok;
    switch (kind) {
    case XGRID_CONTROL_RESULT_INT:
        ok = control_write_ok_int(client, result.value);
        break;
    case XGRID_CONTROL_RESULT_STRING:
        ok = result.value == 0 && result.text != NULL
                 ? control_write_ok_string(client, result.text)
                 : control_write_error(client,
                                       result.value != 0 ? result.value : -2);
        break;
    case XGRID_CONTROL_RESULT_DATA:
        ok = result.value == 0 && result.data != NULL
                 ? control_write_ok_data(client, result.data, result.size)
                 : control_write_error(client,
                                       result.value != 0 ? result.value : -2);
        break;
    case XGRID_CONTROL_RESULT_PLAIN:
    default:
        ok = result.value == 0 ? control_write_ok(client)
                               : control_write_error(client, result.value);
        break;
    }

    xgrid_command_result_release(&result);
    return ok;
}

static bool control_write_ok_string(ControlClient *client, const char *text)
{
    const char *value = text != NULL ? text : "";
    gchar *encoded = g_base64_encode((const guchar *)value, strlen(value));
    gchar *line = g_strdup_printf("OK %s\n", encoded);
    bool ok = control_write_line(client, line);

    g_free(line);
    g_free(encoded);
    return ok;
}

static bool control_write_ok_data(ControlClient *client, const void *data,
                                  size_t length)
{
    gchar *encoded = g_base64_encode(data, length);
    gchar *line = g_strdup_printf("OK %s\n", encoded);
    bool ok = control_write_line(client, line);

    g_free(line);
    g_free(encoded);
    return ok;
}

static int control_read_line(ControlClient *client, char **line_out,
                             gint64 idle_deadline)
{
    gint64 partial_deadline = 0;

    for (;;) {
        size_t index;
        gint64 now;
        gint64 deadline;

        for (index = client->start; index < client->end; index++) {
            if (client->buffer[index] == '\n') {
                size_t length = index - client->start;
                char *line = g_strndup(client->buffer + client->start, length);

                if (length > 0 && line[length - 1] == '\r') {
                    line[length - 1] = '\0';
                }

                client->start = index + 1;
                if (client->start == client->end) {
                    client->start = 0;
                    client->end = 0;
                }

                *line_out = line;
                return 1;
            }
        }

        if (client->start > 0) {
            memmove(client->buffer, client->buffer + client->start,
                    client->end - client->start);
            client->end -= client->start;
            client->start = 0;
        }

        if (client->end == sizeof(client->buffer) || qatomic_read(&g_stop)) {
            return -1;
        }

        now = g_get_monotonic_time();
        if (client->end > client->start) {
            if (partial_deadline == 0) {
                partial_deadline = now + 5 * G_USEC_PER_SEC;
            }
        } else {
            partial_deadline = 0;
        }
        deadline = idle_deadline;
        if (partial_deadline != 0 &&
            (deadline == 0 || partial_deadline < deadline)) {
            deadline = partial_deadline;
        }
        if (deadline != 0 && now >= deadline) {
            return -1;
        }

        {
            fd_set read_fds;
            struct timeval timeout;
            int ready;
            gint64 wait = deadline != 0 ? deadline - now : 1000000;
            wait = MIN(wait, 250000);

            FD_ZERO(&read_fds);
            FD_SET(control_native_socket(client->fd), &read_fds);
            timeout.tv_sec = (long)(wait / G_USEC_PER_SEC);
            timeout.tv_usec = (long)(wait % G_USEC_PER_SEC);
            ready = select(control_select_nfds(client->fd), &read_fds, NULL,
                           NULL, &timeout);
            if (ready < 0) {
                int error = control_select_error();
#ifdef _WIN32
                if (error == WSAEINTR) {
                    continue;
                }
#else
                if (error == EINTR) {
                    continue;
                }
#endif
                return -1;
            }
            if (ready == 0) {
                continue;
            }
        }

        {
            int received = control_receive_bytes(
                client->fd, client->buffer + client->end,
                (int)(sizeof(client->buffer) - client->end));
            if (received <= 0) {
                return -1;
            }
            client->end += (size_t)received;
        }
    }
}

static bool control_command(ControlClient *client, char *line)
{
    XGridControlRequest request;
    bool keep_going;

    if (xgrid_control_parse_line(line, &request) < 0) {
        return control_write_error(client, -2);
    }

    if (request.quit) {
        (void)control_write_ok(client);
        keep_going = false;
    } else {
        keep_going = control_run(client, request.id, request.argc, request.args,
                                 request.text, request.result);
    }

    xgrid_control_request_clear(&request);
    return keep_going;
}

char *xgrid_control_execute_line(const char *line)
{
    ControlClient client;
    char *command;
    char *response;

    if (line == NULL || g_registry == NULL) {
        return NULL;
    }

    memset(&client, 0, sizeof(client));
    client.fd = CONTROL_INVALID_SOCKET;
    client.capture = g_string_new(NULL);
    command = g_strdup(line);
    g_strstrip(command);

    if (command[0] != '\0') {
        (void)control_command(&client, command);
    }

    response = g_strdup(client.capture->str);
    g_free(command);
    g_string_free(client.capture, TRUE);
    return response;
}

static void control_connection(ControlClient *client)
{
    char *line = NULL;
    bool authenticated;

    if (control_read_line(client, &line,
                          g_get_monotonic_time() + 5 * G_USEC_PER_SEC) <= 0) {
        return;
    }

    authenticated =
        g_str_has_prefix(line, "HELLO ") && strcmp(line + 6, g_token) == 0;
    g_free(line);

    if (!authenticated) {
        control_write_line(client, "ERR -1\n");
        return;
    }

    if (!control_write_ok(client)) {
        return;
    }

    while (!qatomic_read(&g_stop)) {
        if (control_read_line(client, &line, 0) <= 0) {
            break;
        }

        g_strstrip(line);
        if (line[0] == '\0') {
            g_free(line);
            continue;
        }

        bool keep_going = control_command(client, line);
        g_free(line);
        if (!keep_going) {
            break;
        }
    }
}

static void *control_thread(void *opaque)
{
    control_socket_t listener = (control_socket_t)(uintptr_t)opaque;

    while (!qatomic_read(&g_stop)) {
        fd_set read_fds;
        struct timeval timeout;
        int ready;

        FD_ZERO(&read_fds);
        FD_SET(control_native_socket(listener), &read_fds);
        timeout.tv_sec = 1;
        timeout.tv_usec = 0;
        ready = select(control_select_nfds(listener), &read_fds, NULL, NULL,
                       &timeout);
        if (ready <= 0) {
            if (qatomic_read(&g_stop)) {
                break;
            }
            if (ready < 0) {
                int error = control_select_error();
#ifdef _WIN32
                if (error == WSAEINTR) {
                    continue;
                }
#else
                if (error == EINTR) {
                    continue;
                }
#endif
                xgrid_event_log(XGRID_EVENT_ERROR, "control", "select failed (%d)", error);
                break;
            }
            continue;
        }

        {
            control_socket_t fd = accept(listener, NULL, NULL);
            ControlClient client;

            if (fd == CONTROL_INVALID_SOCKET) {
                if (qatomic_read(&g_stop)) {
                    break;
                }
                continue;
            }

            memset(&client, 0, sizeof(client));
            client.fd = fd;
            control_connection(&client);
            control_close(fd);
        }
    }

    return NULL;
}

bool xgrid_control_start_ex(const char *port_file, const char *token,
                            bool media_only)
{
    struct sockaddr_in address;
    control_socklen_t address_length = sizeof(address);
    guint16 port;
    char port_text[32];
    int reuse = 1;

    if (g_started) {
        return true;
    }

    if (port_file == NULL || port_file[0] == '\0' || token == NULL ||
        token[0] == '\0' || strlen(token) >= sizeof(g_token)) {
        xgrid_event_log(XGRID_EVENT_ERROR, "control", "invalid port file or token");
        return false;
    }

    {
        XGridContext *context = xgrid_context_current();

        if (context == NULL) {
            char error[256];

            context = xgrid_context_create(error, sizeof(error));
            if (context == NULL) {
                xgrid_event_log(XGRID_EVENT_ERROR, "control", "%s", error);
                return false;
            }
        }
        g_registry = xgrid_context_commands(context);
    }

    if (media_only) {
        xgrid_commands_register_media(g_registry);
    } else {
        xgrid_commands_register(g_registry);
    }

#ifdef _WIN32
    {
        WSADATA data;

        if (WSAStartup(MAKEWORD(2, 2), &data) != 0) {
            xgrid_event_log(XGRID_EVENT_ERROR, "control", "WSAStartup failed");
            return false;
        }
    }
#endif

    g_listen_fd = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (g_listen_fd == CONTROL_INVALID_SOCKET) {
        xgrid_event_log(XGRID_EVENT_ERROR, "control",
                        "cannot create the listener: %s", strerror(errno));
        goto fail;
    }

    setsockopt(g_listen_fd, SOL_SOCKET, SO_REUSEADDR, (const char *)&reuse,
               sizeof(reuse));

    memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    address.sin_port = 0;

    if (bind(g_listen_fd, (struct sockaddr *)&address, sizeof(address)) != 0) {
        xgrid_event_log(XGRID_EVENT_ERROR, "control",
                        "cannot bind loopback: %s", strerror(errno));
        goto fail;
    }

    if (listen(g_listen_fd, 4) != 0) {
        xgrid_event_log(XGRID_EVENT_ERROR, "control",
                        "cannot listen: %s", strerror(errno));
        goto fail;
    }

    if (getsockname(g_listen_fd, (struct sockaddr *)&address,
                    &address_length) != 0) {
        xgrid_event_log(XGRID_EVENT_ERROR, "control",
                        "cannot read the bound port: %s", strerror(errno));
        goto fail;
    }

    port = ntohs(address.sin_port);
    g_port_file = g_strdup(port_file);
    snprintf(g_token, sizeof(g_token), "%s", token);
    g_snprintf(port_text, sizeof(port_text), "%u\n", (unsigned)port);
    if (!g_file_set_contents(port_file, port_text, -1, NULL)) {
        xgrid_event_log(XGRID_EVENT_ERROR, "control", "cannot write %s",
                        port_file);
        goto fail;
    }

    qatomic_set(&g_stop, false);
    qemu_thread_create(&g_thread, "xgrid-control", control_thread,
                       (void *)(uintptr_t)g_listen_fd, QEMU_THREAD_JOINABLE);
    g_thread_started = true;
    if (!xgrid_http_start(port_file, token)) {
        xgrid_event_log(XGRID_EVENT_WARNING, "control",
                        "the HTTP transport could not start");
    }
    g_started = true;
    return true;

fail:
    if (g_listen_fd != CONTROL_INVALID_SOCKET) {
        control_close(g_listen_fd);
        g_listen_fd = CONTROL_INVALID_SOCKET;
    }
    g_free(g_port_file);
    g_port_file = NULL;

    return false;
}

bool xgrid_control_start(const char *port_file, const char *token)
{
    return xgrid_control_start_ex(port_file, token, false);
}

void xgrid_control_stop(void)
{
    if (!g_started) {
        return;
    }

    xgrid_http_stop();
    qatomic_set(&g_stop, true);
    if (g_thread_started) {
        qemu_thread_join(&g_thread);
        g_thread_started = false;
    }
    if (g_listen_fd != CONTROL_INVALID_SOCKET) {
        control_close(g_listen_fd);
        g_listen_fd = CONTROL_INVALID_SOCKET;
    }

    if (g_port_file != NULL) {
        g_remove(g_port_file);
        g_free(g_port_file);
        g_port_file = NULL;
    }
    g_started = false;
}