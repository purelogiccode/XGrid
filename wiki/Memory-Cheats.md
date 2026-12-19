# Memory and cheats

The **Memory and cheats** page is a guest-RAM workbench: hex viewer, exact and
changed value scans, a watch list, freeze toggles and per-title cheat files.
Open it from **View > Memory and cheats**, the library context menu's **Memory
and cheats**, or **Open workbench** in a game's information panel.

The shell never maps emulator memory. Reads, writes and hashes go through the
separate core's control channel; only guest physical RAM is accepted, so MMIO,
ROM and device registers are refused. A core transfer is capped at 1 MiB and
the scanner chunks its work to stay under that limit.

## Hex viewer

The viewer shows 256-byte pages (16 rows of 16 bytes) with address, hex and
ASCII columns. Enter an address such as `0x00100000` and choose **Go**;
`Previous page` and `Next page` move by 256 bytes. **Live refresh** re-reads
about every 350 ms while the page is visible and the console runs. Malformed
or out-of-range addresses are refused with a readable status line.

**Write bytes** sends hexadecimal bytes (`64 00 00 00`) to a guest RAM address
after range validation and a confirmation dialog. A direct write is limited to
1 MiB. Core refusals are shown in the status line and Activity.

## Value scans

Choose a value width (1, 2 or 4 bytes) and type a decimal or `0x` hexadecimal
value. **First scan** finds exact matches across guest RAM. **Next exact**
filters candidates to a new exact value; **Next changed** keeps candidates
whose bytes changed since the previous scan. **Cancel scan** stops a running
scan.

Scans read RAM in chunks of at most 1 MiB and hash candidate chunks before a
next scan: unchanged chunks are skipped without reading. Candidate lists are
capped at 4,096 entries. **Hex** jumps the viewer to a candidate and **Watch**
keeps it; duplicate address/width pairs are refused and the watch list is
limited to 64 entries.

## Freezes and cheat files

Watch values refresh about every 600 ms. A freeze toggle reads the current
value, asks for confirmation, then re-writes the captured bytes about every
200 ms by polling through the core. Unfreezing stops writes immediately. If
the core refuses a write, the freeze is disabled, reported and saved as
unfrozen. Polling writes are used because the channel cost is bounded by the
64-entry watch limit; no core-side freeze list is needed.

Per-title cheat files live in `<data>/cheats/<TITLEID>.json` and reuse the
patch JSON shape plus optional `label` and `frozen` fields:

```json
{
  "titleId": "4D530002",
  "version": "0x01020304",
  "name": "Example title",
  "writes": [
    { "address": "0x00100000", "bytes": "64 00 00 00", "label": "Health", "frozen": true }
  ]
}
```

Each entry is 1, 2 or 4 bytes; a file holds at most 64 entries and is written
atomically. Removing the last watch deletes the file. The patch engine ignores
the extra fields, so a cheat file copied into `patches/` is also a valid
one-shot patch. The game information panel lists saved cheat entries for a
title with **Open workbench**, **Refresh cheats** and **Open cheats folder**.

**Import patch or cheat...** reads a patch- or cheat-format JSON file for the
current title into the watch list. Standard patch entries import unfrozen;
active freezes prompt before any write. **Export frozen as patch...** writes
frozen entries as a standard patch file for `patches/` or the patch manager.

## Save states and power off

Save-state loads replace guest RAM. Polling pauses while a save-state
operation is busy; after a successful load (quick slots, named/booted states,
automatic resume or TAS snapshot loads), active freezes stay on and are
immediately re-written. Activity logs the reapply count. Stopping or powering
off stops polling and keeps the saved `frozen` flags for the next launch of
that title. Closing XGrid cancels scans and stops polling before the core is
disposed.

Writes always ask for confirmation first and can crash or corrupt a running
title. XGrid ships no cheats or game data. See [Per-title patches](Patches),
[Save states](Save-States) and [Data folders](Data-Folders).
