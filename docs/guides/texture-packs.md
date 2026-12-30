# Texture packs

XGrid supports opt-in per-title PNG and DDS replacement texture packs on both
cores. Open a game's **Game info** panel and use the **Texture packs** card to
enable packs, refresh the folder scan, open the pack or dump folder, and turn on
guest texture dumping for pack authoring.

The feature never changes a disc image, HDD image, firmware file or memory card.
Packs are user-supplied local data under the shell data folder; XGrid ships no
packs or texture data.

## File layout

```text
<data>/texture-packs/<TITLEID>/
  selected.json                 enabled packs and dump switch saved by the shell
  <pack-folder>/
    pack.json                   optional name, author, version and description
    <hash>.png                  replacement texture, or
    <hash>.dds                  replacement texture
    textures/...                subfolders up to four levels are scanned too
<data>/texture-dumps/<TITLEID>/
  <hash>.png                    canonical RGBA dumps written by the core
```

`<TITLEID>` is the eight hex-digit XBE certificate title id (for example
`54540001`). `<hash>` is the 16 lowercase hex-digit canonical texture identity
described below. Image files with other names, other extensions or another
title id are ignored; a malformed selected file or image is skipped with a
warning in the card, Activity or core log.

`pack.json` is optional and has four string fields:

```json
{
  "name": "Halo HD pack",
  "author": "Example author",
  "version": "1.0",
  "description": "Menu and world textures"
}
```

The card shows the pack name, folder, replacement file count, author, version,
description and any folder warnings. `selected.json` is written by the shell:

```json
{
  "titleId": "54540001",
  "packs": ["halo-hd"],
  "dump": false
}
```

Only checked packs are sent to a launch, up to 32 per title. Changes apply on
the next launch, not to a running title. Enabled folders are passed in
sorted-name order; if two packs contain the same texture hash, the earlier pack
wins.

## Compatibility and files

- **Guest textures:** 2D swizzled color textures are eligible: Y8/AL8, A1R5G5B5
  and X1R5G5B5, A4R4G4B4, R5G6B5, A8R8G8B8 and X8R8G8B8, P8 palettes, DXT1/DXT3/
  DXT5, A8, A8Y8, and the A8B8G8R8/B8G8R8A8/R8G8B8A8 orders. Linear textures,
  border textures, cubemaps, volumes, depth textures, YUV video textures and
  formats outside that list are left unchanged.
- **Replacement files:** PNG (8-bit RGB/RGBA, decoded to RGBA8) or DDS
  (32-bit RGBA/BGRA with channel masks, or DXT1/DXT3/DXT5). Images up to
  4096x4096 and 64 MiB are accepted. PNG/DDS files may have any dimensions; the
  core builds a box-filtered mip chain from the replacement and uses its full
  resolution. Malformed, truncated or unsupported files are skipped with a
  warning.
- **Identity:** both cores decode the first mip level of an eligible guest
  texture to canonical RGBA8 after unswizzling and hashing it with FNV-1a 64
  over `XGTEX1`, the little-endian width and height, and the RGBA bytes. The
  canonical bytes are also what the dump writes, so a dumped PNG can be edited
  and saved under the same `<hash>.png` name.

## Authoring workflow

1. Open the title's **Game info > Texture packs** and enable **Dump guest
   textures (pack authoring)**.
2. Launch the title once. The core writes each eligible texture's canonical
   RGBA image to `texture-dumps/<TITLEID>/<hash>.png` (the first encounter of
   each hash is written; up to 4,096 dumps per run).
3. Create a pack folder under `texture-packs/<TITLEID>/` and copy the dumped
   files into it (optionally edit or upscale them, keeping the hash file name).
   Add a `pack.json` for a friendly name and credits.
4. Choose **Refresh texture packs**, turn the pack on, turn dumping off if it is
   no longer needed, and launch the title again.

## Core behavior and logs

The shell writes the enabled pack folders to `xemu/xgrid-texture-packs.txt` and
sets `XGRID_TEXTURE_PACKS_FILE` (both cores read it). When dumping is enabled it
also sets `XGRID_TEXTURE_DUMP_DIR` to `texture-dumps/<TITLEID>`.

- **Primary core (OpenGL and Vulkan):** the shared texture pack module in
  `core/xgrid-core/textures/` indexes the pack folders. The NV2A renderers call
  `pgraph_texture_pack_identity()` when a new texture binding is created (or
  when guest content changes), substitute the replacement RGBA8 image and its
  mip chain, and reset the sampler swizzle to identity. The image cache key
  includes the pack hash so a changed guest texture at the same VRAM address
  cannot reuse a stale replacement.
- **Core2 (xbased):** the same module indexes the packs and dumps canonical
  textures. The HLE front-end replaces the uploaded texture in the draw arena
  with the replacement RGBA8 rows and sends it as a single-level or mipmapped
  A8B8G8R8 texture; the sidecar manifest advertises `texture-packs`. Core2 also
  accepts standalone `--texture-packs FILE` and `--texture-dump-dir DIR` host
  options, which set the same environment variables.
- Messages use the `xgrid-texture-packs:` log prefix. With packs disabled the
  hot texture paths do no decode or hashing work.

## Warnings and limits

- A replacement is emulated game artwork; a wrong image can look wrong or
  corrupt a title's graphics, and a malformed pack should be removed if the
  title misbehaves. Only use trusted files.
- Replacements are loaded lazily on first use and kept in memory for the
  session. Very large or numerous high-resolution replacements increase core
  memory use.
- The core indexes files named exactly `<16-hex-hash>.png` or `.dds` (including
  in nested folders up to four levels deep); `pack.json` metadata and selection
  priority are shell-side features. Keep each pack folder self-contained so it
  can be enabled or shared independently.
- Texture pack changes take effect on the next launch. The disc image and
  original game files are never edited.

See [Data folders](../reference/data-folders.md) and
[Compatibility](../reference/compatibility.md).
