# Data folders

XGrid keeps its own data separate from the application folder, the emulator core
and your game library. This page is the map used for backups, portable installs
and troubleshooting.

## Default locations

| Platform | Shell data | Rolling logs |
| --- | --- | --- |
| Windows | `%APPDATA%\XGrid\` | `%LOCALAPPDATA%\XGrid\logs\` |
| Linux | `~/.config/XGrid/` (platform application-data folder) | `~/.local/share/XGrid/logs/` (platform local application-data folder) |
| macOS | `~/Library/Application Support/XGrid/` | the platform local application-data folder under `XGrid/logs` |

`%APPDATA%` is the roaming application-data folder. The log folder intentionally
uses local application data so a roaming profile does not carry machine-specific
diagnostics.

Update preferences, the last check and verified packages live outside the shell
data folder under the platform local application-data folder:
`%LOCALAPPDATA%\XGrid\updates\` on Windows, with the equivalent local-app-data
path on Linux and macOS. `update-state.json` is shared by the shell and
`XGrid.Cli`; a failed or unverified download is deleted rather than staged.

Override the shell data folder for one session:

```text
XGRID_FRONTEND_DATA_DIR=/path/to/folder
XGrid --data-dir /path/to/folder
```

Override the log folder with `XGRID_LOG_DIRECTORY`. See
[Configuration](configuration.md) and [Logs and diagnostics](../guides/diagnostics.md).

## Shell data tree

```text
<data>/
  settings.json                 user settings, favorites and play statistics
  settings.json.bak             previous file after a corrupt load
  library-state.json            collections, notes, flags, custom titles and covers
  library-state.json.bak        previous file after a corrupt load
  renderer-state.json           last Vulkan launch result for AUTO
  play-history.json             completed play sessions
  compatibility.json            cached render-gallery data (optional)
  covers/                       local cover art
    xgrid-custom/               imported custom covers (<titleId> or xgrid-<hash>)
  covers-cache/                 online catalog and downloaded covers
    catalog.json
    catalog.meta.json
    images/
  patches/                      user-supplied per-title JSON patches
    catalog/                    optional signed patch catalog (manifest + patches)
  mods/                         user-supplied community mods
    <TITLEID>.<version>/        IPS/JMP/mod.txt + files/ for one release
    <TITLEID>/                  IPS/JMP/mod.txt + files/ for any release
    *.JMP                       root JMP patches that name this title
  cheats/                       per-title watch lists, freezes and scripted cheats (<TITLEID>.json)
  trainers/                     user-supplied Xbox console trainers
    <TITLEID>/                  .etm/.xbtf files and selected.json option states
  texture-packs/                user-supplied PNG/DDS replacement texture packs
    <TITLEID>/                  pack folders with <hash>.png|.dds and selected.json
  texture-dumps/                canonical RGBA texture dumps for pack authoring
    <TITLEID>/                  <hash>.png files written by the core
  screenshots/                  F8 captures
  recordings/                   F9 videos and input recordings
  xemu/
    xemu.toml                   generated core configuration
    xgrid-trainers.txt          primary-core armed trainer list for the current launch
    xgrid-texture-packs.txt     enabled texture pack folders for the current launch
    xgrid.log                    core log
    xgrid-control.port          live control-channel port while the core runs
    xgrid-session.json           session sidecar: current generation and compatibility
    xgrid-slots.json             per-title save-state sidecar
    xgrid-slots.corrupt.json     preserved unreadable slot sidecar
    xgrid-patches.json           per-patch enable toggles
    xgrid-patch-catalog.json     enabled catalog entries and undo records
    save-state-previews/         bounded save-state preview PNGs
    xgrid-crash.json             crash marker and consecutive-exit count
    audio.wav                   WAV capture, when selected
    shader-cache/<title>/       per-title OpenGL and Vulkan caches,
                                keyed by title id + XBE timestamp/size
    hle/                        Core2 HLE/shader caches and scratch data
    hdd/                        Core2 memfs hard disk (Partition0..2, eeprom.bin, eeprom.mac, imported notes)
    mu/                         Core2 memory-unit working folders (slot0..7, written back on eject/exit)
    savestates/                 Core2 save states
    shaders/                    Core2 librashader preset lookup folder
    xbox_snapshots.qcow2        Xbox snapshot store when the HDD cannot hold them
    chihiro_snapshots.qcow2     Chihiro snapshot store
```

| Path | Safe to delete? | Notes |
| --- | --- | --- |
| `settings.json` | Yes, resets settings, favorites and play time | Back it up before a major update. |
| `settings.json.bak` | Yes | Kept after a corrupt settings load. |
| `library-state.json` | Yes, resets collections, notes, flags and custom titles | Curated library metadata only; the game images are not referenced from it except by path. |
| `library-state.json.bak` | Yes | Kept after a corrupt library-state load; a newer schema is kept as `.newer`. |
| `renderer-state.json` | Yes, AUTO retries Vulkan | Records whether the last Vulkan launch opened; selecting Vulkan explicitly clears a failure. |
| `play-history.json` | Yes, clears the Play history page | Completed sessions: title, path, start and end UTC times, duration and faulted result. |
| `compatibility.json` | Yes, the render badge disappears until the next refresh | Cached copy of the published render-gallery data used for the library badge. |
| `covers-cache/` | Yes | Rebuilt on the next catalog refresh. |
| `covers/` | Only if you have copies | Local cover art is not downloaded again automatically. |
| `covers/xgrid-custom/` | Only if you do not need imported covers | Managed `Set cover…` files; **Remove custom cover** deletes them safely. |
| `patches/` | Only if you do not need the patches | User-supplied JSON files; toggles live in `xemu/xgrid-patches.json`. See [Per-title patches](../guides/patches.md). |
| `patches/catalog/` | Only if you do not need the signed catalog | Optional offline `catalog.json`, `catalog.json.sig` and verified patch files. Never downloaded automatically; tampered or unsigned entries are refused. |
| `mods/` | Only if you do not need your community mods | User-supplied `.ips`/`.JMP` patches and `mod.txt` + `files/` overlays under `<TITLEID>.<version>/`, `<TITLEID>/` or root `.JMP` files. Never bundled or downloaded; the core applies them in memory without editing the game image. See [Community mods](../guides/community-mods.md). |
| `cheats/` | Only if you do not need saved watch lists, freezes or scripted cheats | One JSON file per title id (`<TITLEID>.json`) in the patch format plus optional `label`/`frozen` fields and a `scripts` array. Active freezes re-apply when that title runs and after a save-state load; enabled scripts run in the core cheat VM each frame. See [Memory and cheats](../guides/memory-cheats.md). |
| `trainers/` | Only if you do not need your console trainers | User-supplied `.etm`/`.xbtf` trainer files under `<TITLEID>/` plus `selected.json` with the enabled option states. Never bundled or downloaded; both cores run armed trainers before the game's entry point without editing the disc image. See [Memory and cheats](../guides/memory-cheats.md#xbox-console-trainer-files). |
| `texture-packs/` | Only if you do not need your texture packs | User-supplied pack folders under `<TITLEID>/` with `<hash>.png`/`.dds` files, optional `pack.json` metadata and `selected.json` (enabled pack names and the dump switch). Never bundled or downloaded; both cores substitute enabled replacements on texture upload without editing the disc image. See [Texture packs](../guides/texture-packs.md). |
| `texture-dumps/` | Yes | Canonical `<hash>.png` RGBA texture dumps from the core while the title's dump switch is on, for authoring pack files; regenerated on later dump runs. |
| `screenshots/` | Only if you do not need the captures | PNG files only. |
| `recordings/` | Only if you do not need the videos or input files | MP4 recordings; MJPEG AVI without x264. Input recordings use `.xgin`; TAS studio timeline markers and the bound snapshot name are stored beside them in `.xgin.tas.json`. |
| `xemu/xemu.toml` | Yes | Regenerated on every launch. |
| `xemu/xgrid-trainers.txt` | Yes | Generated primary-core trainer selection for the current launch (`<path>|<states>` lines); regenerated or removed on every launch. |
| `xemu/xgrid-texture-packs.txt` | Yes | Generated enabled texture pack folder list for the current launch (one absolute path per line); regenerated or removed on every launch. |
| `xemu/xgrid.log` | Yes | Core log. |
| `xemu/xgrid-control.port` | Yes | Written while the separate core runs and removed on a clean stop. |
| `xemu/xgrid-session.json` | No, unless you accept losing the resume pointer and compatibility check | Records the core build, title, disc, HDD and current session generation that wrote the session snapshot. |
| `xemu/xgrid-slots.json` | No, unless you accept losing labels, previews and load validation | Records each managed quick slot's title, title id, store fingerprint, core build, time, size, preview and label. |
| `xemu/xgrid-slots.corrupt.json` | Yes | Preserved copy of an unreadable slot sidecar; delete it after copying any data you need. |
| `xemu/xgrid-patches.json` | No, unless you want the patch file defaults | Per-file enable toggles for the patch manager. |
| `xemu/xgrid-patch-catalog.json` | No, unless you accept forgetting enabled catalog entries | Records enabled signed catalog entries, the previous per-title override needed to undo each one, and the verified patch list. |
| `xemu/save-state-previews/` | Yes | Recreated on the next save; at most 64 files and 64 MiB. |
| `xemu/xgrid-crash.json` | Yes, resets safe-mode tracking | Records an in-progress launch and the consecutive-crash count. |
| `xemu/audio.wav` | Only if you do not need the capture | Written when the WAV backend is selected. |
| `xemu/shader-cache/` | Yes | Per-title primary-core OpenGL and Vulkan shader/pipeline caches; rebuilt on first use, included in the shell's 2 GiB cache budget and clear actions. |
| `xemu/hle/` | Yes | Core2 HLE shader/pipeline caches and scratch data; the `hle_spirv/`, `hle_spirv-vk11/`, `hle_pipeline_cache/`, `hle_pipelines/` and legacy `hle_pipeline_cache.bin` cache files share the shell's 2 GiB budget, size readout, clear actions and per-title cache panel; other scratch files are left alone. |
| `xemu/hdd/` | No, unless you accept losing Core2 saves | Core2 memory filesystem (`Partition0`..`Partition2`, `eeprom.bin`), the planned MAC in `eeprom.mac` before the first run (Core2 removes it after creating `eeprom.bin`), and `imported/` source-key notes for saves accepted by the kernel. `Partition2/xboxdash.xbe` is the dashboard booted by `--dashboard none` when the manifest lists `dashboard`. Not interchangeable with the primary core's HDD image. |
| `xemu/mu/` | Only while no card is attached | Working copy of each attached Core2 card (`slot0`..`slot7`, plus `.raw` metadata); the card is written back into the FATX image chosen in `MemoryCards` on eject and on a clean stop. Deleting it while a card is attached loses unsaved card changes. |
| `xemu/savestates/` | No, unless you accept losing Core2 save states | Core2 save states; not readable by the primary core. |
| `xemu/shaders/` | Yes | Optional Core2 shader presets; `--preset` resolves relative `.slangp` paths from here and beside `XGridCore2.exe`. |
| `xemu/*_snapshots.qcow2` | No, unless you accept losing save states | Contains the snapshot store. |

## Downloaded updates

The **Download update** action stores the verified release file outside the
shell data folder, under the platform local application-data folder:

| Platform | Download folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\XGrid\updates\<version>\` |
| Linux | `~/.local/share/XGrid/updates/<version>/` |
| macOS | the platform local application-data folder under `XGrid/updates/<version>` |

The folder contains the installer, AppImage or DMG and nothing else. It is safe
to delete after the update; XGrid downloads the file again when asked.

`XGrid/updates/` also holds the shared `update-state.json`, the detached apply
helper under `helper/`, the installer log and the one previous version kept for
rollback under `rollback/<previous-version>/`. Those files are local
application files, never the shell data folder, and can be removed after no
update is pending. `XGRID_UPDATE_STATE_PATH` overrides the state file path for
isolated tests.

## Save states

Save states are QEMU/xemu snapshots, not files in the shell data folder:

- when the HDD image is writable, snapshots live inside the HDD qcow2 image;
- when the HDD is raw, read-only or absent, they live in
  `xemu/xbox_snapshots.qcow2`;
- a Chihiro launch uses `xemu/chihiro_snapshots.qcow2`.

Quick slots use `xgrid-slot-<TITLEID>-1` to `-4`; the legacy global names
`xgrid-slot-1` to `xgrid-slot-4` remain loadable. The rotating automatic
session pair is `xgrid-session` and `xgrid-session-backup`. Metadata, labels and
previews live beside the core configuration in `xemu/`. See
[Save states](../guides/save-states.md).

## Firmware, HDD and games

XGrid never copies or moves firmware, HDD images or game images into its data
folder. Those stay at the paths you choose in Settings. The shell records only
the paths in `settings.json`.

A portable install therefore needs:

1. the application folder;
2. the data folder (or a portable `--data-dir` folder);
3. your firmware and HDD images;
4. your game folders.

## Backup and restore

Back up:

- `settings.json` for configuration, favorites and play time;
- `library-state.json` for collections, notes, flags and custom titles;
- `play-history.json` if you want to keep the History page;
- the HDD image and its snapshot store for save states;
- `covers/` if you curated local artwork;
- `cheats/` if you want to keep saved watch lists, freezes and scripted cheats;
- `trainers/` if you want to keep your console trainer files and option states;
- `texture-packs/` if you want to keep your replacement texture packs and enable
  states (keep copies of any edited `texture-dumps/` files you use);
- `patches/` if you want to keep your per-title patch files;
- `mods/` if you want to keep your community mods;
- `screenshots/` if you want the captures;
- `recordings/` if you want the videos and input recordings.

You do not need to back up `xemu.toml`, the shader cache, `covers-cache/` or
`compatibility.json`.

To restore, put the files back in the same layout and start XGrid. A missing
cache or generated core file is recreated. A corrupt settings file is moved to
`settings.json.bak` and defaults are used; a corrupt library state is moved to
`library-state.json.bak` and the curated metadata starts empty. The game images,
firmware and HDD image are never copied into the data folder.

## Permissions

The shell needs read and write access to the data folder, the HDD image and the
snapshot store. A read-only application folder is fine; a read-only data folder
prevents settings, screenshots and cache writes. On Linux, check ownership and
the Unix execute bit on the application and core binaries.

## Related pages

- [Configuration](configuration.md)
- [Installation](../getting-started/installation.md)
- [Updating](../getting-started/updating.md)
- [Troubleshooting](troubleshooting.md)
