# 0023 - UDP tunnel network backend

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/net/udp.c`,
  `core/xbased/native/net/net.c`, `core/xbased/native/net/net.h`,
  `core/xbased/native/CMakeLists.txt`,
  `core/xbased/tests/native/net/udptest.c`
- Reason: xbased exposed NAT (libslirp), LAN broadcast, Kai and off network
  backends, but not xemu's loopback UDP Ethernet tunnel that the XGrid shell's
  System Link bridge speaks. Core2 therefore rejected System Link rooms.

## Change

- Added `NC_NET_UDP` (`net=udp`) and the `nc_net_udp` backend in
  `native/net/udp.c`. It binds `udpbind=IP:PORT`, sends every console frame as
  one UDP datagram to `udpremote=IP:PORT`, and delivers only datagrams from that
  remote endpoint with Ethernet frame lengths (14 to `NC_NET_FRAME_MAX` bytes).
  Frames from any other source, or with invalid lengths, are dropped.
- Added `udpbind`/`udpremote` parsing in `net.c` and the two endpoint fields to
  `NcNetConfig`; missing or invalid endpoints leave the NIC unlinked and are
  logged.
- Added `udptest`, a loopback host test that covers missing endpoints, both
  frame directions, source-address checking and malformed frame dropping; the
  CMake target is built by `scripts/build-native-xbased.ps1 -HostTests`.
- No new dependencies or license changes.
