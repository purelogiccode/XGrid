# Insignia mode (Xbox Live)

Insignia is a community replacement for the discontinued original Xbox Live
service. XGrid can apply the Insignia network profile to a normal launch so the
guest receives the Insignia resolver through the core's NAT DHCP, without
hand-editing DNS values in the Xbox dashboard on every launch.

Insignia is an external service. XGrid does not operate it, does not create
Xbox Live accounts and never stores account credentials. Check the current
supported-games list and service status at
[insignia.live](https://insignia.live/).

## Requirements

- A retail-compatible Xbox dashboard, currently `D:1.00.5960.01` as documented
  by Insignia. Debug/devkit builds and debug games are outside the supported
  configuration.
- A working HDD/BIOS image and an internet connection.
- A title on Insignia's current supported-games list. XGrid embeds a 216-title
  snapshot for the **Live** badge; the live list on the Insignia site is
  authoritative.
- An Insignia account and gamertag created through the Insignia setup flow on
  the Xbox dashboard. See [Account flow](#account-flow).

## Enable the profile

1. Open **Settings → Network**.
2. Set **Network profile** to **Xbox Live (Insignia)**.
3. Leave the defaults or enter your resolvers:
   - **Primary DNS resolver:** `46.101.64.175` (Insignia's resolver).
   - **Secondary DNS resolver:** `8.8.8.8` or `1.1.1.1` (public fallback for
     manual dashboard setup).
4. Press **Test Insignia connection** to check the profile and reachability,
   then **Save settings**.
5. Launch the title normally from the Library. A title with a known Xbox Live
   mode shows a **Live** badge in the Library and Game info panel.

The next launch uses the core's user-mode NAT with DHCP `10.0.2.15/24`, gateway
`10.0.2.2` and the configured primary resolver as the guest DNS server. The
generated `xemu.toml` contains `[net] enable = true`, `backend = 'nat'` and
`[net.nat] dns = '46.101.64.175'`. The core gives that resolver to the guest by
DHCP and forwards DNS to it directly instead of using the host resolver. The
secondary resolver is stored as the public fallback for manual dashboard setup;
setting the dashboard DNS to **Automatic** is recommended so it receives the
profile's primary resolver from DHCP.

## Account flow

1. Open **Settings → Network** and press **Open Insignia account page** (or
   visit <https://insignia.live/connect/xbox>).
2. Follow Insignia's setup instructions: confirm the dashboard version, run the
   Insignia Setup Assistant or register the Xbox, request the email subscription
   code, and create the gamertag on the dashboard.
3. In the Xbox dashboard network settings, use **Automatic** so XGrid's NAT DHCP
   supplies the Insignia resolver. If the dashboard previously had manual DNS
   values, clear them or set the same primary/secondary values.
4. Run the dashboard connection test, then launch a supported title and choose
   its Xbox Live mode.

The legacy card form is part of the dashboard signup; Insignia is free and its
setup flow supplies test card details. Never enter real payment details there.
XGrid never sees or stores your Insignia email, subscription code, gamertag or
password.

## Connectivity test

The **Test Insignia connection** button reports three lines:

| Line | Meaning |
| --- | --- |
| **Guest DHCP** | Whether the Insignia profile is selected, whether System Link is overriding it, and the NAT address/gateway/DNS that the guest receives on the next or current launch. |
| **DNS** | Sends a real UDP DNS query for `as.xboxlive.com` to the primary resolver, falls back to the secondary if needed, and reports the resolved address. |
| **TCP** | Connects to the resolved address on port 80, 443 or 3074 and reports the reachable endpoint. |

The probe runs on the host without starting a console. If the DNS query times
out or returns no answer, check your internet connection, resolver values and
DNS hijacking (some ISPs intercept custom DNS). Insignia's local `insigniaDNS`
workaround can be used as the primary resolver value when direct resolution is
blocked.

## Live badge and System Link warning

- The **Live** badge appears on Library cards/rows and in **Game info** for the
  216 titles in XGrid's embedded Insignia snapshot. The live Insignia list can
  add or change titles; matching uses the XBE title ID first and a normalized
  title name second.
- **System Link and Insignia are mutually exclusive per launch.** Opening
  **Emulation → Network Play...** for a Live-enabled title shows a warning that
  the System Link room uses the local LAN bridge and does not apply the Insignia
  DNS profile. The game view also warns while such a title is running in a
  System Link room, and the launch log records the System Link profile instead
  of Insignia.
- To use Xbox Live, stop the System Link game and launch it normally from the
  Library with the **Xbox Live (Insignia)** profile selected.

The active launch's network profile is recorded in `xemu/xgrid-crash.json`
through the launch summary and in the Activity log (`network insignia (DNS
...)`, `network systemLink` or `network default`).

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Insignia mode is off | Select **Xbox Live (Insignia)** under **Settings → Network** and save; a running game keeps the profile it launched with, so restart it. |
| Warning says System Link is active | Stop the game, leave the System Link room, and launch the title normally with the Insignia profile. System Link rooms intentionally ignore the Insignia profile. |
| Test says "Enter valid IPv4 addresses" | Primary and secondary must both be IPv4 literals such as `46.101.64.175` and `8.8.8.8`. |
| DNS line times out | Check the internet connection and the primary resolver value. If Insignia Setup Assistant reports DNS hijacking, use the local `insigniaDNS` resolver as the primary. |
| TCP line fails after DNS succeeds | A firewall or network blocks the resolved address on ports 80, 443 and 3074; try another network. |
| Dashboard connection test fails | Confirm the dashboard version (`D:1.00.5960.01`), **Automatic** DNS or the correct primary/secondary values, and complete Insignia registration first. |
| Game says it cannot connect | Confirm the title is on the current Insignia supported-games list and uses the correct region/dashboard path. |
| Dashboard setup asks for a subscription code | Request the code at the Insignia account page with the same email you use during dashboard signup. |

See also [Network play](network-play.md) for the separate two-player System
Link bridge, [Privacy and data](../legal/privacy.md) and
[Troubleshooting](../reference/troubleshooting.md).
