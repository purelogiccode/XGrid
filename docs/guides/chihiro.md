# Sega Chihiro

XGrid includes the Sega Chihiro machine from the xemu Chihiro lineage. A Chihiro
is an Xbox with a media board, a DIMM and an arcade baseboard: the same CPU and
NV2A, but it boots SEGABOOT from its own flash, loads a game image into DIMM RAM,
and talks to JVS, card readers and drive boards instead of a DVD drive.

The secondary xbased core (Core2) does not support the Sega Chihiro machine.
Select the primary core for Chihiro launches; selecting Core2 rejects a Chihiro
launch with a clear message before the core starts.

> **Netboot images and direct GD-ROM sources.** XGrid boots Chihiro **`.bin`
> netboot images** (raw FATX images). It can also launch a Redump `.cue`/`.bin`
> set, MAME `.chd`, ZIP or `XBOXOG - Chihiro` ISO from **File → Open Chihiro
> GD-ROM...**; the primary core reads the source directly into the DIMM without
> a converted cache. A GD-ROM needs the game's MAME key ZIP, which XGrid asks
> for once and remembers. Standalone conversion remains in **Settings → System
> → Sega Chihiro**.

## What XGrid boots

A downloaded Chihiro set often mixes firmware, pre-converted netboot images and
GD-ROM sources. Netboot images belong in the Library; GD-ROM sources launch from
**File → Open Chihiro GD-ROM...**.

| File or folder | What it is | Launch directly? |
| --- | --- | --- |
| `Netboot\*.bin` | Pre-converted XBOXOG netboot images | **Yes**, from the Library |
| `Netboot\Redump\*.bin` | Pre-converted Redump netboot images | **Yes**, from the Library |
| Root `* (XBOXOG) ...iso` | Decrypted Xbox-format Chihiro ISO | **Yes**, with **File → Open Chihiro GD-ROM...** |
| Root `*.zip` with cue/bin tracks | Redump GD-ROM source | **Yes**, with **File → Open Chihiro GD-ROM...** and the key |
| `.cue` and its `.bin` tracks | Extracted Redump GD-ROM source | **Yes**, with **File → Open Chihiro GD-ROM...** and the key |
| MAME `.chd` | GD-ROM source | **Yes**, with **File → Open Chihiro GD-ROM...** and the key |
| `Firmware\*.bin` | Chihiro BIOS, media board and board EEPROMs | No; select the folder as firmware |
| `*Firmware Koushin*.zip` | Chihiro firmware update disc | No; not a game |
| `.torrent`, thumbnail and cover files | Metadata | No |

A netboot game image starts with the ASCII bytes `FATX` and is normally 128, 256,
512 or 1024 MiB in size. A `.bin` inside the firmware folder is firmware, not a
game. Do not add the whole archive root to the Library if it also contains large
ISO/ZIP sources; add the `Netboot` folder instead.

### Recommended setup from an archive set

1. Point **Settings → System → Sega Chihiro → firmware folder** at the `Firmware`
   folder containing the five required files. Add `ver1305.bin` for network
   titles and linked cabinets.
2. Add the set's `Netboot` folder to **Settings → Library**. Subfolders are
   scanned, so `Netboot\Redump` appears automatically.
3. Prefer the `Netboot\Redump` `.bin` when the same title exists in both forms.
   The XBOXOG `.bin` is an alternative conversion of the same game.
4. Launch a netboot `.bin` from the Library, or use **File → Open Chihiro
   GD-ROM...** for a root ISO, ZIP, cue/bin set or CHD. The first GD-ROM launch
   reads the game's small MAME key ZIP; the XBOXOG ISO needs no key.
5. A `.bin` or a source opened through **File → Open Chihiro GD-ROM...** selects
   the Chihiro machine for that launch even if **Enable Chihiro** is off.

## Firmware

The Chihiro needs the machine's own firmware. XGrid ships none of it. Put these
files in one folder:

| File | Size | What it is |
| --- | --- | --- |
| `chihiro_xbox_bios.bin` | 512 KB | The Chihiro Xbox BIOS (MAME's `chihiro` set). |
| `fpr21042_m29w160et.bin` | 2 MB | The media-board flash with SEGABOOT. |
| `ic10_g24lc64.bin` | 8 KB | The QC board's EEPROM. |
| `ic11_24lc024.bin` | 128 bytes | The baseboard's EEPROM (cabinet settings and saves). |
| `pc20_g24lc64.bin` | 8 KB | The SC board's EEPROM. |
| `ver1305.bin` | 1 MiB | Optional network-board firmware (Au1500/VxWorks). |

The network firmware is not needed by the gun and driving games, but network
titles check its version: MJ2 requires 12.06, MJ3 13.05, OutRun 2 SP 11.01 and
Gundam 12.09 or later. Without it the board reports 3.17 and those titles stop
with their firmware-version error. `ver1305.bin` comes from a Chihiro firmware
update disc, not from the MAME ROM set.

## Setup

1. Open **Settings → System → Sega Chihiro**.
2. Choose the folder with the five required firmware files. Add `ver1305.bin` if
   you have it.
3. Turn **Enable Chihiro** on if you want every launch to use the Chihiro.
   Launching a `.bin` image selects it for that launch even when this is off.
4. Add the folder with your netboot images in **Settings → Library**.
5. In **Library**, set **Platform** to **Chihiro** (or leave it on **All
   platforms**) and double-click the `.bin`.

A Chihiro launch uses the Chihiro BIOS, 128 MB of guest RAM and no Xbox hard
disk. The shell writes `default_machine = 'chihiro'` and the `[chihiro.roms]`
paths into the generated `xemu.toml`. Xbox gamepad auto-binding is disabled for
Chihiro launches: the cabinet reads its controls through JVS, and a pad claiming
the same USB bus can stop the cabinet devices from starting. This does not disable
Chihiro gamepad input: the cabinet input path reads the SDL gamepad directly and
does not attach it as an Xbox USB pad.

## Linked cabinets and network play

A two-cabinet link can run directly on a LAN (**Settings → System → Sega
Chihiro**) or through the lobby (**Emulation → Network Play...** with a Chihiro
`.bin` selected). Both forms carry the same Chihiro network-board Ethernet; the
lobby form puts the TCP stream through the lobby's relay. See
[Online cabinet link](#online-cabinet-link) below.

## Library and covers

Chihiro and Xbox images share one Library, one search, one favorites list and
one play-time history. The **Platform** list at the top of the Library filters it:

- **All platforms** shows both machines.
- **Xbox** hides Chihiro netboot images.
- **Chihiro** shows only FATX netboot `.bin` images.

Chihiro cards carry a **Chihiro** badge. Chihiro `.bin` entries use the
**Chihiro covers folder** under **Settings  Library  Cover art**. Empty
auto-detects a `Sega Chiriro` or `Sega Chihiro` folder beside the Xbox covers
folder, then reuses the shared folder. The same online catalog is used after
local matching. Chihiro-only titles may have no online cover and use the local
cover file.

## Cabinet settings

**Settings → System → Sega Chihiro** also controls the cabinet:

- **Free play** lets Start begin a game without inserting a coin.
- **Region** chooses Auto, Japan, USA or Export. A game that stops with `Error
  05` may need another region. The console EEPROM profile, including video and
  audio flags such as Dolby Surround/AC-3, is applied to the generated
  `<data>/xemu/chihiro_eeprom.bin` on each launch.
- **DIMM size** defaults to Auto. Gundam Battle Operating Simulator needs
  1024 MB; other titles use 128 to 512 MB.
- **Media board** defaults to Auto. Early Crazy Taxi High Roller and House of the
  Dead III cabinets are Type 1; most others are Type 3.
- **Gamepad** chooses the pad for each player, the steering and player-2 aim
  dead zones, the analog trigger threshold and the cabinet button map. See
  [Chihiro controls](chihiro-controls.md).
- **Force feedback** sends the drive board's forces to a force-feedback wheel,
  or the first gamepad's rumble when no wheel is found. See
  [Chihiro controls](chihiro-controls.md) for the wheel and feedback options.

## Linked cabinets

Ollie King, OutRun 2, OutRun 2 SP and Maximum Tune support two to four linked
cabinets. XGrid bridges the Chihiro network board's Ethernet between instances
over TCP; each instance runs its own game.

1. Give every instance its own data folder (`--data-dir` or a separate portable
   copy).
2. Start cabinet 1 first. In **Settings → System → Sega Chihiro**, turn **Link
   cabinets** on and choose the same **Cabinets** count everywhere.
3. Cabinet 1 leaves **Host address** empty and listens. Cabinets 2 to 4 enter
   cabinet 1's LAN address (`127.0.0.1` when both run on one PC) and their own
   **This cabinet** number.
4. Put `ver1305.bin` in the firmware folder.
5. Launch the same game in each instance.

The host listens on TCP 9100 plus each other cabinet's number (9102, 9103 and
9104). The games show **CONNECTION WAS ESTABLISHED** when the link is up. Save
states are disabled while the link runs, because the other cabinets would not
come back with a snapshot. MJ2/MJ3 are network mahjong games with their own
server; the cabinet link is not a substitute for it.

XGrid writes the cabinet count and 1-based cabinet number into the backup of
Ollie King, OutRun 2, OutRun 2 SP and Maximum Tune. If a game still reports that
its **GAME ASSIGNMENTS** differ from the link, set the count and link ID in the
game's test menu once; the link cannot form while they disagree.

Four OutRun 2 instances on one PC have been validated: the host listens on 9102,
9103 and 9104, each client connects to its own port, and the game reports cabinet
1 of 4 through cabinet 4 of 4.

Allow TCP 9102-9104 through the host firewall. Each instance needs its own data
folder so card files, EEPROMs and snapshots do not collide.

### Online cabinet link

Two cabinets can link over the internet through the same lobby used by Xbox
System Link:

1. Put the same Chihiro netboot image in both Libraries and select it.
2. Open **Emulation  Network Play...**. The dialog switches to **Chihiro
   Cabinet Link**.
3. Cabinet 1 presses **Create room**; cabinet 2 enters the six-character code
   and presses **Join room**.
4. Both press **Start cabinet link**.

The shell starts a loopback TCP endpoint for the core's Chihiro link and pipes
that stream through the lobby's TCP relay. The lobby only sees opaque bytes. The
online form supports **two cabinets**; the direct settings still support two to
four on a LAN. Both cabinets need the Chihiro firmware configured and the same
`.bin`; the game's own cabinet count and link ID must agree.

The room is closed when the game stops. If the relay cannot connect, the
Activity log reports it and the game keeps running without a linked cabinet.

## Direct GD-ROM launch

**File → Open Chihiro GD-ROM...** launches a GD-ROM source without a manual
conversion step:

1. Choose a `.cue`, `.chd`, `.zip`, `XBOXOG - Chihiro` `.iso` or a FATX `.bin`.
   A ZIP may contain a cue/bin set, a CHD or an XBOXOG ISO.
2. A Redump cue/bin set, CHD or ZIP also needs the game's small MAME key ZIP.
   Pick it once; XGrid remembers the key for that source. An XBOXOG ISO needs
   no key.
3. The primary core reads the original source directly into the DIMM on every
   launch: it decrypts the FATX image named by the key, or builds the FATX tree
   from an XBOXOG ISO in memory. No converted image is written to the data
   folder.
4. The source and key are never modified, and no key, firmware or game data is
   bundled with XGrid.

Standalone conversion is still available in **Settings → System → Sega Chihiro
→ Convert ISO...** and **Convert GD-ROM...**, and through the CLI below.

## Converting an Xbox-format Chihiro ISO

Some homebrew Chihiro conversions (the `XBOXOG - Chihiro` style ISOs) are Xbox
XISOs that already contain the decrypted Chihiro file tree: `boot.id`, the game
executable and the `media` folder. XGrid can turn one into a netboot image
without a key:

- **Settings → System → Sega Chihiro → Convert ISO...**, or
- the CLI:

```text
XGrid.Cli.exe chihiro-netboot --image "Ghost Squad (XBOXOG).iso" --out "ghost-squad.bin"
```

The converter writes a 128/256/512/1024 MiB FATX image (the game area is the
DIMM size less the 16 MiB media-board system area). It maps a `boot.id` name such
as `\vsg.xbe` to the `vsg.xbe.bak` or `default.xbe` file when the patched ISO
renamed the executable. The output `.bin` is ready for the Library.

## Converting a GD-ROM

The Redump cue/bin sets and MAME CHD sets are raw GD-ROM dumps. Direct launch
reads them in the core with the same format handling. To write a standalone
`.bin` yourself, XGrid converts either form:

1. For a Redump set, extract the `.cue` and its `.bin` tracks into one folder.
   A MAME `.chd` is read directly.
2. Get the game's small MAME `.zip` (the security key).
3. Choose **Settings → System → Sega Chihiro → Convert GD-ROM...** and pick the
   `.cue` or `.chd`, the key `.zip`, and then the output `.bin`.
4. Put the `.bin` in an XGrid library folder and launch it.

The CLI does the same:

```text
XGrid.Cli.exe chihiro-redump --disc "House of the Dead 3, The (World).cue" --key hotd3.zip --out hotd3.bin
XGrid.Cli.exe chihiro-redump --disc "G:\MAME\MAME CHDs\hotd3\gdx-0001.chd" --key hotd3.zip --out hotd3.bin
```

`--cue` is accepted as an alias for `--disc`. The converter reads the high-density
track directly from the cue/bin track or the CHD and accepts both 80-byte `.data`
keys and 16 KB `.pic` keys. It reads the loader named by the key, then decrypts
the FATX image that loader names. The output image keeps the game's FATX name
(such as `VSG.BIN`); rename the catalogued `.bin` only for your own library
organization.

The small key sets used by this collection are `hotd3.zip`, `outr2.zip`,
`vcop3.zip`, `ghostsqu.zip`, `crtaxihr.zip`, `wangmid.zip`, `wangmid2.zip`,
`ollie.zip`, `mj2.zip`, `mj3.zip` and `mj3evo.zip`.

XGrid does not bundle game keys, firmware, GD-ROM data or game images. The
converter's format and DES byte-swap scheme follow the MIT-licensed
[chihiro-netboot](https://github.com/Tovarichtch/chihiro-netboot); without the
matching key it cannot make a bootable image.

## Titles

### Boot-tested

These releases reached the game and selected a cabinet profile in XGrid:

| Title | Notes |
| --- | --- |
| Ghost Squad | Light-gun game; XBOXOG and Redump netboot forms both exist |
| OutRun 2 | Linked cabinets supported |
| The House of the Dead III | Early cabinets may need media-board **Type 1** |
| Virtua Cop 3 | Light-gun game |
| Crazy Taxi High Roller | Early cabinets may need media-board **Type 1** |
| Ollie King | Linked cabinets supported |
| Wangan Midnight Maximum Tune | Linked cabinets supported |
| Wangan Midnight Maximum Tune 2 | Linked cabinets supported |
| Sega Network Taisen Mahjong MJ2 / MJ3 / MJ3 Evolution | Boot past the firmware check with `ver1305.bin`; then wait for their own network server |

“Boot-tested” means SEGABOOT reached the game and the cabinet profile was
selected. It is not a promise for every scene or network mode. MJ2/MJ3/MJ3
Evolution need a server and do not reach a solo game.

### Implemented, not yet boot-tested

These Chihiro titles have cabinet support in the core, but are not in the
verified table above:

| Title | Notes |
| --- | --- |
| OutRun 2 SP | Same profile family as OutRun 2; network firmware 11.01 or later |
| Gundam Battle Operating Simulator | Gundam cabinet profile; needs 1024 MB DIMM and network firmware 12.09 or later |

Treat them as test targets rather than guaranteed compatibility.

### Chihiro titles without XGrid support

These are Chihiro releases, but XGrid has no validated cabinet profile or boot
test for them:

- **Quest of D** — card/network game.
- **Sega Golf Club** — no cabinet profile.
- **Sangokushi Taisen** — card/network game.

They may boot to SEGABOOT or a service screen, but they are not part of the
supported surface yet. Do not spend time hunting a netboot image unless you want
to help test the machine and its card/network devices.

A beta or unlisted image, such as `OutRun 2 Beta`, is also outside the
boot-tested table.

## Limits

- **GD-ROM launch reads the source directly.** The core decrypts the disc into
  the DIMM without emulating a GD-ROM drive and without writing a cached image.
  A matching MAME key ZIP is required and is not included.
- **Chihiro audio is incomplete.** Upstream xemu's Chihiro audio emulation can
  produce silence or missing effects. The host audio backend and the Xbox path
  work; the Chihiro APU stream is a known upstream limitation.
- **Network titles stop at their network startup.** MJ2/MJ3/MJ3 Evolution boot
  past the firmware-version check with `ver1305.bin`, but they need their own
  server and do not reach a solo game.
- **Save states** write to `chihiro_snapshots.qcow2` in the data folder and are
  disabled while a cabinet link runs. Load a slot with the same netboot image
  that wrote it.
- The Chihiro BIOS must match MAME's `chihiro_xbox_bios.bin` (SHA-1
  `b700b0041af8f84835e45d1d1250247bf7077188`). A retail Xbox BIOS will not boot
  the Chihiro machine.

## Troubleshooting

| Problem | Check |
| --- | --- |
| "Chihiro files not found" | All five required files are in the chosen folder and the names match the table above. Add `ver1305.bin` for MJ2/MJ3. |
| "is not a Chihiro BIOS" | Use `chihiro_xbox_bios.bin`, not `Complex_4627.bin` or another Xbox BIOS. |
| `is not a FATX image` | The `.bin` is a GD-ROM or encrypted image; use **File → Open Chihiro GD-ROM...** or convert it to netboot format first. |
| `Chihiro could not read ...` or `did not produce a FATX image` | Check the source and MAME key ZIP, then choose the source again with **File → Open Chihiro GD-ROM...**. |
| Stuck on SEGABOOT or a black screen | Check the core log for the media-board flash and the game's `boot.id`; a bad or missing image leaves SEGABOOT waiting. |
| "Error 14" / "Network firmware version" | Put `ver1305.bin` in the firmware folder. MJ2 needs 12.06, MJ3 13.05. |
| "Error 05" / region error | Try another **Region** in Settings; the game may not accept the cabinet's current region. |
| "DNS failed" or a network wait screen | MJ2/MJ3 need their own network server; the cabinet link is not a substitute. |
| No sound in a Chihiro game | Known upstream xemu Chihiro limitation; the host audio backend and the Xbox path work. |
| Linked cabinets do not connect | Start cabinet 1 first, use its LAN address on the others, allow TCP 9102–9104 through the firewall, and use the same game and firmware on every instance. |
| No input | The core window must have keyboard focus. See [Chihiro controls](chihiro-controls.md). |

The core log is in **Activity** and `<data>/xemu/xgrid.log`.
