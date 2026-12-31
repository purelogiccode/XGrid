# Media formats

XGrid accepts the disc formats the core can mount, plus real-time drivers and
extracted game folders added for XGrid. Nothing is extracted to a temporary
folder and nothing is converted before launch.

## Disc images

### ISO / XISO

A standard XDVDFS image with 2,048-byte sectors. The core block layer reads it
directly. Two layouts are supported:

- **Optimized XISO** (sometimes called a game-ready ISO) starts with the game
  partition at sector 0. It boots as-is.
- **Full Redump ISO** keeps the retail video partition in front of the game area
  (the game volume starts at an XGD1, XGD2 or XGD3 offset). The `xgridiso`
  driver finds the `MICROSOFT*XBOX*MEDIA` descriptor at the known offsets and
  maps the game partition to LBA 0.

Both layouts use the same `.iso` extension and the same library entry. No rename
or rewrite is needed.

### CHD

A compressed MAME CHD disc image. The `xgridchd` block driver decodes hunks on
demand through the vendored libchdr, so a compressed disc plays without
extraction. The driver also detects the game-partition offset inside the decoded
stream, so a CHD made from an optimized XISO and a CHD made from a full Redump
image both work.

- Supported by the library, **Open Disc**, and the default disc setting.
- The core reports the true virtual size and the guest sees a normal DVD.
- CHD is read-only.

### CCI (`.cci`)

Cerbios/Repackinator's compressed Xbox disc container. Each 2,048-byte sector is
stored raw or as one LZ4 block, with an index for random access. The `xgridcci`
driver decodes sectors on demand through the vendored libCCI, so nothing is
extracted.

- Single-part (`.cci`) and split (`.1.cci`, `.2.cci`, …) images are supported.
  Open the first part and the core discovers the rest.
- The library lists a split set once under its base name.
- The same game-partition detection applies, so a CCI built from a full Redump
  image boots the game rather than its video partition.
- CCI is read-only.

### ZArchive (`.zar`)

A ZArchive container. The `xgridzar` driver decodes zstd blocks on demand and
supports both archive shapes:

- **Entry form** — the archive carries the disc as one `.iso` file entry; the
  driver exposes that entry as the guest DVD. The entry may be an optimized XISO
  or a full Redump image; the same game-partition detection applies.
- **File tree** — the archive carries the game as individual files. The driver
  synthesizes an XDVDFS volume in memory: the descriptor, directory tables and
  a balanced name tree are built at open time, and each file is placed at a
  2,048-byte sector boundary. Reads still come from the compressed archive, so
  nothing is extracted.

The XDVDFS name limit applies to the file tree: names are Latin-1, up to 42
characters, without path separators. An unrepresentable name is reported with
the offending entry. Entry-form archives have no such limit.

> A ZArchive created from a full Redump image should pack the game partition,
> not the video partition. Use a packer that understands XGD layout, or start
> from an optimized XISO.

### Decoded-block cache and read-ahead

CHD, CCI and ZArchive share a bounded decoded-block cache. It keeps up to 256
recent blocks within a 16 MiB budget (CHD hunks, 2,048-byte CCI sectors or
64 KiB ZArchive blocks) so repeated sector walks and overlapping reads copy
from memory. On sequential access a worker thread decodes the next blocks
ahead while the guest continues, which helps FMV and streaming reads; random
seeks cancel the queued sequence and decode the requested block, so positioning
stays exact. Choose **Settings → System → Disc read-ahead** from 0 (off) to 4
blocks (default 2), or set `XGRID_MEDIA_READAHEAD` for a directly launched
core. Nothing is extracted to disk and no compressed image is modified.

Core2's xbased disc cache also keeps reads in memory and prefetches sequential
reads on a worker thread. The same **Settings → System → Disc read-ahead**
setting maps 0 to read-ahead off and levels 1-4 to an 8, 16, 24 or 32 MiB
read-ahead window (default 2 = 16 MiB), still bounded by a quarter of the
cache budget. Core2 receives the level as `--media-readahead` when its manifest
lists `media-readahead`; Core2's ZArchive reader also uses the shared decoded
block cache, and the shell passes the same setting in `XGRID_MEDIA_READAHEAD`.

### Chihiro netboot (`.bin`) and GD-ROM sources

A `.bin` in the library is a Sega Chihiro **FATX netboot image**: a raw image
loaded into the Chihiro DIMM, not an Xbox disc, not a raw GD-ROM track and not a
firmware file. Launching one selects the Chihiro machine and uses the firmware
folder from **Settings → System → Sega Chihiro**. Netboot images normally start
with the ASCII bytes `FATX`.

**File → Open Chihiro GD-ROM...** also accepts a Redump `.cue`/`.bin` set, a
MAME `.chd`, a ZIP or an `XBOXOG - Chihiro` ISO. The primary core reads the
source directly into the DIMM on every launch; no converted image is written to
the data folder. A Redump or CHD source needs the game's small MAME key ZIP,
which XGrid asks for once and remembers.

Standalone conversion remains in Settings or the CLI: an Xbox-format Chihiro
ISO uses `XGrid.Cli chihiro-netboot`; a Redump cue/bin set or MAME `.chd` uses
`XGrid.Cli chihiro-redump` and the key. See [Sega Chihiro](chihiro.md) for which
files in a typical archive set are usable and which titles are supported.

### Extracted game folder

A folder holding a game's root `default.xbe` and the files beside it boots
without repacking an ISO. The `xgridfolder` driver synthesizes the XDVDFS volume
those files would make at open time: the volume descriptor and directory tables
live in memory and each file's sectors are read from the host file on demand.
The folder itself is never copied, converted or modified.

- Add the parent folder to the Library. An extracted game is listed once as a
  **Folder** entry instead of a loose `default.xbe`; other `.xbe` files in the
  tree remain inspection-only entries.
- **File > Open Disc...** can pick a folder's `default.xbe`, and `--disc` accepts
  either the game folder or its `default.xbe`.
- The folder must keep `default.xbe` at its root (the name is matched
  case-insensitively). Subfolders become disc directories, including empty ones.
- The same XDVDFS name rules as file-tree ZArchive apply: Latin-1 names up to 42
  characters with no separators. A file over 4 GiB, a duplicate
  case-insensitive name, or an unrepresentable name is refused with the folder
  error; symlinks and reparse points are skipped.
- Reads use the live host file, so a prepatched or rebuilt `default.xbe` is
  picked up on the next launch. The guest sees a normal read-only DVD and can
  swap folders with the normal disc-change controls.

### XBE

A loose Xbox executable that is not a game folder's `default.xbe`. XGrid can
list it and read its certificate title, but it is **not a disc** and cannot boot
on its own. Use its folder if it is `default.xbe`, or wrap it in an ISO, CHD, CCI
or ZAR.

## Core2 media service

When the secondary xbased core (Core2) is selected, the shell identifies and
browses media through Core2's own machine-less `-media-service` mode. Core2
handles ISO/XISO, CHD, CCI, ZArchive (entry form and file tree), extracted game
folders with `default.xbe`, loose `.xbe` probes and FATX memory-unit listings.
The manifest feature `media` gates which build serves these commands; if a core
cannot start the mode or cannot read an image, the shell still falls back to its
managed reader for identity and browsing.

## Changing discs while the console runs

**File → Open Disc** (`Ctrl+O`), the toolbar **Open** button, or clicking another
game in the Library inserts the new disc without power-cycling. **File → Eject
Disc** (`Ctrl+E`) opens the tray and leaves it empty.

The core runs the block-layer change on its own loop, so the picture keeps
running while the disc is swapped. Both actions go through the control channel;
if the channel is unavailable, power off before changing the disc.

A multi-disc game that asks for the next disc accepts the swap directly. The new
image can be ISO/XISO (optimized or Redump), CHD, CCI, ZArchive or an extracted
game folder with `default.xbe`, and the tray cycle makes the guest notice the
change. Core2 also supports live swap and eject: it stops the guest at a kernel
entry, drains disc reads, replaces the disc in place, re-binds open disc files
by path, replays mods' file overlays, restarts its disc cache and advances the
virtual tray change count; a failed load keeps the current disc. A core whose
manifest omits `disc-swap` keeps the restart fallback (Core2 with an older
manifest restarts with the chosen image when you use **Open Disc**, **Next disc**
or another Library entry). When a running playlist has another disc and the game
asks for it, the shell shows a **Next disc** prompt naming the next image.

## Hard-disk images

The HDD image is the console's storage. Raw and qcow2 images are supported.

- With no disc inserted, the console boots the dashboard from the HDD.
- Save states are stored inside the HDD image.
- Keep a backup of your HDD image before experimenting.
- Keep it on fast local storage; save states write to it.

## Firmware

| File | Size | Required |
| --- | --- | --- |
| BIOS / flash ROM | 256 KB, 512 KB or 1 MB | Yes |
| MCPX boot ROM | 512 bytes | Yes for the retail boot chain |
| EEPROM | 256 bytes | Yes for a normal setup |

XGrid ships none of these. See
[Requirements](../getting-started/requirements.md).

## Format support matrix

| Format | Library | Launch | Notes |
| --- | --- | --- | --- |
| `.iso` optimized XISO | Yes | Yes | Game partition at sector 0. |
| `.iso` full Redump | Yes | Yes | XGD partition offset detected automatically. |
| `.xiso` | Yes | Yes | Treated like an ISO. |
| `.chd` | Yes | Yes | Xbox disc, or a Chihiro GD-ROM through **File → Open Chihiro GD-ROM...** |
| `.cci` | Yes | Yes | Single part or split set; LZ4 sectors decoded on demand. |
| `.zar` | Yes | Yes | Entry form or synthesized file tree. |
| Game folder with `default.xbe` | Yes | Yes | Synthesized XDVDFS volume read from the folder's files on demand. |
| `.bin` | Yes | Chihiro | Netboot FATX image for the Sega Chihiro; not an Xbox disc. |
| `.cue` + `.bin` tracks | No | Chihiro | GD-ROM source through **File → Open Chihiro GD-ROM...**; key needed. |
| `.zip` (Chihiro set) | No | Chihiro | Cue/bin, CHD or XBOXOG ISO through **File → Open Chihiro GD-ROM...**; key needed for a GD-ROM. |
| `.xbe` | Yes | No | Inspection only, unless it is a game folder's `default.xbe`. |
| HDD raw/qcow2 | Settings | Boot | Dashboard and save states. |

## Choosing a format

- Use **ISO** for the simplest file; optimized XISO and full Redump images are
  both accepted.
- Use **CHD** to save disk space with no runtime extraction.
- Use **CCI** for a Repackinator/Cerbios collection; single and split images are
  read directly.
- Use **ZAR** for either an entry-form archive or a file-tree archive.
- Use a **game folder** for an extracted `default.xbe` and its files, or for
  prepatched/homebrew builds you want to edit directly.
- Keep the **HDD image** on fast local storage; save states write to it.

## Media troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `.zar` refused | The archive may be corrupt or contain a name XDVDFS cannot store. Check Activity for the offending entry. |
| `.cci` refused | Open the first part of a split set (`game.1.cci`); a later part cannot be stitched without part 1. |
| Full Redump ISO shows the video partition | The game partition was not detected. Check that the image is complete and not truncated. |
| `.xbe` will not launch | A loose XBE is not a disc. Use its folder if it is `default.xbe` beside the game files; otherwise wrap it in ISO/CHD/CCI/ZAR. |
| Folder game refused | No root `default.xbe`, an unrepresentable/overlong filename, a duplicate case-insensitive name or a file over 4 GiB. Check Activity for the `xgridfolder` error and fix the folder. |
| Game not listed | Check the extension, folder and the 4,096-entry scan cap. |

See [Troubleshooting](../reference/troubleshooting.md) for more.
