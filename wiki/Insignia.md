# Insignia mode (Xbox Live)

Insignia is a community replacement for the discontinued original Xbox Live
service. XGrid can apply the Insignia network profile to a normal launch so the
guest receives the Insignia resolver through the core's NAT DHCP without
hand-editing dashboard DNS values. Insignia is an external service: XGrid does
not run it and never stores Xbox Live account credentials. Check
[insignia.live](https://insignia.live/) for the current supported-games list and
service status.

## Requirements

- A retail-compatible Xbox dashboard, currently `D:1.00.5960.01` (per Insignia).
- A working HDD/BIOS image and internet connection.
- A title on the current Insignia supported-games list. XGrid embeds a
  216-title snapshot for the **Live** badge; the live list is authoritative.
- An Insignia account/gamertag created through the dashboard setup flow.

## Enable the profile

1. Open **Settings → Network**.
2. Choose **Xbox Live (Insignia)** as the network profile.
3. Keep the defaults or enter resolvers:
   - **Primary DNS resolver:** `46.101.64.175`.
   - **Secondary DNS resolver:** `8.8.8.8` or `1.1.1.1` (public fallback).
4. Press **Test Insignia connection**, then **Save settings**.
5. Launch a supported title normally. A **Live** badge marks known Xbox Live
   titles in the Library and Game info panel.

The next launch uses the core user-mode NAT with DHCP `10.0.2.15/24`, gateway
`10.0.2.2` and the configured primary resolver as guest DNS. `xemu.toml` gets
`[net] enable = true`, `backend = 'nat'` and `[net.nat] dns = '46.101.64.175'`;
the core gives that resolver to the guest by DHCP and forwards DNS to it
directly. Keep the dashboard DNS on **Automatic** so DHCP supplies it, or enter
the same primary/secondary values manually.

## Account flow

1. Press **Open Insignia account page** under **Settings → Network** (or visit
   <https://insignia.live/connect/xbox>).
2. Follow Insignia's setup: confirm the dashboard, register the Xbox, request
   the email subscription code and create the gamertag on the dashboard.
3. Clear any old manual dashboard DNS so **Automatic** receives the XGrid NAT
   resolver (or enter the same values manually).
4. Run the dashboard connection test, then open a supported title's Xbox Live
   mode.

The dashboard's legacy card form is a validation step; Insignia is free and
supplies test card details. Never enter real payment details. XGrid never sees
or stores your Insignia email, code, gamertag or password.

## Connectivity test

- **Guest DHCP** — profile state, System Link override and the NAT
  address/gateway/DNS the guest receives.
- **DNS** — sends a real UDP query for `as.xboxlive.com` to the primary resolver,
  falls back to the secondary, and reports the resolved address.
- **TCP** — connects to the resolved address on port 80, 443 or 3074.

If DNS times out, check the network and resolver values and whether your ISP
hijacks custom DNS; Insignia's local `insigniaDNS` resolver can be used as the
primary value when needed.

## Live badge and System Link

The **Live** badge marks titles in XGrid's embedded 216-title Insignia snapshot
(matched by XBE title ID first, then normalized name). The live list can change.

**System Link and Insignia are mutually exclusive per launch.** A System Link
room uses the local LAN bridge and ignores the Insignia profile. The Network
Play dialog warns for Live-enabled titles, the game view warns while such a
title runs under System Link, and the launch log records the System Link
profile. Stop the game and launch it normally with the Insignia profile to use
Xbox Live.

## Troubleshooting

| Symptom | Fix |
| --- | --- |
| Insignia mode is off | Select **Xbox Live (Insignia)** under **Settings → Network**, save and restart the game. |
| System Link warning | Stop the game, leave the room and launch normally with the Insignia profile. |
| Invalid IPv4 message | Both resolvers must be IPv4 literals such as `46.101.64.175` and `8.8.8.8`. |
| DNS test times out | Check internet/resolver and DNS hijacking; use local `insigniaDNS` if needed. |
| TCP test fails | Firewall/network blocks the resolved address on 80/443/3074. |
| Dashboard test fails | Confirm dashboard `D:1.00.5960.01`, DNS values and Insignia registration. |
| Game cannot connect | Check the current Insignia supported-games list and region/dashboard. |

See also [Network play](Network-Play), [Privacy](Privacy) and
[Troubleshooting](Troubleshooting).

Full page: [Insignia mode](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/insignia.md).
