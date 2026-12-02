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
 * The channel calls the same in-process ABI functions the shell uses when it
 * loads xgrid_core.dll. Every request is therefore queued on the QEMU main loop
 * with the same locking and BQL rules as the embedded path.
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
#include "../abi/xgrid-core.h"

#define XGRID_CONTROL_TOKEN_MAX 128u
#define XGRID_CONTROL_BUFFER 16384u

typedef struct ControlClient {
    control_socket_t fd;
    char buffer[XGRID_CONTROL_BUFFER];
    size_t start;
    size_t end;
} ControlClient;

static control_socket_t g_listen_fd = CONTROL_INVALID_SOCKET;
static QemuThread g_thread;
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

/*
 * Command handlers.
 *
 * The dispatcher owns validation and framing; these handlers only call the
 * ABI operation. Moving the operation itself into the dispatcher is the next
 * step (ModernizeTheCore.md, A3); until then the ABI and the control channel
 * share the same implementation through these wrappers.
 */
static int control_command_pause(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_core_set_paused(command->args[0]);
    return XGRID_STATUS_OK;
}

static int control_command_step(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_frame_step();
    return XGRID_STATUS_OK;
}

static int control_command_speed_get(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_get_speed();
    return XGRID_STATUS_OK;
}

static int control_command_speed_set(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_core_set_speed(command->args[0]);
    return XGRID_STATUS_OK;
}

static int control_command_screenshot(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_request_screenshot();
    return XGRID_STATUS_OK;
}

static int control_command_stop(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    xgrid_core_request_stop();
    result->value = 0;
    return XGRID_STATUS_OK;
}

static XGridCoreStatsEx g_stats_snapshot;
static char g_xmu_path[4096];

static int control_command_snapshot_refresh(void *opaque,
                                            const XGridCommand *command,
                                            XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_snapshot_refresh();
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_status(void *opaque,
                                           const XGridCommand *command,
                                           XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_snapshot_status();
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_count(void *opaque,
                                          const XGridCommand *command,
                                          XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_snapshot_count();
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_error(void *opaque,
                                          const XGridCommand *command,
                                          XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_core_snapshot_error();
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_name(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    result->text = xgrid_core_snapshot_name(command->args[0]);
    if (result->text == NULL) {
        result->value = -2;
    }
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_save(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_core_snapshot_save(command->text);
    }
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_load(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_core_snapshot_load(command->text);
    }
    return XGRID_STATUS_OK;
}

static int control_command_snapshot_delete(void *opaque,
                                           const XGridCommand *command,
                                           XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_core_snapshot_delete(command->text);
    }
    return XGRID_STATUS_OK;
}

static int control_command_disc_load(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_core_disc_load(command->text);
    }
    return XGRID_STATUS_OK;
}

static int control_command_disc_eject(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_disc_eject();
    return XGRID_STATUS_OK;
}

static int control_command_disc_status(void *opaque,
                                       const XGridCommand *command,
                                       XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_disc_status();
    return XGRID_STATUS_OK;
}

static int control_command_disc_error(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_core_disc_error();
    return XGRID_STATUS_OK;
}

static int control_command_xmu_status(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_core_xmu_status();
    return XGRID_STATUS_OK;
}

static int control_command_xmu_error(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_core_xmu_error();
    return XGRID_STATUS_OK;
}

static int control_command_xmu_attach(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_core_xmu_attach(command->args[0],
                                              command->args[1], command->text);
    }
    return XGRID_STATUS_OK;
}

static int control_command_xmu_detach(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_core_xmu_detach(command->args[0], command->args[1]);
    return XGRID_STATUS_OK;
}

static int control_command_xmu_attached(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_core_xmu_attached(command->args[0], command->args[1]);
    return XGRID_STATUS_OK;
}

static int control_command_xmu_path(void *opaque, const XGridCommand *command,
                                    XGridCommandResult *result)
{
    int length;

    (void)opaque;
    length = xgrid_core_xmu_path(command->args[0], command->args[1],
                                 g_xmu_path, sizeof(g_xmu_path));
    if (length < 0) {
        result->value = -2;
    } else {
        result->text = g_xmu_path;
    }
    return XGRID_STATUS_OK;
}

static int control_command_stats(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    (void)command;

    memset(&g_stats_snapshot, 0, sizeof(g_stats_snapshot));
    result->value = xgrid_core_get_stats_ex(&g_stats_snapshot,
                                            sizeof(g_stats_snapshot));
    if (result->value == 0) {
        result->data = &g_stats_snapshot;
        result->size = MIN(g_stats_snapshot.struct_size,
                           (uint32_t)sizeof(g_stats_snapshot));
    }
    return XGRID_STATUS_OK;
}

static void control_register_commands(void)
{
    xgrid_command_init();
    (void)xgrid_command_register(XGRID_CMD_PAUSE, "PAUSE", 1, 1,
                                 control_command_pause);
    (void)xgrid_command_register(XGRID_CMD_STEP, "STEP", 0, 0,
                                 control_command_step);
    (void)xgrid_command_register(XGRID_CMD_SPEED_GET, "SPEED", 0, 0,
                                 control_command_speed_get);
    (void)xgrid_command_register(XGRID_CMD_SPEED_SET, "SPEED", 1, 1,
                                 control_command_speed_set);
    (void)xgrid_command_register(XGRID_CMD_SCREENSHOT, "SCREENSHOT", 0, 0,
                                 control_command_screenshot);
    (void)xgrid_command_register(XGRID_CMD_STOP, "STOP", 0, 0,
                                 control_command_stop);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_REFRESH, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_refresh);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_STATUS, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_status);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_COUNT, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_count);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_ERROR, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_error);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_NAME, "SNAPSHOT", 1, 1,
                                 control_command_snapshot_name);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_SAVE, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_save);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_LOAD, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_load);
    (void)xgrid_command_register(XGRID_CMD_SNAPSHOT_DELETE, "SNAPSHOT", 0, 0,
                                 control_command_snapshot_delete);
    (void)xgrid_command_register(XGRID_CMD_DISC_LOAD, "DISC", 0, 0,
                                 control_command_disc_load);
    (void)xgrid_command_register(XGRID_CMD_DISC_EJECT, "DISC", 0, 0,
                                 control_command_disc_eject);
    (void)xgrid_command_register(XGRID_CMD_DISC_STATUS, "DISC", 0, 0,
                                 control_command_disc_status);
    (void)xgrid_command_register(XGRID_CMD_DISC_ERROR, "DISC", 0, 0,
                                 control_command_disc_error);
    (void)xgrid_command_register(XGRID_CMD_XMU_STATUS, "XMU", 0, 0,
                                 control_command_xmu_status);
    (void)xgrid_command_register(XGRID_CMD_XMU_ERROR, "XMU", 0, 0,
                                 control_command_xmu_error);
    (void)xgrid_command_register(XGRID_CMD_XMU_ATTACH, "XMU", 2, 2,
                                 control_command_xmu_attach);
    (void)xgrid_command_register(XGRID_CMD_XMU_DETACH, "XMU", 2, 2,
                                 control_command_xmu_detach);
    (void)xgrid_command_register(XGRID_CMD_XMU_ATTACHED, "XMU", 2, 2,
                                 control_command_xmu_attached);
    (void)xgrid_command_register(XGRID_CMD_XMU_PATH, "XMU", 2, 2,
                                 control_command_xmu_path);
    (void)xgrid_command_register(XGRID_CMD_STATS, "STATS", 0, 0,
                                 control_command_stats);
}

static bool control_write_ok_string(ControlClient *client, const char *text);
static bool control_write_ok_data(ControlClient *client, const void *data,
                                  size_t length);

/** Response shape a command writes. */
typedef enum ControlResultKind {
    /** "OK" when the ABI status is zero, otherwise "ERR <status>". */
    CONTROL_RESULT_PLAIN,
    /** "OK <value>" for a query. */
    CONTROL_RESULT_INT,
    /** "OK <base64 text>" for a string query. */
    CONTROL_RESULT_STRING,
    /** "OK <base64 data>" for a binary query. */
    CONTROL_RESULT_DATA,
} ControlResultKind;

/*
 * Runs one command and writes its response.
 */
static bool control_run(ControlClient *client, uint32_t id, uint32_t argc,
                        const int32_t *args, const char *text,
                        ControlResultKind kind)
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

    status = xgrid_command_dispatch(NULL, &command, &result);
    if (status != XGRID_STATUS_OK) {
        return control_write_error(client, -2);
    }

    switch (kind) {
    case CONTROL_RESULT_INT:
        return control_write_ok_int(client, result.value);
    case CONTROL_RESULT_STRING:
        return result.value == 0 && result.text != NULL
                   ? control_write_ok_string(client, result.text)
                   : control_write_error(client,
                                         result.value != 0 ? result.value : -2);
    case CONTROL_RESULT_DATA:
        return result.value == 0 && result.data != NULL
                   ? control_write_ok_data(client, result.data, result.size)
                   : control_write_error(client,
                                         result.value != 0 ? result.value : -2);
    case CONTROL_RESULT_PLAIN:
    default:
        return result.value == 0 ? control_write_ok(client)
                                 : control_write_error(client, result.value);
    }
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

static char *control_decode_arg(const char *text)
{
    gsize length = 0;
    guchar *raw;
    char *decoded;

    if (text == NULL || text[0] == '\0') {
        return NULL;
    }

    raw = g_base64_decode(text, &length);
    if (raw == NULL) {
        return NULL;
    }

    decoded = g_strndup((const char *)raw, length);
    g_free(raw);
    return decoded;
}

static int control_read_line(ControlClient *client, char **line_out)
{
    for (;;) {
        size_t index;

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

        {
            fd_set read_fds;
            struct timeval timeout;
            int ready;

            FD_ZERO(&read_fds);
            FD_SET(control_native_socket(client->fd), &read_fds);
            timeout.tv_sec = 1;
            timeout.tv_usec = 0;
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

static bool control_snapshot_command(ControlClient *client, char **parts,
                                     int count)
{
    const char *action;
    int32_t args[1];

    if (count < 2) {
        return control_write_error(client, -2);
    }

    action = parts[1];
    if (strcmp(action, "REFRESH") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_SNAPSHOT_REFRESH, 0, NULL, NULL,
                           CONTROL_RESULT_PLAIN);
    }

    if (strcmp(action, "STATUS") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_SNAPSHOT_STATUS, 0, NULL, NULL,
                           CONTROL_RESULT_INT);
    }

    if (strcmp(action, "COUNT") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_SNAPSHOT_COUNT, 0, NULL, NULL,
                           CONTROL_RESULT_INT);
    }

    if (strcmp(action, "ERROR") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_SNAPSHOT_ERROR, 0, NULL, NULL,
                           CONTROL_RESULT_STRING);
    }

    if (strcmp(action, "NAME") == 0 && count == 3) {
        char *end = NULL;
        long index = g_ascii_strtoll(parts[2], &end, 10);

        if (end == parts[2] || *end != '\0' || index < 0 || index > G_MAXINT) {
            return control_write_error(client, -2);
        }

        args[0] = (int32_t)index;
        return control_run(client, XGRID_CMD_SNAPSHOT_NAME, 1, args, NULL,
                           CONTROL_RESULT_STRING);
    }

    if (count != 3) {
        return control_write_error(client, -2);
    }

    {
        char *name = control_decode_arg(parts[2]);
        uint32_t id;

        if (name == NULL || name[0] == '\0') {
            g_free(name);
            return control_write_error(client, -2);
        }

        if (strcmp(action, "SAVE") == 0) {
            id = XGRID_CMD_SNAPSHOT_SAVE;
        } else if (strcmp(action, "LOAD") == 0) {
            id = XGRID_CMD_SNAPSHOT_LOAD;
        } else if (strcmp(action, "DELETE") == 0) {
            id = XGRID_CMD_SNAPSHOT_DELETE;
        } else {
            g_free(name);
            return control_write_error(client, -2);
        }

        {
            bool ok = control_run(client, id, 0, NULL, name,
                                  CONTROL_RESULT_PLAIN);
            g_free(name);
            return ok;
        }
    }
}

static bool control_parse_xmu_slot(const char *text, int *player, int *slot,
                                   const char **rest)
{
    char *end = NULL;
    long player_value;
    long slot_value;

    if (text == NULL) {
        return false;
    }

    player_value = g_ascii_strtoll(text, &end, 10);
    if (end == text || *end != ':' || player_value < 0 ||
        player_value > G_MAXINT) {
        return false;
    }

    text = end + 1;
    slot_value = g_ascii_strtoll(text, &end, 10);
    if (end == text || slot_value < 0 || slot_value > G_MAXINT) {
        return false;
    }

    if (rest != NULL) {
        if (*end != ':') {
            return false;
        }
        *rest = end + 1;
    } else if (*end != '\0') {
        return false;
    }

    *player = (int)player_value;
    *slot = (int)slot_value;
    return true;
}

static bool control_xmu_command(ControlClient *client, char **parts, int count)
{
    const char *action;
    int32_t args[2];

    if (count < 2) {
        return control_write_error(client, -2);
    }

    action = parts[1];
    if (strcmp(action, "STATUS") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_XMU_STATUS, 0, NULL, NULL,
                           CONTROL_RESULT_INT);
    }

    if (strcmp(action, "ERROR") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_XMU_ERROR, 0, NULL, NULL,
                           CONTROL_RESULT_STRING);
    }

    if (strcmp(action, "ATTACH") == 0 && count == 3) {
        const char *encoded;
        char *path;
        bool ok;

        if (!control_parse_xmu_slot(parts[2], &args[0], &args[1], &encoded) ||
            encoded[0] == '\0') {
            return control_write_error(client, -2);
        }

        path = control_decode_arg(encoded);
        if (path == NULL || path[0] == '\0') {
            g_free(path);
            return control_write_error(client, -2);
        }

        ok = control_run(client, XGRID_CMD_XMU_ATTACH, 2, args, path,
                         CONTROL_RESULT_PLAIN);
        g_free(path);
        return ok;
    }

    if ((strcmp(action, "DETACH") == 0 ||
         strcmp(action, "ATTACHED") == 0 ||
         strcmp(action, "PATH") == 0) &&
        count == 3) {
        bool is_detach;
        bool is_attached;

        if (!control_parse_xmu_slot(parts[2], &args[0], &args[1], NULL)) {
            return control_write_error(client, -2);
        }

        is_detach = strcmp(action, "DETACH") == 0;
        is_attached = strcmp(action, "ATTACHED") == 0;

        if (is_detach) {
            return control_run(client, XGRID_CMD_XMU_DETACH, 2, args, NULL,
                               CONTROL_RESULT_PLAIN);
        }

        if (is_attached) {
            return control_run(client, XGRID_CMD_XMU_ATTACHED, 2, args, NULL,
                               CONTROL_RESULT_INT);
        }

        return control_run(client, XGRID_CMD_XMU_PATH, 2, args, NULL,
                           CONTROL_RESULT_STRING);
    }

    return control_write_error(client, -2);
}

static bool control_disc_command(ControlClient *client, char **parts, int count)
{
    const char *action;

    if (count < 2) {
        return control_write_error(client, -2);
    }

    action = parts[1];
    if (strcmp(action, "EJECT") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_DISC_EJECT, 0, NULL, NULL,
                           CONTROL_RESULT_PLAIN);
    }

    if (strcmp(action, "STATUS") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_DISC_STATUS, 0, NULL, NULL,
                           CONTROL_RESULT_INT);
    }

    if (strcmp(action, "ERROR") == 0 && count == 2) {
        return control_run(client, XGRID_CMD_DISC_ERROR, 0, NULL, NULL,
                           CONTROL_RESULT_STRING);
    }

    if (strcmp(action, "LOAD") == 0 && count == 3) {
        char *path = control_decode_arg(parts[2]);
        bool ok;

        if (path == NULL || path[0] == '\0') {
            g_free(path);
            return control_write_error(client, -2);
        }

        ok = control_run(client, XGRID_CMD_DISC_LOAD, 0, NULL, path,
                         CONTROL_RESULT_PLAIN);
        g_free(path);
        return ok;
    }

    return control_write_error(client, -2);
}

static bool control_command(ControlClient *client, char *line)
{
    char **parts = g_strsplit(line, " ", 3);
    int count = g_strv_length(parts);
    bool keep_going = true;

    if (count == 0 || parts[0][0] == '\0') {
        keep_going = control_write_error(client, -2);
        goto out;
    }

    if (strcmp(parts[0], "PING") == 0 && count == 1) {
        keep_going = control_run(client, XGRID_CMD_PING, 0, NULL, NULL, CONTROL_RESULT_INT);
    } else if (strcmp(parts[0], "STOP") == 0 && count == 1) {
        keep_going = control_run(client, XGRID_CMD_STOP, 0, NULL, NULL, CONTROL_RESULT_PLAIN);
    } else if (strcmp(parts[0], "QUIT") == 0 && count == 1) {
        keep_going = control_write_ok(client);
        if (keep_going) {
            keep_going = false;
        }
    } else if (strcmp(parts[0], "PAUSE") == 0 && count == 2) {
        char *end = NULL;
        long paused = g_ascii_strtoll(parts[1], &end, 10);
        int32_t value;

        if (end == parts[1] || *end != '\0' || (paused != 0 && paused != 1)) {
            keep_going = control_write_error(client, -2);
        } else {
            value = (int32_t)paused;
            keep_going = control_run(client, XGRID_CMD_PAUSE, 1, &value, NULL,
                                  CONTROL_RESULT_PLAIN);
        }
    } else if (strcmp(parts[0], "STEP") == 0 && count == 1) {
        keep_going = control_run(client, XGRID_CMD_STEP, 0, NULL, NULL, CONTROL_RESULT_PLAIN);
    } else if (strcmp(parts[0], "SPEED") == 0 && count <= 2) {
        if (count == 1) {
            keep_going = control_run(client, XGRID_CMD_SPEED_GET, 0, NULL, NULL,
                               CONTROL_RESULT_INT);
        } else {
            char *end = NULL;
            long speed = g_ascii_strtoll(parts[1], &end, 10);
            int32_t value;

            if (end == parts[1] || *end != '\0') {
                keep_going = control_write_error(client, -2);
            } else {
                value = (int32_t)speed;
                keep_going =
                    control_run(client, XGRID_CMD_SPEED_SET, 1, &value, NULL,
                                  CONTROL_RESULT_PLAIN);
            }
        }
    } else if (strcmp(parts[0], "SNAPSHOT") == 0) {
        keep_going = control_snapshot_command(client, parts, count);
    } else if (strcmp(parts[0], "DISC") == 0) {
        keep_going = control_disc_command(client, parts, count);
    } else if (strcmp(parts[0], "XMU") == 0) {
        keep_going = control_xmu_command(client, parts, count);
    } else if (strcmp(parts[0], "SCREENSHOT") == 0 && count == 1) {
        keep_going = control_run(client, XGRID_CMD_SCREENSHOT, 0, NULL, NULL,
                                 CONTROL_RESULT_PLAIN);
    } else if (strcmp(parts[0], "STATS") == 0 && count == 1) {
        keep_going = control_run(client, XGRID_CMD_STATS, 0, NULL, NULL,
                                 CONTROL_RESULT_DATA);
    } else {
        keep_going = control_write_error(client, -2);
    }

out:
    g_strfreev(parts);
    return keep_going;
}

static void control_connection(ControlClient *client)
{
    char *line = NULL;
    bool authenticated;

    if (control_read_line(client, &line) <= 0) {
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
        if (control_read_line(client, &line) <= 0) {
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
                fprintf(stderr, "xgrid control: select failed (%d)\n", error);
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

bool xgrid_control_start(const char *port_file, const char *token)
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
        fprintf(stderr, "xgrid control: invalid port file or token\n");
        return false;
    }

    control_register_commands();

#ifdef _WIN32
    {
        WSADATA data;

        if (WSAStartup(MAKEWORD(2, 2), &data) != 0) {
            fprintf(stderr, "xgrid control: WSAStartup failed\n");
            return false;
        }
    }
#endif

    g_listen_fd = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (g_listen_fd == CONTROL_INVALID_SOCKET) {
        fprintf(stderr, "xgrid control: cannot create the listener: %s\n",
                strerror(errno));
        goto fail;
    }

    setsockopt(g_listen_fd, SOL_SOCKET, SO_REUSEADDR, (const char *)&reuse,
               sizeof(reuse));

    memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    address.sin_port = 0;

    if (bind(g_listen_fd, (struct sockaddr *)&address, sizeof(address)) != 0) {
        fprintf(stderr, "xgrid control: cannot bind loopback: %s\n",
                strerror(errno));
        goto fail;
    }

    if (listen(g_listen_fd, 4) != 0) {
        fprintf(stderr, "xgrid control: cannot listen: %s\n", strerror(errno));
        goto fail;
    }

    if (getsockname(g_listen_fd, (struct sockaddr *)&address,
                    &address_length) != 0) {
        fprintf(stderr, "xgrid control: cannot read the bound port: %s\n",
                strerror(errno));
        goto fail;
    }

    port = ntohs(address.sin_port);
    g_port_file = g_strdup(port_file);
    snprintf(g_token, sizeof(g_token), "%s", token);
    g_snprintf(port_text, sizeof(port_text), "%u\n", (unsigned)port);
    if (!g_file_set_contents(port_file, port_text, -1, NULL)) {
        fprintf(stderr, "xgrid control: cannot write %s\n", port_file);
        goto fail;
    }

    qatomic_set(&g_stop, false);
    qemu_thread_create(&g_thread, "xgrid-control", control_thread,
                       (void *)(uintptr_t)g_listen_fd, QEMU_THREAD_JOINABLE);
    g_thread_started = true;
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

void xgrid_control_stop(void)
{
    if (!g_started) {
        return;
    }

    qatomic_set(&g_stop, true);
    if (g_listen_fd != CONTROL_INVALID_SOCKET) {
        control_close(g_listen_fd);
        g_listen_fd = CONTROL_INVALID_SOCKET;
    }
    if (g_thread_started) {
        qemu_thread_join(&g_thread);
        g_thread_started = false;
    }

    if (g_port_file != NULL) {
        g_remove(g_port_file);
        g_free(g_port_file);
        g_port_file = NULL;
    }
    g_started = false;
}
