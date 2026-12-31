/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - loopback line
 * control server beside the shell's process.
 *
 * The wire protocol mirrors core/xgrid-core/control: one authenticated client
 * connection at a time, one LF-terminated command per line and one response
 * line per command. Both the line server and the optional HTTP transport call
 * the same host dispatcher, so the two transports cannot drift.
 */
#include "xgrid2_server.h"

#include <errno.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <io.h>
typedef SOCKET server_socket_t;
typedef int server_socklen_t;
#define SERVER_INVALID_SOCKET INVALID_SOCKET
#define server_close closesocket
#define server_select_nfds(fd) 0
#define server_last_error() WSAGetLastError()
#define SERVER_EINTR WSAEINTR
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>
typedef int server_socket_t;
typedef socklen_t server_socklen_t;
#define SERVER_INVALID_SOCKET (-1)
#define server_close close
#define server_select_nfds(fd) ((int)(fd) + 1)
#define server_last_error() errno
#define SERVER_EINTR EINTR
#endif

#define XGRID2_SERVER_BUFFER 16384u
#define XGRID2_SERVER_TOKEN_MAX 128u

static server_socket_t g_listen_fd = SERVER_INVALID_SOCKET;
static pthread_t g_thread;
static bool g_started;
static bool g_thread_started;
static atomic_int g_stop;
#ifdef _WIN32
static bool g_wsa_started;
#endif
static char *g_port_file;
static char g_token[XGRID2_SERVER_TOKEN_MAX];
static Xgrid2ServerExecuteLine g_execute;
static void *g_execute_opaque;

static int server_send_all(server_socket_t fd, const char *line)
{
    const size_t length = strlen(line);
    size_t sent = 0;

    while (sent < length) {
        int result;
#ifdef MSG_NOSIGNAL
        result = (int)send(fd, line + sent, (int)(length - sent),
                           MSG_NOSIGNAL);
#else
        result = (int)send(fd, line + sent, (int)(length - sent), 0);
#endif
        if (result < 0 && server_last_error() == SERVER_EINTR) {
            continue;
        }
        if (result <= 0) {
            return -1;
        }
        sent += (size_t)result;
    }
    return 0;
}

static void server_client(server_socket_t fd)
{
    char buffer[XGRID2_SERVER_BUFFER];
    size_t used = 0;
    bool hello = false;

    for (;;) {
        if (atomic_load(&g_stop)) {
            return;
        }
        fd_set read_fds;
        FD_ZERO(&read_fds);
        FD_SET(fd, &read_fds);
        struct timeval timeout = {0, 250000};
        int ready = select(server_select_nfds(fd), &read_fds, NULL, NULL,
                           &timeout);
        if (ready < 0) {
            if (server_last_error() == SERVER_EINTR) {
                continue;
            }
            return;
        }
        if (ready == 0) {
            continue;
        }
        int received = (int)recv(fd, buffer + used,
                                 (int)(sizeof(buffer) - 1u - used), 0);
        if (received < 0 && server_last_error() == SERVER_EINTR) {
            continue;
        }
        if (received <= 0) {
            return;
        }
        used += (size_t)received;
        buffer[used] = '\0';

        char *start = buffer;
        for (;;) {
            char *newline = strchr(start, '\n');
            if (newline == NULL) {
                break;
            }
            *newline = '\0';
            if (newline > start && newline[-1] == '\r') {
                newline[-1] = '\0';
            }
            if (!hello) {
                char expected[176];
                snprintf(expected, sizeof(expected), "HELLO %s", g_token);
                if (strcmp(start, expected) != 0) {
                    (void)server_send_all(fd, "ERR -1\n");
                    return;
                }
                hello = true;
                if (server_send_all(fd, "OK\n") != 0) {
                    return;
                }
            } else {
                bool close_connection = false;
                char *reply =
                    g_execute != NULL
                        ? g_execute(start, &close_connection, g_execute_opaque)
                        : NULL;
                if (reply != NULL) {
                    const int sent = server_send_all(fd, reply);
                    free(reply);
                    if (sent != 0) {
                        return;
                    }
                }
                if (close_connection) {
                    return;
                }
            }
            start = newline + 1;
        }
        const size_t left = (size_t)(buffer + used - start);
        if (left > 0) {
            memmove(buffer, start, left);
        }
        used = left;
        if (used >= sizeof(buffer) - 1u) {
            return;
        }
    }
}

static void *server_thread(void *arg)
{
    (void)arg;
    while (!atomic_load(&g_stop)) {
        fd_set read_fds;
        FD_ZERO(&read_fds);
        FD_SET(g_listen_fd, &read_fds);
        struct timeval timeout = {0, 500000};
        int ready = select(server_select_nfds(g_listen_fd), &read_fds, NULL,
                           NULL, &timeout);
        if (ready <= 0) {
            if (ready < 0 && server_last_error() != SERVER_EINTR) {
                break;
            }
            continue;
        }
        server_socket_t client = accept(g_listen_fd, NULL, NULL);
        if (client == SERVER_INVALID_SOCKET) {
            if (atomic_load(&g_stop)) {
                break;
            }
            continue;
        }
        server_client(client);
        server_close(client);
    }
    return NULL;
}

bool xgrid2_server_start(const char *port_file, const char *token,
                         Xgrid2ServerExecuteLine execute, void *opaque)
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

    server_socket_t listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listener == SERVER_INVALID_SOCKET) {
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
    server_socklen_t address_length = sizeof(address);
    if (getsockname(listener, (struct sockaddr *)&address, &address_length) !=
        0) {
        goto fail;
    }
    unsigned port = ntohs(address.sin_port);
    FILE *file = fopen(port_file, "wb");
    if (file == NULL) {
        goto fail;
    }
    bool wrote = fprintf(file, "%u\n", port) > 0 && fflush(file) == 0;
    if (fclose(file) != 0) {
        wrote = false;
    }
    if (!wrote) {
        remove(port_file);
        goto fail;
    }

    char *owned_port_file = strdup(port_file);
    if (owned_port_file == NULL) {
        remove(port_file);
        goto fail;
    }
    g_listen_fd = listener;
    g_port_file = owned_port_file;
    snprintf(g_token, sizeof(g_token), "%s", token);
    g_execute = execute;
    g_execute_opaque = opaque;
    atomic_store(&g_stop, 0);
    if (pthread_create(&g_thread, NULL, server_thread, NULL) != 0) {
        g_listen_fd = SERVER_INVALID_SOCKET;
        free(g_port_file);
        g_port_file = NULL;
        g_execute = NULL;
        g_execute_opaque = NULL;
        g_token[0] = '\0';
        remove(port_file);
        goto fail;
    }
    g_thread_started = true;
    g_started = true;
#ifdef _WIN32
    g_wsa_started = wsa_started;
    wsa_started = false;
#endif
    return true;

fail:
    if (listener != SERVER_INVALID_SOCKET) {
        server_close(listener);
    }
#ifdef _WIN32
    if (wsa_started) {
        WSACleanup();
    }
#endif
    return false;
}

void xgrid2_server_stop(void)
{
    atomic_store(&g_stop, 1);
    if (g_thread_started) {
        pthread_join(g_thread, NULL);
        g_thread_started = false;
    }
    if (g_listen_fd != SERVER_INVALID_SOCKET) {
        server_close(g_listen_fd);
        g_listen_fd = SERVER_INVALID_SOCKET;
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
