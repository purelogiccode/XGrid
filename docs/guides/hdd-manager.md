# Hard drive

The **Hard drive** page (toolbar **Drive**, or **View > Hard drive**) browses
and edits the Xbox hard-disk image while the console is off. It replaces the
usual FATXplorer or xboxhdm round trip for adding saves, homebrew, dashboard
files, title updates or DLC that you already have on your PC.

> XGrid ships no game, dashboard, title-update or DLC content. Everything you
> add to a partition is copied from files you supply. Only use content you are
> legally entitled to use.

## Open an image

The page manages the raw or qcow2 image configured as `HddPath` (the image the
console boots from). When no image is configured, choose **Open image...** and
pick a `.qcow2`, `.raw`, `.img` or `.bin` file. Changing the image here updates
`HddPath`, just like choosing it on the Settings page.

The image is read on demand; the page does not hold it open between actions.
It is opened only while the console is powered off. If a running session has
the image mounted, the page reports **In use** and refuses to browse or edit it.

## Core2 folder-backed hard disk

The secondary xbased core (Core2) does not use a raw or qcow2 hard-disk image.
When Core2 is selected, the **Hard drive** page shows Core2's folder-backed
memfs hard disk instead: `<data>/xemu/hdd`, with `Partition1` (E:) holding UDATA
and TDATA saves and `Partition2` (C:) holding the dashboard. The page browses
both partitions in its built-in partition browser: select a partition, open
folders, create folders, import or export individual files, rename and delete
entries with the same confirmation flow as an image. **Open HDD folder** still
opens the folder in the host file manager, and **Install folder...** and
**Clear cache** remain image-editor actions. File edits use FATX name
validation, case-insensitive lookups matching the console, staged temporary
files verified with SHA-256 and rollback on failure; symbolic links are
refused. Everything is disabled while Core2 runs; the image editor remains for
the primary core. Core2's manifest omits `xemu-hdd`, so its hard-disk path
setting is hidden and the primary image controls are disabled while Core2 is
selected.

The same page also offers **Import xemu saves...**, **Import saves folder...**
and **Import downloads...** actions as for an image. Those imports write into
`Partition1` while Core2 is off and are disabled while it runs.

Core2 imports re-sign saves and `ContentMeta.xbx` metadata for the console
identity in `<data>/xemu/hdd/eeprom.bin`. When that file exists, its decrypted
hard-disk key and MAC address are used (a clear-section legacy EEPROM uses its
key and MAC bytes, as Core2 does). Before Core2's first run, the legacy
hard-disk key is used and a unicast MAC address in Microsoft's `00:50:F2` block
is planned in `<data>/xemu/hdd/eeprom.mac`, so Core2 creates its first
`eeprom.bin` with that MAC and MAC-bound saves follow it; Core2 removes
`eeprom.mac` once the EEPROM exists. Saves that cannot be
fully re-signed are noted under `<data>/xemu/hdd/imported/<title id>.txt` with
the source console keys, so Core2's kernel can still accept them.
`ContentMeta.xbx` files under imported titles are signed with the destination
hard-disk key and marked installed, matching Core2's own import behavior, and
the core's retail certificate key is used for title signatures.

A folder import stages files in a sibling `.xgrid-import-*` folder, checks for
conflicts before changing the destination, moves existing files aside only
while applying the import, verifies every written file, and rolls back on
failure. Individual browser imports and exports use staged temporary files with
the same verification and rollback. A successful operation leaves no staging
folder or backup; direct files you copied into the HDD folder are never touched
beyond the entries you change.

## Partitions

The fixed retail layout is parsed from the image:

| Drive | Role | Fixed layout |
| --- | --- | --- |
| X: | Game cache | start `0x400`, `0x177000` sectors |
| Y: | Game cache | start `0x177400`, `0x177000` sectors |
| Z: | Game cache | start `0x2EE400`, `0x177000` sectors |
| C: | System files (dashboard) | start `0x465400`, `0xFA000` sectors |
| E: | Game saves and data | start `0x55F400`, `0x9896B0` sectors |

Extra storage comes from the `****PARTINFO****` table at sector 0, `N - 8` or
`N - 1`, or from the kernel's automatic layout when no table exists: F: starts
after E: (`0xEE8AB0`) up to the LBA28 boundary, and G: starts at `0x0FFFFFFF`
on larger disks. Malformed tables, overlapping entries, entries outside the
image and images smaller than the retail layout are rejected before any edit.

Each partition row shows its role, whether it is formatted as FATX, and its
used/free space once a FATX volume is present. Selecting a partition lists its
files in the browser on the right. X:, Y: and Z: are game-cache partitions;
C:, E:, F: and G: hold system files, saves, extra data and large-disk storage.

## Browse and edit

- **Import...** copies one host file into the current folder under the same
  name. Enable **Overwrite existing files** to replace a file with the same
  name (read-only files are still refused).
- **Install folder...** copies a host folder's files and subfolders into the
  current FATX folder. Enable **Overwrite existing files** to replace files
  with matching names; otherwise a conflict refuses the install.
- **Import music...** builds Xbox custom soundtracks in
  `E:\TDATA\FFFE0000\MUSIC` from a host music folder. See
  [Custom soundtracks](#custom-soundtracks).
- **New folder** creates a folder in the current location.
- **Export...** copies the selected file from the partition to the host.
- **Rename...** changes an entry's name.
- **Delete** removes a file or folder after confirmation; deleting a folder
  removes everything inside it.
- **Clear cache** formats the selected X:, Y: or Z: game-cache partition as an
  empty FATX volume after confirmation. This deletes every cached file on that
  partition and is available even when the cache volume is damaged or
  unformatted.
- **Restore backup** replaces the image with its `.bak` copy after validation.

FATX names are printable ASCII of at most 42 characters. Read-only FATX
entries cannot be renamed or deleted, and a read-only folder refuses new
entries inside it and its subfolders.

Imports are bounded by guards before the image is copied: one file may be at
most 4 GB minus one byte (the FATX 32-bit size limit), one **Install folder**
may total at most 4 GiB and 10,000 files, and a folder deeper than 28 levels is
refused. Symbolic links and junctions in a source folder are refused. A full
partition fails with an error and leaves the image unchanged.

## Import saves and downloads

The **Saves and downloads** buttons import saves, downloads and title updates
with signatures rewritten for the active core's console: the configured EEPROM
for a hard-disk image, or Core2's folder identity for its folder-backed disk.
Image imports use the same temporary-copy, verification and `<image>.bak`
transaction as every other edit; Core2 folder imports stage, verify and roll
back as described above. They are disabled while the console runs (and for an
image when it is read-only) and honour **Overwrite existing files**.

- **Import xemu saves...** asks for an `xemu.toml`. XGrid reads its
  `[sys.files]` section (`hdd_path`, `eeprom_path`, `bootrom_path`,
  `flashrom_path`), copies the `E:\UDATA` and `E:\TDATA` title folders from
  xemu's raw or qcow2 hard-disk image, and re-signs them. xemu's EEPROM supplies
  the source hard-disk key and MAC address. Missing or unreadable files are
  reported before the destination is touched.
- **Import saves folder...** accepts a folder containing `UDATA`/`TDATA`, a
  `UDATA` or `TDATA` folder itself, a folder with title-id folders, or one
  title-id folder. A folder `eeprom.bin` supplies the source hard-disk key, MAC
  address and, for saves encrypted under the console MAC address such as Dead
  or Alive 2 Ultimate's `ups.dat`, the source encryption key. An MCPX 1.0 boot
  ROM and BIOS in the same folder supply the source certificate key when
  available. Without a folder EEPROM, roaming signatures can still be matched;
  console-locked signatures are left unchanged and counted as unsigned.
- **Import downloads...** accepts a folder containing `TDATA`, a `TDATA` folder,
  a title-id folder, a title's `$c` or `$u` folder, or one download folder with
  `ContentMeta.xbx`. Files are copied into `E:\TDATA\<title id>` (or
  `Partition1\TDATA\<title id>` for Core2) at the matching location and every
  `ContentMeta.xbx` under the affected titles is re-signed for the destination
  hard-disk key (and marked installed for Core2).

For a hard-disk image, re-signing uses the configured destination EEPROM
(`EepromPath`, or `eeprom.bin` beside the core) for the console hard-disk key
and MAC address and the destination BIOS (`BiosPath` plus the MCPX 1.0 boot
ROM) for the certificate key. When the BIOS certificate key cannot be read, the
retail Xbox certificate key is used. For Core2's folder-backed disk, the
destination identity comes from `<data>/xemu/hdd/eeprom.bin` as described
above (with the retail certificate key and a planned `eeprom.mac` before the
first run). Save signatures are matched under the source title keys derived
from the source certificate key and each game's XBE signature key; the game
images are read from the configured Library folders (and the current/default
disc). When a title is not found in the library, its files are copied without
re-signing and reported as missing title keys. Alternate title ids and signature keys in the XBE
certificate are supported.

Only the keys needed for the import are read in memory and are never written,
logged or returned by the report. A download import needs no source keys. On a
successful import the result message reports files, titles, re-signed
signatures, re-signed `ContentMeta.xbx` files and unsigned files; retail-key
fallbacks and missing title keys are also recorded in the Activity log.

## Custom soundtracks

**Import music...** creates the soundtrack files the Xbox dashboard and games'
built-in custom-soundtrack pickers read on `E:`:

- `E:\TDATA\FFFE0000\MUSIC\ST.DB` — the soundtrack database.
- `E:\TDATA\FFFE0000\MUSIC\<xxxx>\<xxxxxxxx>.WMA` — one WMA file per song,
  named by soundtrack and song ID.
- `E:\TDATA\FFFE0000\MUSIC\XGRID.TXT` — XGrid's import manifest.

Choose a host folder. Each subfolder becomes one soundtrack containing its
direct audio files; supported audio files directly in the chosen folder form
one soundtrack named after that folder. Inputs can be WMA, MP3, WAV, FLAC, M4A,
AAC, OGG or Opus. A soundtrack holds up to 500 songs and the database up to 100
soundtracks. Xbox database names are truncated to 31 characters; long host names
and source paths stay in `XGRID.TXT`.

XGrid looks for `ffmpeg` beside the application, in its `tools` subfolder, on
`PATH`, or at the path in `XGRID_FFMPEG`. With ffmpeg it encodes each song as
44.1 kHz stereo WMA v2 at 128 kbit/s, the dashboard format. Without ffmpeg only
`.wma` files can be imported: readable ASF/WMA files are copied unchanged. A
song that cannot be converted is skipped and shown in the result toast and
Activity log; if no songs can be imported the image is left unchanged.

Re-importing replaces the previous XGrid-managed `MUSIC` folder and reuses
unchanged WMA files recorded in `XGRID.TXT`, so only new or changed songs are
converted again. A `MUSIC` folder without `XGRID.TXT` (for example soundtracks
copied from a real console hard disk) is preserved by renaming it to
`MUSIC.console`; if both `MUSIC` and `MUSIC.console` already exist the import
stops and asks you to move one aside. The rename happens inside the same
temporary-copy transaction, validation and `.bak` backup as every other
hard-disk edit. Power off the console first, and make sure the selected audio
files are ones you are entitled to use.

## Safety, backups and restore

Every edit follows the same transaction:

1. Copy the whole image (raw or qcow2) to a sibling temporary file.
2. Apply the change to the temporary copy through the shared FATX writer.
3. Reopen the copy, parse its partition table and validate the affected FATX
   tree (chains, sizes, shared clusters and loops) and the requested change.
4. Replace the original image with the copy and keep the previous image beside
   it as `<image>.bak`.

A failed, full-disk or interrupted edit never replaces the original image and
cleans up its temporary file. The previous image stays selectable. If the
console is running, a mounted image cannot be edited. If another program holds
the file open for writing, the final replace fails and the previous image
remains intact.

**Restore backup** copies `<image>.bak` to a temporary file, checks the
partition table and every formatted FATX tree, and moves it over the live
image. The backup itself is kept, so a restore can be repeated. A failed
restore leaves the current image intact.

## FATX layout

Hard-disk partitions use 4096-byte superblocks, 32-sector clusters (16 KiB),
and a FAT whose byte size is rounded up to a 4 KiB boundary; FAT entries are
16-bit when the partition would hold fewer than `0xFFF0` clusters and 32-bit
otherwise. Cluster 1 is the root directory, followed by cluster 2. The shared
FATX reader and writer also serve memory cards.

## Title updates, DLC and dashboard files

Title updates, DLC packages, replacement dashboards and homebrew builds are
user-supplied files. XGrid does not include, download or bundle game data,
dashboards, title updates or DLC. Use **Import downloads...** for downloads and
title updates so their `ContentMeta.xbx` metadata is signed for your console, or
**Install folder...** to copy a user-supplied dashboard or homebrew folder to
C: or E:. Saves from xemu or another folder can be brought in with **Import xemu
saves...** or **Import saves folder...**. Power off the console before editing,
then power it on again to boot the edited image. Only use content you are
legally entitled to use.

## Troubleshooting

| Symptom | Reason |
| --- | --- |
| **In use** and editing disabled | The image is mounted by a running console. Power it off first. |
| **The hard-disk image is read-only** | Remove the host file's read-only attribute before editing. |
| **This partition is not formatted as FATX** | The partition has no FATX superblock (usually an absent F: or G:). |
| **This partition is damaged and could not be read** | A FATX volume exists but its tree failed validation. Use **Restore backup** if available. |
| **The hard-disk image could not be opened** | The file is not a valid Xbox raw or qcow2 image, or its partition table is malformed. |
| **A file named ... already exists** | Enable **Overwrite existing files** or choose a different name/folder. |
| **The folder is ... read-only** | Clear the FATX read-only attribute on the folder (or restore an older backup) before writing inside it. |
| **The FATX volume does not have enough free space** | The partition is full. Delete files or clear a cache partition first. |
| **Import is disabled** | Power off the console, select a formatted partition and make sure the image is not read-only. |
| **Import music... is disabled** | `E:` is missing or not formatted, the image is read-only, or the console is running. |
| **Songs were skipped** | Install ffmpeg on `PATH` (or beside XGrid) for MP3/WAV/FLAC/M4A/AAC/OGG/Opus; without it only readable WMA files can be copied. |
| **Import music... stopped with MUSIC.console** | Move the existing `MUSIC` or `MUSIC.console` folder aside before importing. |
| **Restore backup** is not shown | No `.bak` exists yet; it is created by the first successful edit. |

See [Configuration](../reference/configuration.md) for `HddPath` and the CLI
`--hdd` option.
