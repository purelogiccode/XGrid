# Community mods

Community mods are optional, user-supplied patches and disc overlays applied by
the core while a game starts. XGrid does not bundle or download mods, patch
files or game data. Keep a backup of anything you patch.

The overlay works for ISO/XISO, CHD, CCI, ZArchive and extracted game folders.
The game image is never modified: the core rebuilds the XDVDFS directory tree
in memory, applies replacements and patches, and maps untouched files back to
their original sectors.

## Folder

```text
<data>/mods/
  <TITLEID>.<version>/      one disc release (for example 4D530002.1)
  <TITLEID>/                every release of that title
    <name>.ips              IPS patch for default.xbe
    <name>.JMP              Jay's Magic Patcher patch
    <mod>/
      mod.txt               XBE patch lines and headers
      files/                disc files to replace or add
  <name>.JMP                root JMP, only when version= names this title
```

Open it from **Settings > Titles > Community mods > Mods folder**. Restart the
title after changing files. `<TITLEID>` is the eight-digit hex XBE title id;
`<version>` is the decimal certificate version. Matching mods apply in
deterministic alphabetical order; the later mod wins when two patch the same
bytes. There is no per-mod toggle yet; remove a mod to stop applying it.

## IPS and JMP

- An `.ips` file in a matching title folder patches `default.xbe` at the file
  offsets in the patch. Standard records, RLE records and `EOF` are supported.
  A record past the end of the executable rejects that patch.
- A `.JMP` in a title folder applies to that title; a root `.JMP` applies only
  when its `version=` names the running title id. `version=` title id and
  `{CRC32}` checks are enforced. Records are find/replace byte pairs or
  `<offset>: <hex>` writes, applied in order. `APPEND: <hex>` adds the bytes
  at the end of the executable (up to the 64 MiB executable limit); later
  records can find or overwrite the appended bytes. `#` comments containing
  `[-]` skip following records. Offset or `APPEND` records without a CRC list
  are rejected for a release of another region (`region=` or a trailing
  `(NTSC)`/`(PAL)` name). A failed record skips the whole patch and leaves the
  executable unchanged.

## `mod.txt` and `files/`

```text
name: Example overlay
description: Example patch lines
author: Example author

[default.xbe]
0x0011A2B4: 90 90
0x0011A2C0: 74 05 -> EB 05
```

`[<path>]` names an XBE on the disc (`default.xbe` or `bin\other.xbe`). Patch
lines use console virtual addresses: hex bytes write directly, and
`old -> new` checks the existing bytes first (same length required). Addresses
map through the XBE headers and sections; addresses outside loaded XBE data are
skipped. `refresh: <Hz>` in the header runs the console's vblank at that rate
for a 60 Hz video mode (20 to 480 Hz; a 50 Hz mode scales by the same ratio)
and the highest matching value wins.

`[$u\default.xbe]` patches the game's Xbox Live title update on the hard disk
(`E:\TDATA\<title id>\$u\<file>`) with the update XBE's own virtual addresses;
the disc executable is unchanged. Without an installed title update the section
does nothing and the log says so. Applying the section does not write to the
hard-disk image: patched bytes are served to guest reads, and a guest write to
those bytes replaces the patch for that range. This applies only to the Xbox
hard disk.

`files/` mirrors the disc root: `files/media/title.xpr` replaces
`media\title.xpr`, and new paths are added with new folders. Names are
case-insensitive disc paths; invalid path segments and long names are ignored.
Symlinks are not followed.

## Loading and logs

The shell passes `XGRID_MODS_DIR` pointing at `<data>/mods/`. A missing or
empty folder leaves the game untouched. The primary core and Core2 read the
same formats. Core2 stages patched executables and its xbased manifest in a
transient `.xgrid2-mods-<pid>/` folder under `<data>/` and removes it on a
clean exit; the Mods folder control appears when the active core manifest
lists `mods`. Messages and skipped records go to the core log
(`xemu/xgrid.log`) under `xgrid-mods:`. Console trainer files (`.etm`/`.xbtf`)
live separately in `trainers/<TITLEID>/` and are managed from the Memory and
cheats workbench; see [Memory and cheats](Memory-Cheats). PNG/DDS replacement
texture packs live under `texture-packs/<TITLEID>/`; see
[Texture packs](Texture-Packs).

A wrong byte or offset can crash or corrupt a game; use trusted mod sources.
See [Per-title patches](Patches), [Memory and cheats](Memory-Cheats) and
[Data folders](Data-Folders).
