# Hard drive

The **Hard drive** page (toolbar **Drive**, or **View > Hard drive**) browses
and edits the Xbox hard-disk image while the console is off. It opens the raw
or qcow2 image configured as `HddPath` and exposes its FATX partitions. Saves
from xemu or another folder, and downloads/title updates, can be imported and
re-signed for the configured console.

> XGrid ships no game, dashboard, title-update or DLC content. Anything added
> to a partition is copied from files you supply. Only use content you are
> legally entitled to use.

## Open an image

Choose **Open image...** to pick a `.qcow2`, `.raw`, `.img` or `.bin` image.
Changing it here also updates the `HddPath` used to boot the console. The page
reads the image on demand and does not hold it open between actions. When a
running console has the image mounted, the page reports **In use** and refuses
to edit it.

With the secondary xbased core (Core2) selected, the page instead shows
Core2's folder-backed memfs hard disk, `<data>/xemu/hdd`, and its browser for
`Partition1` (E:) and `Partition2` (C:). `Partition2/xboxdash.xbe` is the
dashboard Core2 boots with an empty tray when its manifest lists `dashboard`
(patch 0038). Select a partition to browse folders,
create folders, import or export individual files, rename and delete entries
while the console is off, or use **Open HDD folder** for the host file manager.
The browser uses FATX name validation, case-insensitive lookups, staged
SHA-256-verified writes and rollback; symbolic links are refused, and edits are
disabled while Core2 runs. Use **Import xemu saves...**, **Import saves
folder...** and **Import downloads...** to write into `Partition1` with
signatures rewritten for Core2's console identity. Core2's identity comes from
`eeprom.bin` when present; before its first run the legacy hard-disk key is used
and the console MAC is planned in `eeprom.mac` (which Core2 removes after
creating `eeprom.bin`). Downloads are marked installed, unresolved saves are
noted under `imported/` for Core2's kernel, and imports stage, verify and roll
back without leaving staging files. Core2 omits `xemu-hdd` from its manifest, so
the primary image editor, **Install folder...**, **Clear cache** and hard-disk
path setting are unavailable until the primary core is selected.

## Partitions

The fixed retail layout is X/Y/Z game cache, C: system files and E: saves and
data. Extra storage comes from a `****PARTINFO****` table at sector 0, `N - 8`
or `N - 1`, or from the automatic F:/G: layout when no table exists. Malformed
or overlapping tables, entries outside the image and too-small images are
rejected.

Each partition row shows whether it is formatted as FATX and, when formatted,
its free space and used fraction. Select a partition to browse its files.

## Browse and edit

- **Import...** copies one host file into the current folder. Tick
  **Overwrite existing files** to replace a same-named file.
- **Install folder...** copies a host folder's contents into the current FATX
  folder, merging folders and optionally overwriting existing files.
- **Import music...** builds custom soundtracks on `E:` from a host music
  folder: `TDATA\FFFE0000\MUSIC\ST.DB` and one WMA file per song. See below.
- **New folder** creates a folder in the current location.
- **Export...** copies the selected file to the host.
- **Rename...** changes an entry's name.
- **Delete** removes a file or folder after confirmation.
- **Clear cache** formats the selected X:, Y: or Z: game-cache partition as an
  empty FATX volume.
- **Restore backup** replaces the image from its `.bak` copy after validation.

FATX names are printable ASCII of up to 42 characters. Read-only entries cannot
be renamed or deleted, and a read-only folder refuses writes inside it and its
subfolders. Imports are guarded to 4 GB minus one byte per file, 4 GiB and
10,000 files per **Install folder**, and 28 nested folder levels; symbolic
links and junctions in a source folder are refused.

## Saves, downloads and re-signing

- **Import xemu saves...** reads `xemu.toml`'s `[sys.files]` paths and copies
  the raw or qcow2 image's `UDATA` and `TDATA` title folders into the open HDD,
  re-signing them for the configured console.
- **Import saves folder...** imports a folder holding `UDATA`/`TDATA`, a folder
  with title-id folders or one title-id folder. A folder `eeprom.bin`, MCPX 1.0
  boot ROM and BIOS supply the source keys when present; the retail certificate
  key is the fallback. Game images in the Library folders supply each title's
  XBE signature key.
- **Import downloads...** copies `TDATA`, a title folder, `$c`/`$u` or one
  download folder into `E:\TDATA\<title id>` and re-signs every affected
  `ContentMeta.xbx` for the destination EEPROM's hard-disk key.

For a hard-disk image, the configured destination EEPROM (`EepromPath` or
`eeprom.bin` beside the core) provides the hard-disk key and MAC address; the
configured BIOS and MCPX 1.0 boot ROM provide the certificate key. For Core2's
folder-backed disk those values come from its `eeprom.bin`, or from the legacy
hard-disk key and a planned `eeprom.mac` before its first run, with the retail
certificate key. Saves locked to the source console are matched with the source
EEPROM; saves encrypted under the source MAC address are re-encrypted when the
MACs differ. Files for titles not in the Library are copied without re-signing
and reported as missing title keys; Core2 also records the source keys under
`imported/<title id>.txt` so its kernel can accept them. Keys stay in memory and
are never written or logged. Every image import uses the verified temporary
copy, backup and restore transaction as the other HDD edits; a Core2 folder
import stages and verifies files and rolls back on failure. Imports are disabled
while the console runs or the image is read-only. Use only content you are
legally entitled to use.

## Custom soundtracks

**Import music...** builds the soundtrack database and song files games read
for built-in custom soundtracks. Each subfolder of the chosen host folder is one
soundtrack with its direct audio files; supported files in the folder root form
one soundtrack named after that folder. Inputs are WMA, MP3, WAV, FLAC, M4A, AAC,
OGG and Opus, with up to 500 songs per soundtrack and 100 soundtracks.

With ffmpeg on `PATH` (or next to XGrid) every song is encoded as 44.1 kHz
stereo 128 kbit/s WMA v2. Without ffmpeg, readable `.wma` files are copied
unchanged and other formats are skipped; an import that yields no songs leaves
the image untouched. Re-importing reuses unchanged songs and replaces only the
XGrid-managed `MUSIC` folder (marked by `XGRID.TXT`). A console-created `MUSIC`
folder is kept as `MUSIC.console`. The same verified temporary-copy transaction
and `.bak` backup apply.

## Safety and restore

Every edit copies the whole image (raw or qcow2) to a temporary file, applies
the FATX change to the copy, reopens it, validates the partition table, the
affected FATX tree and the change, and only then replaces the original while
keeping the previous image as `<image>.bak`. A failed, full-disk or interrupted
edit leaves the original image selectable and cleans up its temporary file. An
image mounted by the running console cannot be edited.

**Restore backup** validates the backup's partition table and every formatted
FATX tree, then moves it over the live image while keeping the backup so the
restore can be repeated. A failed restore leaves the current image intact.

See the full guide in `docs/guides/hdd-manager.md`.
