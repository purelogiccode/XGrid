/*
 * xbased native core - the UDP tunnel backend (net=udp): the console's
 * Ethernet frames in single UDP datagrams to and from one loopback peer (the
 * XGrid shell's System Link bridge, as xemu's UDP netdev carries them).
 *
 * udpbind=IP:PORT is the socket the core receives on; udpremote=IP:PORT is
 * the only peer whose datagrams are delivered. Frames from any other source
 * are dropped.
 */
#include "native/net/net.h"
#include "native/core/nc.h"

#include <arpa/inet.h>
#include <errno.h>
#include <netinet/in.h>
#include <poll.h>
#include <string.h>
#include <sys/socket.h>
#include <unistd.h>

#define UDP_RX_BURST 256

static struct {
    int fd;
    struct sockaddr_in remote;
    unsigned send_logged;               /* sends that failed, logged (the first few) */
} g_udp = { .fd = -1 };

static bool same_endpoint(const struct sockaddr_in *a, const struct sockaddr_in *b)
{
    return a->sin_family == b->sin_family && a->sin_addr.s_addr == b->sin_addr.s_addr &&
           a->sin_port == b->sin_port;
}

static bool udp_init(void)
{
    const NcNetConfig *c = nc_net_config();
    if (!c->udp_bind_port || !c->udp_remote_ip || !c->udp_remote_port) {
        nc_log("xbased-native-net", "udp: udpbind=IP:PORT and udpremote=IP:PORT are required");
        return false;
    }
    g_udp.fd = (int)socket(AF_INET, SOCK_DGRAM | SOCK_NONBLOCK | SOCK_CLOEXEC, 0);
    if (g_udp.fd < 0) {
        nc_log("xbased-native-net", "udp: socket: %s", strerror(nc_net_errno()));
        return false;
    }
    nc_net_nonblock(g_udp.fd);
    nc_net_udp_quiet(g_udp.fd);
    const int buf = 1 << 20;
    setsockopt(g_udp.fd, SOL_SOCKET, SO_RCVBUF, (const void *)&buf, sizeof(buf));
    setsockopt(g_udp.fd, SOL_SOCKET, SO_SNDBUF, (const void *)&buf, sizeof(buf));
    const struct sockaddr_in me = { .sin_family = AF_INET, .sin_port = htons(c->udp_bind_port),
                                    .sin_addr.s_addr = c->udp_bind_ip };
    if (bind(g_udp.fd, (const struct sockaddr *)&me, sizeof(me)) != 0) {
        nc_log("xbased-native-net", "udp: bind port %u: %s", c->udp_bind_port, strerror(nc_net_errno()));
        nc_net_close(g_udp.fd);
        g_udp.fd = -1;
        return false;
    }
    g_udp.remote = (struct sockaddr_in){ .sin_family = AF_INET, .sin_port = htons(c->udp_remote_port),
                                         .sin_addr.s_addr = c->udp_remote_ip };
    char a[INET_ADDRSTRLEN], b[INET_ADDRSTRLEN];
    inet_ntop(AF_INET, &me.sin_addr, a, sizeof(a));
    inet_ntop(AF_INET, &g_udp.remote.sin_addr, b, sizeof(b));
    nc_log("xbased-native-net", "udp: bound %s:%u, remote %s:%u", a, c->udp_bind_port, b,
           c->udp_remote_port);
    return true;
}

static void udp_input(const uint8_t *frame, size_t len)
{
    if (g_udp.fd < 0) {
        return;
    }
    if (sendto(g_udp.fd, (const void *)frame, len, 0, (const struct sockaddr *)&g_udp.remote,
               sizeof(g_udp.remote)) < 0 &&
        nc_net_errno() != EAGAIN) {
        if (g_udp.send_logged++ < 8) {
            nc_log("xbased-native-net", "udp: send: %s", strerror(nc_net_errno()));
        }
    }
}

static int udp_fill(struct pollfd *fds, int max, int *timeout_ms)
{
    (void)timeout_ms;
    if (g_udp.fd < 0 || max < 1) {
        return 0;
    }
    fds[0] = (struct pollfd){ .fd = g_udp.fd, .events = POLLIN };
    return 1;
}

static void udp_poll(struct pollfd *fds, int n)
{
    if (n < 1 || !(fds[0].revents & POLLIN)) {
        return;
    }
    uint8_t buf[NC_NET_FRAME_MAX + 64];
    for (unsigned i = 0; i < UDP_RX_BURST; i++) {
        struct sockaddr_in from;
        socklen_t fl = sizeof(from);
        const ssize_t r = recvfrom(g_udp.fd, (void *)buf, sizeof(buf), 0,
                                   (struct sockaddr *)&from, &fl);
        if (r < 0) {
            if (nc_net_errno() == ECONNRESET) {
                continue;               /* an ICMP error for an earlier datagram */
            }
            break;
        }
        if (!same_endpoint(&from, &g_udp.remote) || r < 14 || r > NC_NET_FRAME_MAX) {
            continue;
        }
        nc_net_deliver(buf, (size_t)r);
    }
}

static void udp_end(void)
{
    if (g_udp.fd >= 0) {
        nc_net_close(g_udp.fd);
    }
    memset(&g_udp, 0, sizeof(g_udp));
    g_udp.fd = -1;
}

const NcNetBackend nc_net_udp = {
    .name = "udp",
    .init = udp_init,
    .input = udp_input,
    .fill = udp_fill,
    .poll = udp_poll,
    .end = udp_end,
};
