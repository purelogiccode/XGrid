# Data folders

XGrid keeps its data separate from the application folder, the core and your
games.

## Defaults

| Platform | Shell data | Logs |
| --- | --- | --- |
| Windows | `%APPDATA%\XGrid\` | `%LOCALAPPDATA%\XGrid\logs\` |
| Linux | platform application-data folder (`~/.config/XGrid/`) | platform local app-data (`~/.local/share/XGrid/logs/`) |
| macOS | `~/Library/Application Support/XGrid/` | .NET local app-data under `XGrid/logs` |

Override the shell folder with `--data-dir <path>` or
`XGRID_FRONTEND_DATA_DIR`. Override logs with `XGRID_LOG_DIRECTORY`.

Update preferences, the last check and verified packages live in the platform
local app-data folder under `XGrid/updates/` (for example
`%LOCALAPPDATA%\XGrid\updates\` on Windows). They are not inside the shell data
folder or the application folder, so an update never replaces them.

## Layout

```text
<data>/
  settings.json
  settings.json.bak
  settings.json.newer
  library-state.json
  library-state.json.bak
  renderer-state.json
  play-history.json
  compatibility.json
  covers/
    xgrid-custom/
  covers-cache/
  chihiro-cache/
  patches/
    catalog/
  mods/
    <TITLEID>.<version>/        IPS/JMP/mod.txt + files/ for one release
    <TITLEID>/                  IPS/JMP/mod.txt + files/ for any release
    *.JMP                       root JMP patches naming this title
  cheats/
  trainers/
    <TITLEID>/                  .etm/.xbtf files and selected.json
  texture-packs/
    <TITLEID>/                  pack folders with <hash>.png|.dds and selected.json
  texture-dumps/
    <TITLEID>/                  <hash>.png dumps for pack authoring
  screenshots/
  recordings/
  xemu/
    xemu.toml
    xgrid-texture-packs.txt     enabled texture pack folders for the launch
    xgrid.log
    xgrid-control.port
    xgrid-session.json
    xgrid-slots.json
    xgrid-slots.corrupt.json
    xgrid-patches.json
    xgrid-patch-catalog.json
    save-state-previews/
    xgrid-crash.json
    audio.wav
    shader-cache/<title>/       keyed by title id + XBE timestamp/size
    xbox_snapshots.qcow2
    chihiro_snapshots.qcow2
```

`library-state.json` holds collections, notes, hidden/completed/broken flags,
custom titles, imported cover paths, date added and the saved library filters.
Favorites and play statistics stay in `settings.json`. A corrupt file is backed
up as `library-state.json.bak`; a newer schema is kept as `.newer` and an empty
state is used. `compatibility.json` is the optional cached render-gallery data
used for the library badge. Imported covers live in `covers/xgrid-custom/`.

`settings.json.newer` is kept when settings use a newer schema than this build.
`screenshots/` holds F8 captures and `recordings/` holds F9 videos and `.xgin`
input recordings. `patches/` holds optional
user-supplied per-title JSON patch files; `patches/catalog/` holds an optional
signed offline catalog (`catalog.json`, `catalog.json.sig` and verified
patch files). `mods/` holds user-supplied community mods: `.ips`/`.JMP`
patches and `mod.txt` + `files/` overlays under `<TITLEID>.<version>/`,
`<TITLEID>/` or root `.JMP` files naming the title; the core applies them in
memory without editing the game image. `cheats/` holds one per-title JSON
cheat file per title id (`<TITLEID>.json`) with watched addresses, freeze
toggles and optional scripted cheats; it reuses the patch JSON shape plus
optional `label`/`frozen` fields and a `scripts` array. `trainers/` holds
user-supplied `.etm`/`.xbtf` console trainer files under `<TITLEID>/` and
their `selected.json` option states; both cores run armed trainers before the
game's entry point without editing the disc image. `texture-packs/` holds
user-supplied PNG/DDS replacement packs under `<TITLEID>/`, with optional
`pack.json` metadata and `selected.json` (enabled packs and dump switch);
`texture-dumps/` holds canonical `<hash>.png` dumps written by the core when
dumping is enabled for authoring pack files. `xgrid-control.port` is a transient
file that tells the shell which loopback port the core is using; it is removed
on a clean stop. `xgrid-session.json` records the current automatic
session generation and its compatibility, so keep it so Quick Resume restores
the correct generation and checks the core build, title and HDD.
`xgrid-slots.json` records per-title save-state labels, store identity and
previews; `save-state-previews/` is bounded to 64 files and 64 MiB.
`xgrid-patches.json` stores per-file patch toggles and
`xgrid-patch-catalog.json` records enabled signed-catalog entries plus the
previous per-title overrides needed to undo them. `covers-cache/`,
`chihiro-cache/`, `shader-cache/` and `xemu.toml` are safe to delete and are
rebuilt. `renderer-state.json` records the last Vulkan launch result; AUTO stays
on OpenGL after a failure until Vulkan is selected explicitly or the file is
removed. Save states live in the HDD image, or in `xbox_snapshots.qcow2` when
the HDD cannot hold them; a Chihiro launch uses its own snapshot store. Quick
slots use `xgrid-slot-<TITLEID>-1` to `-4`; the legacy `xgrid-slot-1` to `-4`
names remain loadable.

Firmware, HDD images and games are never copied into the data folder. Only their
paths are stored in `settings.json`.

## Backup

Back up `settings.json`, `play-history.json`, the HDD image and its snapshot store, local covers,
`patches/`, `mods/`, `cheats/`, `trainers/`, `texture-packs/`, screenshots and recordings if you need them. You do not
need the caches or generated core files.

See the full map in the
[data-folder reference](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/data-folders.md).
