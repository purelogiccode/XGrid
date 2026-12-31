# Media formats

XGrid reads discs on demand. Nothing is extracted or converted before launch.

## Disc images

### ISO / XISO

XDVDFS image with 2,048-byte sectors. Optimized XISOs start at the game
partition; full Redump images are detected by `xgridiso` and the game partition
is mapped to LBA 0. The core answers the Xbox DVD authentication commands
(MODE SENSE/SELECT page `0x3e` and READ DVD STRUCTURE), so no external security
sector file is required.

### CHD

Compressed MAME CHD. `xgridchd` decodes hunks on demand. Both optimized and full
Redump CHDs work. Read-only.

### CCI

Cerbios/Repackinator compressed image. `xgridcci` decodes raw or LZ4 sectors on
demand. Single files and split `.1.cci` / `.2.cci` sets work; open the first
part. Read-only.

### ZArchive (`.zar`)

`xgridzar` decodes zstd blocks on demand.

- **Entry form** exposes the `.iso` entry as the DVD.
- **File tree** synthesizes an XDVDFS volume in memory. Names are Latin-1, up to
  42 characters, no path separators.

CHD, CCI and ZArchive share a bounded decoded-block cache (up to 256 recent
blocks, 16 MiB budget) with a background sequential read-ahead worker (default
two blocks). Choose **Settings → System → Disc read-ahead** from 0 (off) to 4
blocks, or set `XGRID_MEDIA_READAHEAD` for a directly launched core. Random
seeks cancel the queued prefetch and always decode the requested block.

Core2's xbased disc cache also keeps reads in memory and prefetches sequential
reads on a worker thread. The same **Settings → System → Disc read-ahead**
setting maps 0 to read-ahead off and levels 1-4 to an 8, 16, 24 or 32 MiB
read-ahead window (default 2 = 16 MiB), bounded by a quarter of the cache
budget. Core2 receives the level as `--media-readahead` when its manifest lists
`media-readahead`; its ZArchive reader also uses the shared decoded-block cache
and the shell passes the same setting in `XGRID_MEDIA_READAHEAD`.

### Chihiro `.bin` and GD-ROM sources

A raw FATX netboot image for the Sega Chihiro, not an Xbox disc. An
`XBOXOG - Chihiro` ISO, cue/bin set, CHD or ZIP can also be launched with
**File → Open Chihiro GD-ROM...**; the primary core reads the source directly
into the DIMM without a converted cache, with a MAME key ZIP needed for a
GD-ROM. See [Chihiro](Chihiro).

### Extracted game folder

A folder with the game's root `default.xbe` and its files boots directly, with
no ISO repack. `xgridfolder` synthesizes the XDVDFS descriptor and directory
tables in memory and reads each file's sectors from the host file on demand.
Nothing is copied or modified.

- The Library lists the folder once as a **Folder** entry instead of a loose
  `default.xbe`. Other `.xbe` files stay inspection-only entries.
- **File > Open Disc...** accepts the folder's `default.xbe`, and `--disc`
  accepts the folder or its `default.xbe`.
- Names follow the XDVDFS rules: Latin-1, up to 42 characters, no separators.
  Files over 4 GiB, duplicate case-insensitive names and unrepresentable names
  are refused. Symlinks and reparse points are skipped.
- The folder is read-only to the guest and can be swapped like any disc.

### XBE

A loose Xbox executable that is not a folder's `default.xbe`. It is listed for
inspection but is not bootable on its own; use its game folder or wrap it in a
disc image.

## HDD and firmware

- HDD: raw or qcow2. Holds the dashboard. Xbox save states live in a qcow2 HDD,
  or in `xbox_snapshots.qcow2` when the HDD is raw or read-only.
- BIOS: 256 KB or 512 KB, required.
- MCPX ROM: 512 bytes.
- EEPROM: 256 bytes.

## Disc swap

While the console runs, `Ctrl+O`, the toolbar **Open** button or another Library
game inserts a new disc, or restarts the core with it when its manifest lacks
live disc control. `Ctrl+E` ejects when the core supports live disc control.
Live changes go through the core's local control channel. Both the primary core
and Core2 (`disc-swap`) swap and eject live: Core2 pauses the guest at a kernel
entry, drains disc reads, replaces the disc in place, re-binds open disc files
by path, replays mods file overlays, restarts its disc cache and advances the
virtual tray change count; a failed load keeps the current disc. A manifest
without `disc-swap` restarts the core with the chosen image, keeping the
playlist position and play session for **Next disc**. When the game asks for
the next disc in a playlist, a **Next disc** prompt names the next image.

## Core2 media service

When the secondary xbased core (Core2) is selected, the library probe and
browse run through Core2's own machine-less media service. It identifies
ISO/XISO, CHD, CCI, ZArchive (entry form and file tree), extracted folders with
`default.xbe` and loose `.xbe` executables, and lists XDVDFS discs and FATX
memory-unit images. If a core cannot start the service or cannot read an image,
the shell still falls back to its managed reader for identity and browsing.

## Format matrix

| Format | Library | Launch | Notes |
| --- | --- | --- | --- |
| `.iso` optimized | Yes | Yes | Game partition at sector 0. |
| `.iso` full Redump | Yes | Yes | XGD offset detected. |
| `.xiso` | Yes | Yes | Treated like ISO. |
| `.chd` | Yes | Yes | Real-time decode. |
| `.cci` | Yes | Yes | Single or split set. |
| `.zar` | Yes | Yes | Entry form or file tree. |
| Folder with `default.xbe` | Yes | Yes | Extracted game; synthesized XDVDFS volume. |
| `.bin` | Yes | Chihiro | Netboot image. |
| `.cue` + `.bin` tracks | No | Chihiro | GD-ROM through **File → Open Chihiro GD-ROM...**; key needed. |
| `.zip` (Chihiro) | No | Chihiro | Cue/bin, CHD or XBOXOG ISO through the File menu; key needed for a GD-ROM. |
| `.xbe` | Yes | No | Inspection only unless it is a game folder's `default.xbe`. |

Full guide: [Media formats](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/media.md).
