# Sega Chihiro

XGrid includes the Sega Chihiro machine: an Xbox with a media board, DIMM and
arcade baseboard. It boots SEGABOOT from flash and loads a game image into DIMM
RAM.

The secondary xbased core (Core2) does not support Chihiro; choose the primary
core for Chihiro launches. A Chihiro launch with Core2 selected is rejected
with a clear message before the core starts.

> **Netboot images and direct GD-ROM sources.** XGrid boots FATX `.bin` images
> and mounts a Redump cue/bin set, MAME `.chd`, ZIP or XBOXOG ISO directly from
> **File → Open Chihiro GD-ROM...**. No converted image is cached; a GD-ROM
> needs its MAME key ZIP, asked for once.

## What works

Netboot images belong in the Library; GD-ROM sources use the File menu:

| File | Use |
| --- | --- |
| `Netboot\*.bin` | Launch directly from the Library |
| `Netboot\Redump\*.bin` | Launch directly from the Library |
| Root XBOXOG `.iso` | **File → Open Chihiro GD-ROM...** (no key) |
| Root Redump cue/bin `.zip` | **File → Open Chihiro GD-ROM...** plus the key |
| `.cue` + `.bin` tracks | **File → Open Chihiro GD-ROM...** plus the key |
| MAME `.chd` | **File → Open Chihiro GD-ROM...** plus the key |
| `Firmware\*.bin` | Select the folder as firmware; not a game |
| Firmware-update ZIP | Not a game |

Add the set's `Netboot` folder to the Library, not the whole archive root. A
netboot image starts with `FATX`; a `.bin` in `Firmware` is firmware.

## Direct GD-ROM launch

1. Choose **File → Open Chihiro GD-ROM...**.
2. Pick a `.cue`, `.chd`, `.zip`, XBOXOG `.iso` or FATX `.bin`.
3. For a cue/bin set, CHD or ZIP containing one, choose the game's MAME key ZIP
   once. XGrid remembers it for that source.
4. The primary core reads the original source directly into the DIMM on every
   launch; no converted image is written to the data folder.

The source and key are not modified, and no firmware, key or game data is
bundled.

## Titles

**Boot-tested:** Ghost Squad, OutRun 2, The House of the Dead III, Virtua Cop 3,
Crazy Taxi High Roller, Ollie King, Wangan Midnight Maximum Tune, Wangan
Midnight Maximum Tune 2, and MJ2/MJ3/MJ3 Evolution (firmware/network only).

**Implemented but not boot-tested:** OutRun 2 SP and Gundam Battle Operating
Simulator. They have profile support but need testing; Gundam also needs a
1024 MB DIMM and both need the network firmware.

**Not yet supported:** Quest of D, Sega Golf Club and Sangokushi Taisen have no
validated cabinet profile or boot test.

## Firmware

Put these in one folder:

| File | Size |
| --- | --- |
| `chihiro_xbox_bios.bin` | 512 KB |
| `fpr21042_m29w160et.bin` | 2 MB |
| `ic10_g24lc64.bin` | 8 KB |
| `ic11_24lc024.bin` | 128 bytes |
| `pc20_g24lc64.bin` | 8 KB |
| `ver1305.bin` | 1 MiB (optional network firmware) |

Network titles check `ver1305.bin`: MJ2 needs 12.06, MJ3 13.05, OutRun 2 SP
11.01, Gundam 12.09+.

## Setup

1. Open **Settings → System → Sega Chihiro**.
2. Choose the firmware folder.
3. Enable **Enable Chihiro** for every launch, or just launch a `.bin`.
4. Add the netboot folder to the Library.
5. Pick the `.bin` and power on, or use **File → Open Chihiro GD-ROM...** for a
   GD-ROM source.

Chihiro launches use 128 MB and no Xbox HDD. Xbox gamepad auto-binding is
disabled so a pad cannot claim the USB bus used by the cabinet's JVS, card
reader and drive-board devices. Cabinet gamepad input still works: the input path
reads the SDL gamepad directly without attaching it as an Xbox USB pad.

## Library and covers

Chihiro `.bin` images share the Xbox Library. Give them a **Chihiro covers
folder** under **Settings  Library  Cover art**; an empty value auto-detects a
`Sega Chiriro` or `Sega Chihiro` folder beside the local covers folder, then
reuses that folder. The same online catalog is used after local matching.

## Cabinet settings

Free play, region, DIMM size (Auto/128/256/512/1024 MB), media-board type
(Auto/Type 1/Type 3), force feedback, gamepad selection and mapping, separate gun
pointers, card files and linked cabinets are on the same page.

## Linked cabinets

The direct link under **Settings > System > Sega Chihiro** supports two to four
cabinets on a LAN. For two cabinets over the internet, select the same `.bin` on
both machines and use **Emulation > Network Play...**: the dialog opens as
**Chihiro Cabinet Link** and carries the TCP stream through the lobby. Both
players need the Chihiro firmware and the same netboot image.

The game's cabinet count and link ID must agree. Stopping the game closes the
online room. See [Network play](Network-Play).

## Convert an Xbox-format ISO

Direct launch needs no separate step. To write a standalone `.bin`, use
**Settings → System → Sega Chihiro → Convert ISO...**, or:

```text
XGrid.Cli.exe chihiro-netboot --image "Ghost Squad (XBOXOG).iso" --out "ghost-squad.bin"
```

## Convert a GD-ROM

Direct launch reads the source into the DIMM without writing a converted
image. To write a standalone `.bin`, use the game's MAME key ZIP:

```text
XGrid.Cli.exe chihiro-redump --disc "House of the Dead 3, The (World).cue" --key hotd3.zip --out hotd3.bin
XGrid.Cli.exe chihiro-redump --disc "G:\MAME\MAME CHDs\hotd3\gdx-0001.chd" --key hotd3.zip --out hotd3.bin
```

XGrid bundles no keys, firmware or game data.

## Linked cabinets

Ollie King, OutRun 2, OutRun 2 SP and Maximum Tune support two to four cabinets
over TCP. Give each instance its own data folder, start cabinet 1 first, set the
same cabinet count, and have the others enter its address. The host listens on
TCP 9102–9104. Save states are disabled while linked.

## Limits

- GD-ROM launch mounts the source directly in the core instead of preparing a
  cached conversion; a Redump/CHD source needs the matching MAME key ZIP.
- Some Chihiro audio effects are still incomplete; WAV capture still receives
  the APU mix. The console EEPROM profile (video and audio flags such as Dolby
  Surround/AC-3) applies to `chihiro_eeprom.bin` on each launch.
- MJ2/MJ3 need their own network server.
- Save states use `chihiro_snapshots.qcow2` and need the same netboot image.
- Use the Chihiro BIOS, not a retail Xbox BIOS.

Full guide: [Sega Chihiro](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/chihiro.md)
and [Chihiro controls](Chihiro-Controls).
