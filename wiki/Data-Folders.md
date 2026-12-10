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

## Layout

```text
<data>/
  settings.json
  settings.json.bak
  settings.json.newer
  renderer-state.json
  play-history.json
  covers/
  covers-cache/
  chihiro-cache/
  patches/
  screenshots/
  recordings/
  xemu/
    xemu.toml
    xgrid.log
    xgrid-control.port
    xgrid-session.json
    xgrid-crash.json
    audio.wav
    shader-cache/<title>/       keyed by title id + XBE timestamp/size
    xbox_snapshots.qcow2
    chihiro_snapshots.qcow2
```

`screenshots/` holds F8 captures and `recordings/` holds F9 videos and `.xgin`
input recordings. `patches/` holds optional
user-supplied per-title JSON patch files. `xgrid-control.port` is a transient
file that tells the shell which loopback port the separate core is using; it is
removed on a clean stop. `xgrid-session.json` records the current automatic
session generation and its compatibility, so keep it so Quick Resume restores
the correct generation and checks the core build, title and HDD. `covers-cache/`,
`chihiro-cache/`, `shader-cache/` and `xemu.toml` are safe to delete and are
rebuilt. `renderer-state.json` records the last Vulkan launch result; AUTO stays
on OpenGL after a failure until Vulkan is selected explicitly or the file is
removed. Save states live in the HDD image, or in `xbox_snapshots.qcow2` when
the HDD cannot hold them; a Chihiro launch uses its own snapshot store.

Firmware, HDD images and games are never copied into the data folder. Only their
paths are stored in `settings.json`.

## Backup

Back up `settings.json`, `play-history.json`, the HDD image and its snapshot store, local covers,
screenshots and recordings if you need them. You do not need the caches or
generated core files.

See the full map in the
[data-folder reference](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/data-folders.md).
