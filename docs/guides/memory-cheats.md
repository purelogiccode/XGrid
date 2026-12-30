# Memory and cheats

The **Memory and cheats** page turns the core's guest-RAM commands into a
workbench: a hex viewer, first/next value and text scans, a watch list, freeze
toggles, per-title cheat files and Xbox console trainer files. Open it from **View > Memory and cheats**, the
library context menu's **Memory and cheats**, or **Open workbench** in a
game's information panel.

The shell never maps emulator memory. Every read, write and hash goes through
the separate core's local control channel, and the core accepts only guest
physical RAM. MMIO, ROM and device registers are outside that range and are
refused. A single transfer is capped at 1 MiB; the scanner and range helpers
chunk larger work and the hex viewer never requests more than 256 bytes.

Both cores implement these `MEMORY` commands. Core2 advertises `guest-memory`
in its `xgrid-core.json` manifest and exposes the same 64/128 MiB guest RAM
window, so the hex viewer, scans, watch freezes and per-title patch writes work
on a Core2 launch as well. Both cores also implement the scripted-cheat
`CHEAT` commands; Core2 advertises `cheats` and runs the same w8/w16/w32/wf,
if/else/end and pointer-chain VM once per guest frame.

## Hex viewer

The **Hex viewer** card shows 256 bytes per page as 16 rows of 16 bytes with
address, hexadecimal and ASCII columns.

- Enter a guest physical address such as `0x00100000` (the `0x` prefix is
  optional) and choose **Go** to jump. The status line reports the visible
  range and guest RAM size.
- **Previous page** and **Next page** move by 256 bytes.
- **Refresh** reads the page again. With **Live refresh** enabled the page
  re-reads about every 350 ms while it is visible and the console runs.
- Addresses at or beyond the core-reported RAM size are refused before a
  read is sent; malformed hex text is refused with a hint. The core validates
  every range again.
- **Hex** on a scan candidate or watched value jumps the viewer to that
  address.

**Write bytes** writes a hexadecimal byte string such as `64 00 00 00` to a
guest RAM address. Spaces, commas, dashes and colons are accepted. A direct
write is limited to 1 MiB. XGrid first validates the range, then asks for
confirmation before sending any write. A core refusal is shown in the status
line and Activity; MMIO and device registers can never be targeted.

## Value and text scans

The **Value and text scans** card searches guest RAM for 1, 2 or 4 byte
little-endian values or for encoded text.

| Control | Action |
| --- | --- |
| **Scan type** | **Value**, **Text (UTF-8)** or **Text (UTF-16LE)**. |
| **Width (bytes)** | Numeric value width: 1, 2 or 4; disabled for text scans. |
| **Value or text** | Decimal or `0x`-prefixed hexadecimal value, or up to 128 characters of text. |
| **First scan** | Finds every address holding the exact value or encoded text. |
| **Next exact** | Filters the current candidates to addresses that still hold the entered value or text. |
| **Next changed** | Filters the current candidates to addresses whose bytes changed since the previous scan. |
| **Cancel scan** | Cancels a running scan; the previous candidate list is kept when a first scan is cancelled. |

Text scans encode the entered string as UTF-8 (ASCII is a subset) or UTF-16
little-endian. The encoded pattern is limited to 256 bytes. **Next exact**
requires the same scan type and encoded length as the first scan; **Next
changed** accepts changed bytes at the same width. String matches are shown as
quoted decoded text with a byte preview, and cannot be added to the numeric
watch list because watch and freeze entries are 1, 2 or 4 bytes wide.

Scans read guest RAM in chunks of at most 1 MiB. The first scan also records
a polling hash for each chunk that contains candidates. Next scans hash each
candidate chunk first: unchanged chunks are skipped without a read, while a
changed chunk is read once and its candidates are filtered. Use **Next exact**
to follow a changing value or **Next changed** to see which candidates moved.

The candidate list is capped at 4,096 addresses so a broad search such as
every zero byte never floods the UI; when the cap is reached the status line
says so and asks you to refine the value or rescan. A next scan cannot filter
an empty list or change the value width or text scan type and encoded length.

Each numeric candidate row has **Hex** (jump the viewer) and **Watch** (keep
the address); string candidates have **Hex**. Keeping a numeric candidate adds
it to the watch list; duplicate address/width pairs are refused and the list is
limited to 64 entries.

## Watch list and freezes

The **Watch list and freezes** card shows each watched address, its current
value and width, and any saved label or problem. Watch values are read about
every 600 ms while the console runs.

A **freeze toggle** turns a watched value into a polling write:

- Enabling freeze reads the current value from the core, shows the exact
  address, width and bytes, and asks for confirmation before any write.
- While frozen, the captured bytes are written back about every 200 ms. The
  card shows the freeze state and the watch summary reports how many entries
  are frozen.
- Disabling freeze stops polling writes immediately and persists the unfrozen
  state. There is no confirmation for unfreezing.
- If the core refuses a write (for example, an out-of-range address loaded
  from an edited file), the freeze is disabled, the problem is shown on the
  entry and logged, and the cheat file is updated.
- A frozen value can be overwritten between polls by a title that writes
  every frame. Polling writes are the first version because the channel cost
  is small and bounded by the 64-entry watch limit; no core-side freeze list
  is installed.

Removing an entry deletes it from the watch list and rewrites the per-title
cheat file. Removing the last entry deletes the file.

## Per-title cheat files

Cheat files live in:

```text
<data>/cheats/<TITLEID>.json
```

The title id is the running XBE certificate title id (for example
`4D530002.json`). The document reuses the patch engine's JSON shape -
`titleId`, optional `version`/`name`, and `writes` entries with `address` and
`bytes` - plus optional per-write `label` and `frozen` fields and an optional
`scripts` array for scripted cheats:

```json
{
  "titleId": "4D530002",
  "version": "0x01020304",
  "name": "Example title",
  "writes": [
    {
      "address": "0x00100000",
      "bytes": "64 00 00 00",
      "label": "Health",
      "frozen": true
    }
  ],
  "scripts": [
    {
      "name": "Infinite health",
      "note": "Keeps health at 100.",
      "enabled": true,
      "once": false,
      "lines": [
        "if16 0x00ABCDE0 != 0",
        "  w16 [0x00456700]+0x1C 0x00C8",
        "end"
      ]
    }
  ]
}
```

- One cheat file holds at most 64 watch entries and 256 scripted cheats (8,192
  script lines in total); each watch entry is 1, 2 or 4 bytes. A file holds
  either `writes`, `scripts`, or both.
- Script fields: `name` (optional, defaults to `Cheat N`), optional `note`,
  `enabled` (default `true`), `once` (default `false`, otherwise every frame)
  and a non-empty `lines` array of code lines (each at most 1,023 UTF-8 bytes).
- Duplicate address/width entries, malformed scripts and files larger than
  2 MiB are rejected.
- Writes use atomic temporary-file replacement. Removing the last watch entry
  and the last script deletes the file so an empty placeholder never looks
  like a cheat or patch file.
- The file is loaded automatically for the running title, and offline from
  **Game info > Memory and cheats** or **Open workbench**. Saved `frozen`
  entries resume polling writes when the matching title runs, and saved
  enabled scripts upload to the core when the title starts.
- The patch engine ignores `label`, `frozen` and `scripts`. A cheat file that
  still has `writes` can be copied to `patches/` and read as a normal per-title
  patch if the user wants a one-shot launch write instead of a polling freeze;
  an all-scripts cheat file has no patch writes and is for the cheat VM only.
- The game information panel reuses the signed-catalog card style for
  discovery: it lists saved cheat entries and scripted-cheat summaries for the
  title, offers **Refresh cheats**, **Open cheats folder** and **Open
  workbench**, and reports a malformed file without changing the game image.

## Scripted cheats

The **Scripted cheats** card in the workbench shows each script's name, note,
once/per-frame mode, line count and line preview. Toggling a script on asks for
confirmation because it writes guest memory while it runs; disabling it stops
the script immediately with no confirmation. Toggles persist back to the
per-title cheat file, and compile problems are shown on the script row so a
broken script cannot be enabled.

The core runs enabled scripts in a small VM once per published guest frame:
the primary core uses a main-loop bottom half on the CPU thread under the BQL
and the CPU's virtual-memory debug path, while Core2 runs the same VM on its
vblank hook with xbased's guest-memory mapping. Disabling, changing titles,
powering off or closing the session clears the core's script list; the next
title start re-uploads the saved enabled scripts.

The line syntax is the community `cheats.txt` format:

| Line | Meaning |
| --- | --- |
| `w8 A V`, `w16 A V`, `w32 A V` | Write the 8/16/32-bit integer `V` at address `A`. |
| `wf A F` | Write the 32-bit IEEE float `F` at address `A`. |
| `if8 A C V`, `if16`, `if32`, `iff` | Run lines to `else`/`end` only when the value at `A` satisfies comparison `C` against `V`. |
| `else`, `end` | Other branch; end of an `if` (nested up to 8 deep). |
| `# comment` | Ignored; blank lines are allowed. |

- `A` is a console virtual address in hex (`0x...`) or decimal. `[A]+N` or
  `[A]-N` reads the 32-bit pointer at `A` and adds the signed offset; pointer
  chains nest up to four levels, for example `[[0x00456700]+4]+0x10`.
- Integer comparisons are unsigned: `==`, `!=`, `<`, `>`, `<=`, `>=` and `&`
  (all bits of `V` are set). Float `iff` comparisons use signed float
  ordering; `&` is rejected for floats. Values are checked against the write
  width before the line compiles.
- Writes use little-endian byte order and only write when the bytes differ.
  An unmapped pointer or address skips the line, makes an `if` condition
  false, and counts as a miss.
- A `once` script runs on the next frame after it is enabled, then stays idle
  until it is enabled again or the title restarts; if that frame had a miss it
  retries until a frame completes without one. Per-frame scripts run on every
  published frame while enabled.

Scripted cheats use console virtual addresses rather than the watch list's
guest-RAM-only range check, so a bad address in a script can reach memory the
workbench would refuse. Treat scripts as code: a wrong address or value can
crash or corrupt the running title. Compile errors, runtime misses and upload
failures are logged under the **Memory** category.

**Import patch or cheat...** also imports a file's `scripts` array (skipping
exact duplicates and enforcing the same limits). If imported scripts are
enabled, XGrid asks **Import enabled scripted cheats?** before enabling them in
a running core; cancelling imports them disabled. **Export frozen as patch...**
still exports only frozen watch entries and never includes scripts.

## Xbox console trainer files

The **Trainer files (.etm / .xbtf)** card in the workbench supports the Xbox
scene trainer files that EvolutionX, XBMC4Xbox and the Xored launcher used.
Put each file in:

```text
<data>/trainers/<TITLEID>/
  <name>.etm                 Xbox scene trainer
  <name>.xbtf                scrambled Xbox scene trainer
  selected.json              option states saved by the workbench
```

`<TITLEID>` is the eight hex-digit XBE certificate title id. **Open trainers
folder** opens this folder for the current title and **Refresh trainers**
re-scans it. The card shows each trainer's own title, option labels, file
format and any XBE build-timestamp checks found in the code; a file with
another title id or damaged headers is skipped with a warning. Each option
toggle persists immediately in `selected.json`; only files with at least one
option on are armed, up to eight files per title (each file up to 100 options).
Changes apply on the next launch, not to a running title.

Both cores run the armed trainers once before the game's entry point:

- The primary core injects the trainer code and `.xbtf` helpers into a new
  preloaded section of the in-memory `default.xbe` overlay and starts a stub
  chain that calls each trainer, then jumps to the original entry point. The
  disc image is never modified.
- Core2 passes each armed trainer to xbased's native trainer loader as
  `xcheat=<path>|<states>`; its manifest advertises `trainers`. A Core2 manifest
  without that feature launches without trainers and the workbench status says
  the active core does not list trainer support.

Trainer files are x86 code for the emulated console and can patch the title
before it starts. A wrong trainer, build or option can crash or corrupt the
game; only use trusted files and match the title's build where the trainer
checks it. XGrid never modifies the disc image, firmware, HDD image or memory
cards and never bundles trainers. The game information panel's **Memory and
cheats** card lists trainer file and option counts for the title. Core log
messages use the `xgrid-trainers:` prefix on the primary core and
`xbased-native: cheats:` on Core2.

## Import and export

**Import patch or cheat...** reads any JSON file in the patch/cheat format
into the current title's watch list and script list. The file's title id must
match the current title. Standard patch files (no `frozen` field) import as
unfrozen watches; files with active freezes ask **Import active freezes?**
before any write. Choosing **Import and freeze** imports those entries frozen;
choosing **Cancel** imports them unfrozen. Duplicate entries are skipped;
active scripted cheats are imported with the separate confirmation described
under **Scripted cheats**.

**Export frozen as patch...** writes the current frozen entries as a standard
per-title patch file (`titleId`, optional `version`/`name`, and `writes` with
only `address`/`bytes`). Put the exported file in `patches/` or load it from
the patch manager to apply the writes once at launch. Export requires at least
one frozen entry. See [Per-title patches](patches.md).

## Save-state loads, power off and shutdown

- A successful save-state load replaces guest RAM. XGrid pauses polling while
  a save-state operation is busy, keeps the freeze toggles active, and
  immediately re-writes the frozen bytes after the load completes. Activity
  reports how many freezes were reapplied and the cheat status line shows the
  same result. If the load fails, normal polling continues.
- The immediate reapply covers quick slots, named and booted save states, the
  automatic session resume and TAS studio snapshot loads.
- Stopping or powering off the console stops all polling writes and clears
  scripted cheats from the core. The watch list, `frozen` flags and scripted
  cheats remain in the per-title cheat file and reapply the next time that
  title runs.
- Closing XGrid calls the workbench shutdown path before the core process is
  disposed, cancelling scans and stopping polling writes.

## Safety and privacy

- A wrong address or value can crash or corrupt a running title. Freeze writes
  repeat automatically; remove the entry or unfreeze before changing the game.
- XGrid never bundles or downloads cheats or game data. Cheat files are local
  user data and are never written into firmware, game images, HDD images or
  memory cards.
- Watch writes, freezes and direct byte writes always ask for confirmation
  first. Direct writes, reads and scans are RAM-only and never reach MMIO or
  device registers. Scripted cheats are user-supplied code lines evaluated in
  the core and can address any console virtual address; only enable scripts
  you trust.
- Activity logs scan summaries, freeze state changes, write failures and core
  refusals under the **Memory** category. The hex viewer and watch polling do
  not log every refresh.

See [Per-title patches](patches.md), [Community mods](community-mods.md),
[Save states](save-states.md) and [Data folders](../reference/data-folders.md)
for the related file layout.

## Achievements and local saves

XGrid does not include a local Xbox achievement viewer. The original Xbox has
no platform achievement store: `E:\UDATA` and `E:\TDATA` hold per-title save and
content folders, `TitleMeta.xbx` / `SaveMeta.xbx` text metadata and
`TitleImage.xbx` / `SaveImage.xbx` icons, plus opaque game-specific save files.
There is no standard achievement list or progress record to read, and Xbox Live
account integration is out of scope. The memory workbench's RAM read and
polling hash services remain the tooling path for external achievement watchers;
they never parse or modify `UDATA`/`TDATA`.

Data policy: XGrid never needs your real `UDATA`/`TDATA` dumps, save files,
memory cards, HDD images or account data in the repository or its test suite.
Any future read-only metadata reader would use synthetic fixtures in temporary
folders and malformed/truncated samples, with no network or account calls.
