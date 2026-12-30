# Memory and cheats

The **Memory and cheats** page is a guest-RAM workbench: hex viewer, exact and
changed value or text scans, a watch list, freeze toggles, per-title cheat
files and Xbox console trainer files. Open it from **View > Memory and cheats**, the library context menu's
**Memory and cheats**, or **Open workbench** in a game's information panel.

The shell never maps emulator memory. Reads, writes and hashes go through the
separate core's control channel; only guest physical RAM is accepted, so MMIO,
ROM and device registers are refused. A core transfer is capped at 1 MiB and
the scanner chunks its work to stay under that limit. Both cores implement
these `MEMORY` commands; Core2 advertises `guest-memory` in its manifest, so
the hex viewer, scans, freezes and patch writes work on Core2 too. Core2 also
implements the scripted-cheat `CHEAT` commands and advertises `cheats`, running
the same cheat VM once per guest frame.

## Hex viewer

The viewer shows 256-byte pages (16 rows of 16 bytes) with address, hex and
ASCII columns. Enter an address such as `0x00100000` and choose **Go**;
`Previous page` and `Next page` move by 256 bytes. **Live refresh** re-reads
about every 350 ms while the page is visible and the console runs. Malformed
or out-of-range addresses are refused with a readable status line.

**Write bytes** sends hexadecimal bytes (`64 00 00 00`) to a guest RAM address
after range validation and a confirmation dialog. A direct write is limited to
1 MiB. Core refusals are shown in the status line and Activity.

## Value and text scans

Choose a scan type: **Value** (1, 2 or 4 bytes, decimal or `0x` hexadecimal),
**Text (UTF-8)** or **Text (UTF-16LE)** (up to 128 characters and 256 encoded
bytes). **First scan** finds exact matches across guest RAM. **Next exact**
filters candidates to a new exact value or text of the same encoded length;
**Next changed** keeps candidates whose bytes changed since the previous scan.
**Cancel scan** stops a running scan.

Scans read RAM in chunks of at most 1 MiB and hash candidate chunks before a
next scan: unchanged chunks are skipped without reading. Candidate lists are
capped at 4,096 entries. String candidates show quoted decoded text and a byte
preview; **Hex** jumps the viewer to any candidate. Numeric candidates also
have **Watch**, which keeps the address; duplicate address/width pairs are
refused and the watch list is limited to 64 entries.

## Freezes and cheat files

Watch values refresh about every 600 ms. A freeze toggle reads the current
value, asks for confirmation, then re-writes the captured bytes about every
200 ms by polling through the core. Unfreezing stops writes immediately. If
the core refuses a write, the freeze is disabled, reported and saved as
unfrozen. Polling writes are used because the channel cost is bounded by the
64-entry watch limit; no core-side freeze list is needed.

Per-title cheat files live in `<data>/cheats/<TITLEID>.json` and reuse the
patch JSON shape plus optional `label` and `frozen` fields and an optional
`scripts` array:

```json
{
  "titleId": "4D530002",
  "version": "0x01020304",
  "name": "Example title",
  "writes": [
    { "address": "0x00100000", "bytes": "64 00 00 00", "label": "Health", "frozen": true }
  ],
  "scripts": [
    {
      "name": "Infinite health",
      "note": "Keeps health at 100.",
      "enabled": true,
      "once": false,
      "lines": ["if16 0x00ABCDE0 != 0", "  w16 [0x00456700]+0x1C 0x00C8", "end"]
    }
  ]
}
```

Each watch entry is 1, 2 or 4 bytes; a file holds at most 64 watch entries and
256 scripts (8,192 script lines total) and is written atomically. Removing the
last watch and script deletes the file. The patch engine ignores the extra
fields, so a cheat file with `writes` copied into `patches/` is also a valid
one-shot patch; an all-scripts file is for the cheat VM. The game information
panel lists saved cheat entries and script summaries for a title with **Open
workbench**, **Refresh cheats** and **Open cheats folder**.

## Scripted cheats

The **Scripted cheats** card shows each script in the title's cheat file with
its note, once/per-frame mode, line preview and any compile problem. Enabling a
script asks for confirmation; disabling is immediate. Toggles persist to the
cheat file. Enabled scripts upload to the core when the title starts, after
all lines compile; the core runs them once per published guest frame in a VM
using console virtual addresses (on Core2 at xbased's vblank hook), and clears
them when the title stops or the session ends.

Lines use the community `cheats.txt` syntax:

- `w8 A V`, `w16 A V`, `w32 A V`, `wf A F` write an integer or float value.
- `if8 A C V`, `if16`, `if32`, `iff` with `==`, `!=`, `<`, `>`, `<=`, `>=` or
  `&` (integer bits set) guard lines up to `else`/`end` (up to 8 nested).
- Addresses are console virtual addresses; `[A]+N` / `[A]-N` follow 32-bit
  pointers up to four levels. Unmapped pointers/addresses skip the line and
  make an `if` false.
- Writes are little-endian and only happen when the value differs. `once`
  runs once per enable (retrying after a miss); otherwise the script runs
  every frame. `#` starts a comment and blank lines are allowed.

Scripts address console virtual memory rather than the watch list's
RAM-only range check; a wrong address or value can crash or corrupt the game.
Only enable scripts you trust. Compile and toggle errors are logged under the
**Memory** category.

**Import patch or cheat...** reads a patch- or cheat-format JSON file for the
current title into the watch and script lists. Standard patch entries import
unfrozen; active freezes prompt before any write; enabled scripts have their
own confirmation and cancel to import disabled. **Export frozen as patch...**
writes frozen entries as a standard patch file for `patches/` or the patch
manager and never includes scripts.

## Xbox console trainer files

The **Trainer files (.etm / .xbtf)** card in the workbench runs Xbox scene
trainer files. Put `.etm` or `.xbtf` files in `<data>/trainers/<TITLEID>/`;
**Open trainers folder** opens it and **Refresh trainers** re-scans it. The
card shows each trainer's own name, option labels, format and detected XBE
build-timestamp checks; files made for another title id or with damaged headers
are skipped with a warning. Option toggles persist in `selected.json` beside
the files, and only files with at least one option enabled are armed (up to
eight files per title, each with up to 100 options). Changes apply on the next
launch.

Both cores run armed trainers once before the game's entry point. The primary
core injects the trainer code and `.xbtf` helpers into a new preloaded section
of the in-memory `default.xbe` overlay and calls them before the original entry
point. Core2 passes each armed trainer to xbased's native trainer loader as
`xcheat=<path>|<states>` and advertises `trainers` in its manifest; without that
manifest feature it launches without trainers and the workbench says the active
core does not list trainer support. The disc image, firmware, HDD and memory
cards are never modified.

Trainers are console x86 code that runs before the game starts; a wrong trainer
or option can crash or corrupt the title. Use trusted files and match the
build where the trainer checks it. Log lines use `xgrid-trainers:` on the
primary core and `xbased-native: cheats:` on Core2, and the game information
panel lists trainer file and option counts for the title.

## Save states and power off

Save-state loads replace guest RAM. Polling pauses while a save-state
operation is busy; after a successful load (quick slots, named/booted states,
automatic resume or TAS snapshot loads), active freezes stay on and are
immediately re-written. Activity logs the reapply count. Stopping or powering
off stops polling and clears the core's scripted cheats; the saved `frozen`
flags and enabled scripts remain for the next launch of that title. Closing
XGrid cancels scans and stops polling before the core is disposed.

Writes and enabling scripts ask for confirmation first and can crash or
corrupt a running title. XGrid ships no cheats or game data. See
[Per-title patches](Patches), [Community mods](Community-Mods),
[Save states](Save-States) and [Data folders](Data-Folders).

## Achievements and local saves

XGrid has no local Xbox achievement viewer. The original Xbox has no platform
achievement store: `E:\UDATA` and `E:\TDATA` contain per-title save/content
folders, `TitleMeta.xbx` / `SaveMeta.xbx` metadata, `TitleImage.xbx` /
`SaveImage.xbx` icons and opaque title-specific saves, not a standard
achievement list. Xbox Live account integration is out of scope. External
achievement watchers use the memory workbench's RAM read/hash tooling instead.

Never commit real `UDATA`/`TDATA`, saves, memory cards, HDD images or account
data; any future read-only metadata reader uses synthetic fixtures only, with
no network or account calls.
