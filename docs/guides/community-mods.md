# Community mods

Community mods are optional, user-supplied patches and disc overlays that are
applied by the core while the game starts. XGrid does not bundle or download
mods, patch files or game data. Put the files in your own data folder and keep a
backup of anything you patch.

The overlay works for ISO/XISO, CHD, CCI, ZArchive (both forms) and extracted
game folders. The game image is never modified: the core rebuilds the XDVDFS
directory tree in memory, applies replacements and patches, and maps untouched
files back to their original sectors. The game sees replaced files with their
new size and any added folders or files.

## Folder

```text
<data>/mods/
  <TITLEID>.<version>/      one disc release (for example 4D530002.1)
  <TITLEID>/                every release of that title
    <name>.ips              IPS patch for default.xbe
    <name>.JMP              Jay's Magic Patcher patch
    <mod>/
      mod.txt               XBE patch lines, headers and notes
      files/                disc files to replace or add
  <name>.JMP                root JMP, applied only when version= names this title
```

Open the folder from **Settings > Titles > Community mods > Mods folder**.
Changes are read when a title boots, so power-cycle or restart the title after
editing files.

`<TITLEID>` is the eight hex-digit XBE certificate title id. `<version>` is the
decimal XBE certificate version (`xgrid xbe info --file <path>` or the game
information panel shows both). Mods in the matching `<TITLEID>.<version>`
folder are chosen before mods with the same name in `<TITLEID>`, and all
matching mods apply in deterministic alphabetical name order. If two mods
replace the same file or patch the same bytes, the later one wins. There is no
per-mod enable menu yet; remove a mod from the folder to stop applying it.

## IPS patches

An `.ips` file in a matching title folder patches the disc's `default.xbe` at
the file offsets recorded in the IPS file. The usual IPS `PATCH` header, plain
records, run-length records (`length == 0`) and `EOF` marker are supported. A
record that runs past the end of `default.xbe` rejects that patch; the disc
still boots without it.

These are file-offset patches for the extracted `default.xbe`, like the IPS
files shared for emulators and patchers. Always match the title id and version
folder to the release the patch was made for.

## JMP patches

Jay's Magic Patcher `.JMP` files are text patches. A `.JMP` in a title folder
applies to that title; a `.JMP` directly in `mods/` applies only when its
`version=` line names the running title id.

- Header lines (`version=`, `region=`, `notes=`, `author=`, ...) precede the
  first record. `version=` supplies the title id and optional `{CRC32}` build
  checks; every listed CRC-32 must match the executable's bytes (after any
  `files/` replacement, before patches).
- A record is either two hex lines (bytes to find, then replacement bytes of
  the same length, searched in order) or `<offset>: <hex bytes>` (written at a
  file offset). Records apply in file order; find records search the bytes as
  changed by the previous records in the same file.
- `APPEND: <hex bytes>` adds those bytes at the end of the executable file.
  Later records in the same patch can find or overwrite the appended bytes by
  offset, and a later `APPEND:` continues after the first. The grown
  executable is limited to 64 MiB; the file header is not rewritten
  automatically, so a patch that maps the new bytes has to change the header
  with its own records.
- A `#` comment containing `[-]` skips following records until the next `#`
  comment, matching the patcher's disabled-toggle convention.
- Offset records are rejected for a release of another region when the patch
  has no CRC list. The game region comes from the XBE certificate (North
  America, Japan or rest of world); `region=` and a trailing `(NTSC)`/`(PAL)`
  in the file name name the target regions.
- If any record fails to fit or its find bytes are absent, the whole JMP patch
  is skipped and the executable stays unchanged. Details go to the core log.

## `mod.txt` and `files/`

A folder mod has a `mod.txt` and an optional `files/` tree. `mod.txt` starts
with optional `name:`, `description:`, `author:` and `refresh:` headers (the
folder name is the mod label), then one or more sections:

```text
name: Example overlay
description: Example patch lines
author: Example author

[default.xbe]
0x0011A2B4: 90 90
0x0011A2C0: 74 05 -> EB 05

[bin\other.xbe]
0x00020010: 01 02 -> 03 04
```

- A section header is the XBE path on the disc, using `/` or `\` separators
  (`default.xbe`, `bin\other.xbe`). The file must exist in the disc's directory
  tree.
- Each patch line is a console **virtual address**, a colon, and hex bytes.
  Without an arrow the bytes are written directly. With `old -> new`, the
  existing bytes must match `old` or the line is skipped with a log message;
  `old` and `new` must be the same length.
- Addresses are mapped through the XBE headers and section table (header bytes
  and section raw data). Addresses outside loaded XBE file data are skipped.
- Patches apply in order. Later mods can override earlier bytes.
- `refresh: <Hz>` in the header runs the console's vblank at that rate (20 to
  480 Hz) for a 60 Hz video mode; a 50 Hz mode scales by the same ratio. A
  frame-locked title then runs faster, and a title that is not frame-locked can
  run inconsistently, so only use mods that account for the change. When
  several matching mods set it, the highest value wins; values outside the
  range are ignored with a log message. The hint is applied when the disc is
  inserted and cleared on eject.
- `[$u\default.xbe]` patches the game's Xbox Live title update on the hard
  disk (`E:\TDATA\<title id>\$u\<file>`), using the title-update XBE's own
  virtual addresses and section table; the disc executable is unchanged. The
  title update must already be installed on the configured hard disk; without
  one the section does nothing and the core log says so. Applying the section
  does not write to the hard-disk image: the patched bytes are served to guest
  reads, and a guest write to one of those byte ranges replaces the patch for
  that range. This applies only to the Xbox hard disk, not the Chihiro.

`files/` mirrors the disc root: `files/media/title.xpr` replaces
`media\title.xpr`, and a path the disc does not have is added (including new
folders). Names are normalized to case-insensitive disc paths; parent-relative
segments, drive letters, control characters and names longer than 42 bytes are
ignored. Symlinks are not followed.

## Loading and logs

The shell launches the core with `XGRID_MODS_DIR` pointing at `<data>/mods/`.
A missing or empty folder disables the overlay with no effect on the game. The
core reads the disc's `default.xbe` to learn the title id, certificate version
and game region, then applies matching mods before the guest boots. Both the
primary core and Core2 read the same folders and formats; Core2 stages patched
executables and its xbased manifest in a transient `.xgrid2-mods-<pid>/`
folder under `<data>/` and removes it on a clean exit. The shell shows the
Mods folder control when the active core manifest lists `mods`.

Overlay messages, skipped records and applied patch summaries are written to
the core log (`xemu/xgrid.log`) with the `xgrid-mods:` prefix. A malformed mod
is skipped without changing the game image; other valid mods still apply.

## Safety and limits

- Use mods from a source you trust. A wrong byte or offset can crash or corrupt
  a game; the error is in the core log.
- XGrid never modifies the disc image, firmware, HDD image or saves when
  applying an overlay, and never bundles or downloads mods.
- Console trainer files (`.etm`/`.xbtf`) live separately in
  `trainers/<TITLEID>/` and are managed from the Memory and cheats workbench;
  see [Memory and cheats](memory-cheats.md#xbox-console-trainer-files). PNG/DDS
  replacement texture packs live under `texture-packs/<TITLEID>/`; see
  [Texture packs](texture-packs.md). Only the `.ips`, `.JMP` and `mod.txt` +
  `files/` formats above are read from `mods/`.
- See [Per-title patches](patches.md), [Memory and cheats](memory-cheats.md) and
  [Data folders](../reference/data-folders.md).
