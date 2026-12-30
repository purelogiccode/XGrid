# 0021 - NAT host port forwarding

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/net/net.h`,
  `core/xbased/native/net/net.c`, `core/xbased/native/net/nat.c`,
  `core/xbased/native/core/options.h`
- Reason: Core2 mapped the shell's Default and Insignia network profiles to
  xbased's libslirp NAT but had no way to receive the shell's
  `host:guest:protocol` NAT port-forward rules, so the Settings card was hidden
  and launch validation rejected rules for Core2.

## Change

- `NcNetConfig` holds up to 32 host-forward rules (`NcNetHostFwd`: host port,
  guest port, UDP/TCP). `net.c` parses repeatable `hostfwd=HOST:GUEST:PROTO`
  core options (the shell emits one per rule with `BuildCore2Arguments`),
  validating decimal ports 1-65535 and `tcp`/`udp`.
- `nat_init` applies every parsed rule with `slirp_add_hostfwd()` on
  `INADDR_ANY` after the libslirp instance is created, forwarding to the guest
  DHCP address (`10.0.2.15`); bind failures are logged and other rules still
  apply. The rules reset with the rest of `NcNetConfig` at the run's end.
- The xbased option list comment documents `hostfwd=`; no new dependencies or
  license changes.
