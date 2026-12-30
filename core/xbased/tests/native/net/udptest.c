/*
 * The UDP tunnel backend (net/net.c, net/udp.c): a loopback peer exchanges
 * Ethernet frames with the console's NIC and datagrams from any other source
 * or of an invalid length are dropped.
 */
#include "native/net/net.h"

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <unistd.h>
#endif
#include <stdio.h>
#include <string.h>
#include <time.h>

static int g_failed;

static double now(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec * 1e3 + (double)ts.tv_nsec / 1e6;
}

static void sleep_ms(int ms)
{
#ifdef _WIN32
    Sleep((DWORD)ms);
#else
    usleep((useconds_t)ms * 1000);
#endif
}

static void close_socket(int fd)
{
#ifdef _WIN32
    closesocket((SOCKET)fd);
#else
    close(fd);
#endif
}

static bool wait_readable(int fd, int ms)
{
    fd_set set;
    FD_ZERO(&set);
#ifdef _WIN32
    FD_SET((SOCKET)fd, &set);
#else
    FD_SET(fd, &set);
#endif
    struct timeval tv = { ms / 1000, (ms % 1000) * 1000 };
    return select(fd + 1, &set, NULL, NULL, &tv) > 0;
}

static void check(bool ok, const char *what)
{
    printf("%s %s\n", ok ? "ok  " : "FAIL", what);
    g_failed += !ok;
}

static int bind_ephemeral(int *port)
{
    const int fd = (int)socket(AF_INET, SOCK_DGRAM, 0);
    struct sockaddr_in a = { .sin_family = AF_INET, .sin_addr.s_addr = htonl(INADDR_LOOPBACK),
                             .sin_port = 0 };
    socklen_t len = sizeof(a);
    if (fd < 0 || bind(fd, (struct sockaddr *)&a, sizeof(a)) != 0 ||
        getsockname(fd, (struct sockaddr *)&a, &len) != 0) {
        if (fd >= 0) {
            close_socket(fd);
        }
        return -1;
    }
    *port = ntohs(a.sin_port);
    return fd;
}

int main(void)
{
#ifdef _WIN32
    WSADATA wd;
    WSAStartup(0x202, &wd);
#endif
    int failures = 0;

    /* Missing endpoints: the backend runs nothing and the link stays down. */
    nc_net_option("net=udp");
    nc_net_start();
    check(!nc_net_link(), "missing udp endpoints leave the NIC unlinked");
    nc_net_run_stop();
    nc_net_run_end();

    int peer_port = 0;
    const int peer = bind_ephemeral(&peer_port);
    int core_port = 0;
    const int probe = bind_ephemeral(&core_port);
    if (probe >= 0) {
        close_socket(probe);
    }
    if (peer < 0 || probe < 0) {
        printf("no loopback sockets\n");
        return 2;
    }

    char option[96];
    nc_net_option("net=udp");
    snprintf(option, sizeof(option), "udpbind=127.0.0.1:%u", core_port);
    nc_net_option(option);
    snprintf(option, sizeof(option), "udpremote=127.0.0.1:%u", peer_port);
    nc_net_option(option);
    check(nc_net_mode() == NC_NET_UDP, "net=udp selects the UDP tunnel");
    nc_net_start();
    check(nc_net_link(), "the UDP tunnel starts with both endpoints");
    if (!nc_net_link()) {
        close_socket(peer);
        return 1;
    }

    uint8_t out[60], in[64], buf[2048];
    for (size_t i = 0; i < sizeof(out); i++) {
        out[i] = (uint8_t)(i * 7 + 1);
    }
    for (size_t i = 0; i < sizeof(in); i++) {
        in[i] = (uint8_t)(i * 11 + 3);
    }
    nc_net_send(out, sizeof(out));
    int n = -1;
    struct sockaddr_in from;
    socklen_t from_len = sizeof(from);
    const double until = now() + 2000;
    while (now() < until && wait_readable(peer, 100)) {
        from_len = sizeof(from);
        n = (int)recvfrom(peer, (char *)buf, sizeof(buf), 0, (struct sockaddr *)&from, &from_len);
        if (n >= 0) {
            break;
        }
    }
    check(n == (int)sizeof(out) && memcmp(buf, out, sizeof(out)) == 0,
          "console frame reaches udpremote unchanged");
    check(n > 0 && from.sin_addr.s_addr == htonl(INADDR_LOOPBACK) &&
              ntohs(from.sin_port) == core_port,
          "console frame comes from udpbind");

    const struct sockaddr_in core = { .sin_family = AF_INET, .sin_port = htons((uint16_t)core_port),
                                      .sin_addr.s_addr = htonl(INADDR_LOOPBACK) };
    int stray_port = 0;
    const int stray = bind_ephemeral(&stray_port);
    if (stray >= 0) {
        sendto(stray, (const char *)out, sizeof(out), 0, (const struct sockaddr *)&core, sizeof(core));
        sleep_ms(200);
        check(nc_net_peek() == 0, "frames from another source are dropped");
        close_socket(stray);
    }

    uint8_t tiny[8] = { 0 };
    sendto(peer, (const char *)tiny, sizeof(tiny), 0, (const struct sockaddr *)&core, sizeof(core));
    sleep_ms(200);
    check(nc_net_peek() == 0, "frames shorter than an Ethernet header are dropped");

    sendto(peer, (const char *)in, sizeof(in), 0, (const struct sockaddr *)&core, sizeof(core));
    size_t got = 0;
    const double recv_until = now() + 2000;
    while (now() < recv_until) {
        nc_net_wait_rx(20000000);
        got = nc_net_recv(buf, sizeof(buf));
        if (got != 0) {
            break;
        }
    }
    check(got == sizeof(in) && memcmp(buf, in, sizeof(in)) == 0,
          "udpremote frame reaches the console unchanged");

    nc_net_run_stop();
    nc_net_run_end();
    check(!nc_net_link(), "the UDP tunnel stops with the run");
    close_socket(peer);
    failures = g_failed;
    printf("%s\n", failures ? "udptest FAILED" : "udptest passed");
    return failures ? 1 : 0;
}
