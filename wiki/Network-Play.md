# Network play

Network play connects up to four XGrid instances over the internet. For Xbox
titles their emulated consoles share one Ethernet segment, so the game's
**System Link** menu finds the other consoles. For a Chihiro netboot image the
**cabinet link** TCP stream is carried through the lobby's relay instead.

It is not Xbox Live and it is not a deterministic lockstep mode. Xbox Live
through Insignia is a separate normal launch profile; see
[Insignia mode](Insignia). System Link and Insignia are mutually exclusive per
launch, and a System Link room ignores the Insignia DNS profile.

## Requirements

- The same game on every console (title ID, or file name when the title has no
  readable ID).
- A title with a System Link/LAN mode.
- The Xbox dashboard network setting on **Automatic**. The local bridge supplies
  DHCP, the gateway and DNS.
- The default lobby, `https://lobby.purelogiccode.com`, or another compatible
  service.

A System Link room holds one host and up to three joining consoles; the host
chooses 2, 3 or 4 console slots. Each console also reports 1 to 4 local players.
A Chihiro cabinet-link room holds two cabinets.

## Host

1. Select the game in **Library**.
2. Open **Emulation > Network Play...** or the toolbar's **Netplay** button.
3. Choose **Consoles in room** (2 to 4) and **Players on this console** (1 to
   4), press **Create room** and share the six-character code.
4. Press **Start network game**.

The room card lists each slot with its host/joined state, ready state, local
player count and transport. The host may start before every slot is occupied.
The game view header shows the room code and the connection path.

## Join

1. Select the same game.
2. Open **Emulation > Network Play...**.
3. Choose **Players on this console** (1 to 4), enter the code and press
   **Join room**.
4. Press **Start network game**.

The room's game is checked before the join request, so a mismatch does not use a
room slot. The room's emulator tag and protocol version are checked at the same
point; another emulator or a newer protocol is refused with a clear message.

## Chihiro cabinet link

A Chihiro `.bin` makes the same dialog open as **Chihiro Cabinet Link**. Host and
join use the same room codes, but the shell gives the core a loopback TCP
endpoint and pipes it through the lobby's TCP relay.

- Cabinet 1 is the host; cabinet 2 joins.
- Both need the same netboot image and the Chihiro firmware.
- Online link supports two cabinets; the direct LAN link still supports two to
  four.

Stopping the game closes the cabinet-link room.

## How it works

For a network launch XGrid replaces the core's NAT with a UDP Ethernet tunnel:
the primary core uses xemu's UDP netdev and Core2 uses xbased's `net=udp`
backend (manifest feature `network-system-link`). A local bridge:

- supplies DHCP and ARP on `10.77.0.0/24`: host slot 1 is `.100`, joining slots
  2 to 4 are `.101`-`.103`, gateway `.1`;
- frames each Ethernet frame with its originating console slot and sends it
  through the lobby;
- punches a direct NAT path per console pair and falls back to the lobby's
  host-star UDP relay when a pair cannot connect directly;
- fans relayed frames out to every peer and drops frames echoed to their
  originating console.

The lobby stores rooms, exchanges host/leaf endpoints, carries WebSocket room
presence and relays opaque datagrams. It does not inspect Ethernet frames or
receive game images, BIOS files or save states. The dashboard connection test
may report DNS or internet unavailable; the bridge is a private LAN for System
Link, not a gateway.

## Settings

The **Lobby and transport** section of the dialog controls the lobby address,
display name, console options and transport:

- **Consoles in room** - host System Link room size, 2 to 4 console slots.
- **Players on this console** - local players contributed by this console, 1 to
  4.
- **Auto** - direct first, relay fallback per pair.
- **Direct only** - never relay.
- **Relay only** - use the lobby relay immediately.

Values are saved in `settings.json` when the game starts. The Chihiro cabinet
link uses two slots and hides the console options.

**Settings → Network** also has a **LAN adapter (pcap)** profile for direct host
adapter play (Npcap on Windows, libpcap on Unix) and semicolon-separated
`host:guest:protocol` **NAT port forwarding** rules for the Default and Insignia
profiles. With Core2 selected, the LAN profile appears as **LAN (UDP
broadcast)** and uses xbased's UDP LAN backend without a pcap adapter field, and
the port-forward rules use xbased's libslirp NAT when its manifest lists
`network-port-forward` (up to 32 rules). A System Link room overrides the
selected profile for its launch; Core2 supports System Link rooms when its
manifest lists `network-system-link`.

## Stopping and limits

Stopping the game ends the room. The host asks the lobby to close it; joining
consoles send a leave datagram and release their UDP endpoint. Rooms expire on
their own if the lobby cannot be reached.

- Up to four consoles per System Link room, or two cabinets for the online
  Chihiro link.
- Join codes only: the lobby contract has no public room browser or friend-code
  directory.
- Ready state is informational; the host can start early.
- No Xbox Live in this mode; use the **Xbox Live (Insignia)** profile for a
  normal launch instead. Live-badge titles warn when a System Link room is
  selected, and the game view warns while they run under System Link.
- Three- or four-cabinet Chihiro links remain under **Settings > System > Sega
  Chihiro** (LAN/direct only).
- Game support and each title's LAN player count vary.
- The relay is a prototype and is not encrypted; the join code is the room
  secret.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Room is for another game | Select the exact title the host used. |
| Room speaks a newer protocol | Update XGrid on every console, or select a compatible lobby. |
| Room belongs to another emulator | Copy the code from the other XGrid console. |
| Waiting for other consoles | Share the code; check the lobby address. |
| Consoles joined, waiting for game traffic | Open the game's System Link/LAN screen. |
| Room status is unavailable | Check the lobby address and `/healthz`; traffic may still work. |
| Game cannot find the other console | Set the dashboard network to Automatic and reboot the game. Check the Activity log for the DHCP lease. |
| Direct never connects | Keep **Auto** or choose **Relay only**. |
| Too many requests | The lobby rate-limits room creation; wait a minute. |

See also [Privacy](Privacy) and [Diagnostics](Diagnostics).
