# Network play

Network play connects two XGrid instances over the internet. For Xbox titles it
makes their emulated consoles share one Ethernet segment, so the title's own
**System Link** menu finds the other console. For a Chihiro netboot image it
carries the **cabinet link** TCP stream through the lobby instead.

It is **not** Xbox Live, and it is not a deterministic lockstep mode. Each XGrid
runs its own machine at its own pace and exchanges the game's normal Ethernet
traffic. For Xbox Live through the community Insignia service, see
[Insignia mode](insignia.md); System Link and Insignia are mutually exclusive
per launch, and a System Link room ignores the Insignia profile.

## Requirements

- The same game on both computers. XGrid checks the XBE title ID, or the file
  name when the title ID cannot be read.
- A network-capable Xbox title with a **System Link** or **LAN** mode.
- The Xbox dashboard network setting on **Automatic** (DHCP). XGrid's local
  bridge provides DHCP, the gateway and the DNS address. A manually assigned
  address from an earlier setup can prevent the console from joining.
- The default lobby, `https://lobby.purelogiccode.com`, or another compatible
  lobby service.

A room holds one host and one joining peer: two players for System Link, or two
cabinets for a Chihiro link.

## Host a game

1. Select the game in the **Library**.
2. Open **Emulation > Network Play...** or press the toolbar's **Netplay**
   button.
3. Press **Create room**.
4. Share the six-character room code with the other player.
5. Press **Start network game**.

The game view shows the room code and the connection state in its header. The
host can start the game before the other player joins; the console waits in the
title's System Link screen.

## Join a game

1. Select the **same game** in the Library.
2. Open **Emulation > Network Play...**.
3. Enter the six-character code and press **Join room**.
4. Press **Start network game**.

The room's content id is checked before the join request, so a room for another
title is rejected without using the host's second slot. The room's emulator tag
and network-play protocol version are checked at the same point; a room from
another emulator or a newer protocol is refused with an update message instead of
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
  **Settings → System → Sega Chihiro** still supports two to four cabinets on a
  LAN.
- The game's own cabinet count and link ID must agree, as with the direct link.

The game view badge shows `Cabinet link connected (relay)` when the stream is up.
Stopping the game closes the room. See [Sega Chihiro](chihiro.md) for the game
and firmware requirements.

## What happens in the background

XGrid replaces the core's user-mode NAT with xemu's UDP Ethernet tunnel for that
launch:

- The core binds a loopback UDP port and sends raw Ethernet frames to the
  shell's local bridge.
- The bridge supplies DHCP, ARP and the virtual gateway. The host console is
  `10.77.0.100`; the joining console is `10.77.0.101`. The bridge's own address
  is `10.77.0.1`.
- The bridge wraps each Ethernet frame in a small XGrid header and sends it
  through the lobby's opaque UDP path.
- The lobby first tries a direct NAT punch. If no direct packet arrives within
  about three seconds, it switches to the lobby's UDP relay. The relay never
  inspects the Ethernet frames.

The game view badge reports **direct** or **relay** once traffic is flowing. The
**Activity** page logs the guest MAC, the DHCP lease and the first peer frame.

The dashboard's connection test may report that DNS or the internet is
unavailable. That is expected: the bridge is a private LAN for System Link, not
an internet gateway. System Link games still work.

## Lobby and transport settings

The **Lobby and transport** section of the Network Play dialog controls:

| Setting | Meaning |
| --- | --- |
| **Lobby address** | Base HTTP address of the lobby. The default is `https://lobby.purelogiccode.com`. |
| **Display name** | Name shown to the other player. |
| **Transport** | **Auto** tries a direct path first and falls back to the relay; **Direct only** never relays; **Relay only** uses the lobby relay immediately. |

The values are saved in `settings.json` when a network game starts.

## Stopping

Stopping the game closes the local bridge and ends the room. The host also asks
the lobby to close the room; the joining player leaves its slot. If XGrid cannot
reach the lobby while closing, the room expires on its own.

## Limitations

- **Two players or two cabinets.** The lobby prototype has two slots.
- **System Link, not Xbox Live.** Xbox Live through Insignia uses a normal
  launch with the **Xbox Live (Insignia)** profile, not a System Link room.
  Live-enabled titles show a **Live** badge and the Network Play dialog warns
  when a System Link launch overrides the Insignia profile. See
  [Insignia mode](insignia.md).
- **Three or four Chihiro cabinets stay on a LAN.** The direct cabinet-link
  settings under **Settings > System > Sega Chihiro** support them; the online
  form covers two cabinets.
- **Game support varies.** A game must expose a System Link/LAN mode and use the
  Xbox network stack.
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
| "protocol N, but this build uses protocol M" | Update XGrid on both computers so they use the same network-play protocol, or select a compatible lobby. |
| "The room belongs to the ... emulator" | The room is not an XGrid room; copy the code from the other XGrid player. |
| "Waiting for player 2" | The other player has not joined. Share the code; check the lobby address. |
| "Player 2 joined, waiting for game traffic" | The other console is in the room but the game has not sent network traffic yet. Open the title's System Link/LAN screen. |
| The game cannot find the other console | Set the Xbox dashboard network to **Automatic**, then reboot the game. Check the Activity log for `guest 10.77.0.10x configured`. |
| Direct never connects | Leave **Transport** on **Auto**, or choose **Relay only**. A restrictive NAT or firewall can block the direct path. |
| "Too many requests" | The lobby rate-limits room creation. Wait a minute and retry. |
| The game view still says "connecting" | Check the Activity log for `Network play: game traffic is arriving from the peer` and the lobby's health at `/healthz`. |
| A **Live** badge title shows a System Link warning | System Link rooms use the LAN bridge and do not apply the Insignia DNS profile. Stop the game and launch it normally with the **Xbox Live (Insignia)** profile for Xbox Live. See [Insignia mode](insignia.md). |

More: [Logs and diagnostics](diagnostics.md),
[Service endpoints](../reference/service-endpoints.md), and
[Privacy and data](../legal/privacy.md).
