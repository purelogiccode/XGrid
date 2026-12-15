# Network play

Network play connects two XGrid instances. For Xbox titles their emulated
consoles share one Ethernet segment, so the game's **System Link** menu finds the
other console. For a Chihiro netboot image the **cabinet link** TCP stream is
carried through the lobby's relay instead. It is not Xbox Live and it is not a
deterministic lockstep mode. Xbox Live through Insignia is a separate normal
launch profile; see [Insignia mode](Insignia). System Link and Insignia are
mutually exclusive per launch, and a System Link room ignores the Insignia DNS
profile.

## Requirements

- The same game on both computers (title ID, or file name when the title has no
  readable ID).
- A title with a System Link/LAN mode.
- The Xbox dashboard network setting on **Automatic**. The local bridge supplies
  DHCP, the gateway and DNS.
- The default lobby, `https://lobby.purelogiccode.com`, or another compatible
  service.

Two players per room for System Link, or two cabinets for a Chihiro link.

## Host

1. Select the game in **Library**.
2. Open **Emulation > Network Play...** or the toolbar's **Netplay** button.
3. Press **Create room** and share the six-character code.
4. Press **Start network game**.

The game view header shows the room code and the connection path. The host may
start before the other player joins.

## Join

1. Select the same game.
2. Open **Emulation > Network Play...**.
3. Enter the code and press **Join room**.
4. Press **Start network game**.

The room's game is checked before the join request, so a mismatch does not use
the second slot. The room's emulator tag and protocol version are checked at the
same point; another emulator or a newer protocol is refused with a clear message.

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

For a network launch XGrid writes xemu's UDP Ethernet tunnel instead of the
core's NAT. A local bridge:

- supplies DHCP and ARP on `10.77.0.0/24` (host `.100`, join `.101`, gateway
  `.1`);
- wraps each Ethernet frame and sends it through the lobby;
- tries a direct NAT punch first and falls back to the lobby's UDP relay.

The lobby stores rooms and relays opaque datagrams. It does not inspect the
Ethernet frames or receive game images, BIOS files or save states. The dashboard
connection test may report DNS or internet unavailable; the bridge is a private
LAN for System Link, not a gateway.



## Settings

The **Lobby and transport** section of the dialog controls the lobby address,
display name and transport:

- **Auto** - direct first, relay fallback.
- **Direct only** - never relay.
- **Relay only** - use the lobby relay immediately.

Values are saved in `settings.json` when the game starts.

## Stopping and limits

Stopping the game ends the room. The host asks the lobby to close it; the join
leaves its slot. Rooms expire on their own if the lobby cannot be reached.

- Two players or two cabinets per room.
- No Xbox Live in this mode; use the **Xbox Live (Insignia)** profile for a
  normal launch instead. Live-badge titles warn when a System Link room is
  selected, and the game view warns while they run under System Link.
- Three- or four-cabinet Chihiro links remain under **Settings > System > Sega
  Chihiro** (LAN/direct only).
- Game support varies.
- The relay is a prototype and is not encrypted; the join code is the room
  secret.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Room is for another game | Select the exact title the host used. |
| Room speaks a newer protocol | Update XGrid on both computers, or select a compatible lobby. |
| Room belongs to another emulator | Copy the code from the other XGrid player. |
| Waiting for player 2 | Share the code; check the lobby address. |
| Player 2 joined, waiting for game traffic | Open the game's System Link/LAN screen. |
| Game cannot find the other console | Set the dashboard network to Automatic and reboot the game. Check the Activity log for the DHCP lease. |
| Direct never connects | Keep **Auto** or choose **Relay only**. |
| Too many requests | The lobby rate-limits room creation; wait a minute. |

See also [Privacy](Privacy) and [Diagnostics](Diagnostics).
