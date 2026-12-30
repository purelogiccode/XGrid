# Network play

Network play connects XGrid instances over the internet. For Xbox titles it
makes their emulated consoles share one Ethernet segment, so the title's own
**System Link** menu finds up to four consoles. For a Chihiro netboot image it
carries the **cabinet link** TCP stream through the lobby instead.

It is **not** Xbox Live, and it is not a deterministic lockstep mode. Each XGrid
runs its own machine at its own pace and exchanges the game's normal Ethernet
traffic. For Xbox Live through the community Insignia service, see
[Insignia mode](insignia.md); System Link and Insignia are mutually exclusive
per launch, and a System Link room ignores the Insignia profile.

## Requirements

- The same game on every console. XGrid checks the XBE title ID, or the file
  name when the title ID cannot be read.
- A network-capable Xbox title with a **System Link** or **LAN** mode.
- The Xbox dashboard network setting on **Automatic** (DHCP). XGrid's local
  bridge provides DHCP, the gateway and the DNS address. A manually assigned
  address from an earlier setup can prevent the console from joining.
- The default lobby, `https://lobby.purelogiccode.com`, or another compatible
  lobby service.

A System Link room holds one host (console 1) and up to three joining consoles.
The host chooses whether the room has two, three or four console slots. Every
console also reports how many local players it contributes, from one to four.
A Chihiro cabinet-link room holds two cabinets.

## Host a game

1. Select the game in the **Library**.
2. Open **Emulation > Network Play...** or press the toolbar's **Netplay**
   button.
3. Choose **Consoles in room** (2 to 4) and **Players on this console** (1 to
   4), then press **Create room**.
4. Share the six-character room code with the other consoles.
5. Press **Start network game**.

The game view shows the room code and the connection state in its header. The
room card in the dialog lists each slot: the host, joined consoles, open slots,
ready state, local player count and transport. **Mark ready** reports readiness
to the other consoles; it is informational, so the host can still start before
every slot is occupied.

## Join a game

1. Select the **same game** in the Library.
2. Open **Emulation > Network Play...**.
3. Choose **Players on this console** (1 to 4), enter the six-character code
   and press **Join room**.
4. Press **Start network game**.

The room's content id is checked before the join request, so a room for another
title is rejected without using a room slot. The room's emulator tag and
network-play protocol version are checked at the same point; a room from another
emulator or a newer protocol is refused with an update message instead of
starting a session that would fail later.

## Chihiro cabinet link

When the selected game is a Chihiro netboot `.bin`, the same dialog becomes
**Chihiro Cabinet Link**. Host and join create or join a room exactly as above;
the room is then carried over the lobby's **TCP control relay** instead of the
UDP Ethernet bridge.

- Cabinet 1 is the host; cabinet 2 joins.
- Both cabinets need the same `.bin` and the Chihiro firmware configured.
- The shell gives the core a loopback TCP endpoint and pipes that stream through
  the lobby. The core still sees its normal point-to-point cabinet link.
- Online link supports two cabinets. The direct link under
  **Settings > System > Sega Chihiro** still supports two to four cabinets on a
  LAN.
- The game's own cabinet count and link ID must agree, as with the direct link.

The game view badge shows `Cabinet link connected (relay)` when the stream is up.
Stopping the game closes the room. See [Sega Chihiro](chihiro.md) for the game
and firmware requirements.

## What happens in the background

XGrid replaces the core's user-mode NAT with a UDP Ethernet tunnel for that
launch. The primary core uses xemu's UDP netdev; Core2 uses xbased's `net=udp`
backend (patch 0023, manifest feature `network-system-link`):

- The core binds a loopback UDP port and sends raw Ethernet frames to the
  shell's local bridge. Core2 receives only frames from the bridge endpoint and
  drops datagrams from other sources or with invalid frame lengths.
- The bridge supplies DHCP, ARP and the virtual gateway. Slot 1 (the host) is
  `10.77.0.100`; joining slots 2 to 4 are `10.77.0.101` to `10.77.0.103`. The
  bridge's own address is `10.77.0.1`.
- The bridge frames each Ethernet frame with its originating console slot and
  sends it through the lobby's opaque UDP path. Leaves send to the host; the
  host forwards traffic to the other consoles.
- Each console pair tries a direct NAT punch first, so different peers can use
  different paths. If a pair does not connect directly within about three
  seconds, it switches to the lobby's host-star UDP relay. The relay broadcasts
  host traffic to every registered leaf, and the host fans relayed frames out to
  every peer. Frames echoed back to their originating console are dropped.
- The relay never inspects the Ethernet frames.

The game view badge reports **direct** or **relay** once traffic is flowing.
The **Activity** page logs the guest MAC, the DHCP lease and the first peer
frame. Preparing the room also opens the lobby's WebSocket signaling channel so
the dialog can show joined slots, ready state, local player counts and transport;
if that channel is unavailable, the room can still start normally.

The dashboard's connection test may report that DNS or the internet is
unavailable. That is expected: the bridge is a private LAN for System Link, not
an internet gateway. System Link games still work.

## Lobby and transport settings

The **Lobby and transport** section of the Network Play dialog controls:

| Setting | Meaning |
| --- | --- |
| **Lobby address** | Base HTTP address of the lobby. The default is `https://lobby.purelogiccode.com`. |
| **Display name** | Name shown to the other consoles. |
| **Consoles in room** | Host choice for a System Link room: 2, 3 or 4 console slots. |
| **Players on this console** | Local players this console contributes, from 1 to 4. |
| **Transport** | **Auto** tries a direct path first and falls back to the relay; **Direct only** never relays; **Relay only** uses the lobby relay immediately. |

The values are saved in `settings.json` when a network game starts. The Chihiro
cabinet link uses two slots and hides the System Link console options.

## Direct LAN adapter and NAT forwarding

For Xbox System Link or Xbox Live on a real LAN, select **Settings > Network >
Network profile > LAN adapter (pcap)** and enter the host adapter's pcap device
name (for example `\Device\NPF_{...}` on Windows). The core then bridges the
guest NIC through that adapter instead of the core NAT; Windows needs Npcap and
Unix needs libpcap. With Core2 selected, the LAN profile is offered as **LAN
(UDP broadcast)** and uses xbased's UDP LAN backend without a pcap adapter
field. A System Link room overrides the profile for that launch; Core2 joins
System Link rooms when its manifest lists `network-system-link`.

Port forwarding under the same tab adds `host:guest:protocol` rules to the core
NAT, for example `3074:3074:udp; 80:80:tcp`. It applies to the **Default** and
**Xbox Live (Insignia)** profiles; the LAN adapter profile does not use the core
NAT. Core2 uses the same rules through xbased's libslirp NAT (up to 32 rules)
when its manifest lists `network-port-forward`.

## Stopping

Stopping the game closes the local bridge and ends the room. The host also asks
the lobby to close the room; joining consoles send their leave datagram and
release their UDP endpoint. If XGrid cannot reach the lobby while closing, the
room expires on its own.

## Limitations

- **Up to four consoles or two cabinets.** System Link rooms support two to four
  console slots. The online Chihiro cabinet link supports two cabinets; the
  direct LAN cabinet link supports two to four.
- **Join codes only.** The lobby contract exposes six-character join codes; it
  has no public room browser or friend-code directory.
- **Ready state is informational.** It is shown in the room card but does not
  block the host from starting early.
- **System Link, not Xbox Live.** Xbox Live through Insignia uses a normal
  launch with the **Xbox Live (Insignia)** profile, not a System Link room.
  Live-enabled titles show a **Live** badge and the Network Play dialog warns
  when a System Link launch overrides the Insignia profile. See
  [Insignia mode](insignia.md).
- **Three or four Chihiro cabinets stay on a LAN.** The direct cabinet-link
  settings under **Settings > System > Sega Chihiro** support them; the online
  form covers two cabinets.
- **Game support varies.** A game must expose a System Link/LAN mode and use the
  Xbox network stack, and its own lobby/LAN screen must support the selected
  console count.
- **The relay is bandwidth-limited by the VPS.** Direct paths avoid that cost;
  relay sessions are capped by the lobby's per-room limits.
- **The lobby is a prototype.** Rooms are in memory, the service may restart,
  and there is no account or moderation system.
- **The relay is not encrypted.** The join code is the room secret; do not reuse
  a code or share it publicly. The lobby sees players' public IP addresses and
  relayed packet sizes, but not the game data's meaning.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| "That room is for ... Select the same game" | Select the exact title the host used. Title IDs must match, or the file names when no title ID is available. |
| "protocol N, but this build uses protocol M" | Update XGrid on every console so they use the same network-play protocol, or select a compatible lobby. |
| "The room belongs to the ... emulator" | The room is not an XGrid room; copy the code from the other XGrid console. |
| "Waiting for other consoles" | No other console has registered in the room yet. Share the code; check the lobby address. |
| "Consoles joined, waiting for game traffic" | A console is in the room but the game has not sent network traffic yet. Open the title's System Link/LAN screen. |
| The game cannot find the other console | Set the Xbox dashboard network to **Automatic**, then reboot the game. Check the Activity log for `guest 10.77.0.10x configured`. |
| Direct never connects | Leave **Transport** on **Auto**, or choose **Relay only**. A restrictive NAT or firewall can block the direct path. |
| "Room status is unavailable" | The lobby WebSocket signaling channel could not connect; room traffic can still work. Check the lobby address and the lobby's `/healthz`. |
| "Too many requests" | The lobby rate-limits room creation. Wait a minute and retry. |
| The game view still says "connecting" | Check the Activity log for `Network play: game traffic is arriving from another console.` and the lobby's health at `/healthz`. |
| A **Live** badge title shows a System Link warning | System Link rooms use the LAN bridge and do not apply the Insignia DNS profile. Stop the game and launch it normally with the **Xbox Live (Insignia)** profile for Xbox Live. See [Insignia mode](insignia.md). |

More: [Logs and diagnostics](diagnostics.md),
[Service endpoints](../reference/service-endpoints.md), and
[Privacy and data](../legal/privacy.md).
