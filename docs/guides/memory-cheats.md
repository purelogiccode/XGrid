# Memory and cheats

The **Memory and cheats** page turns the core's guest-RAM commands into a
workbench: a hex viewer, first/next value and text scans, a watch list, freeze
toggles and per-title cheat files. Open it from **View > Memory and cheats**, the
library context menu's **Memory and cheats**, or **Open workbench** in a
game's information panel.

The shell never maps emulator memory. Every read, write and hash goes through
the separate core's local control channel, and the core accepts only guest
physical RAM. MMIO, ROM and device registers are outside that range and are
refused. A single transfer is capped at 1 MiB; the scanner and range helpers
chunk larger work and the hex viewer never requests more than 256 bytes.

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
`bytes` - plus optional per-write `label` and `frozen` fields:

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
  ]
}
```

- One cheat file holds at most 64 entries; each entry is 1, 2 or 4 bytes.
- Duplicate address/width entries and files larger than 2 MiB are rejected.
- Writes use atomic temporary-file replacement. The last watch removal
  deletes the file so an empty placeholder never looks like a patch.
- The file is loaded automatically for the running title, and offline from
  **Game info > Memory and cheats** or **Open workbench**. Saved `frozen`
  entries resume polling writes when the matching title runs.
- The extra fields are ignored by the patch engine, so a cheat file can be
  copied to `patches/` and read as a normal per-title patch if the user wants
  a one-shot launch write instead of a polling freeze.
- The game information panel reuses the signed-catalog card style for
  discovery: it lists saved cheat entries for the title, offers **Refresh
  cheats**, **Open cheats folder** and **Open workbench**, and reports a
  malformed file without changing the game image.

## Import and export

**Import patch or cheat...** reads any JSON file in the patch/cheat format
into the current title's watch list. The file's title id must match the
current title. Standard patch files (no `frozen` field) import as unfrozen
watches; files with active freezes ask **Import active freezes?** before any
write. Choosing **Import and freeze** imports those entries frozen; choosing
**Cancel** imports them unfrozen. Duplicate entries are skipped.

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
- Stopping or powering off the console stops all polling writes. The watch
  list and `frozen` flags remain in the per-title cheat file and reapply the
  next time that title runs.
- Closing XGrid calls the workbench shutdown path before the core process is
  disposed, cancelling scans and stopping polling writes.

## Safety and privacy

- A wrong address or value can crash or corrupt a running title. Freeze writes
  repeat automatically; remove the entry or unfreeze before changing the game.
- XGrid never bundles or downloads cheats or game data. Cheat files are local
  user data and are never written into firmware, game images, HDD images or
  memory cards.
- Writes always ask for confirmation first. Reads and scans are RAM-only and
  never reach MMIO or device registers.
- Activity logs scan summaries, freeze state changes, write failures and core
  refusals under the **Memory** category. The hex viewer and watch polling do
  not log every refresh.

See [Per-title patches](patches.md), [Save states](save-states.md) and
[Data folders](../reference/data-folders.md) for the related file layout.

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
