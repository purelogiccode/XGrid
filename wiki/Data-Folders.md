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
  covers/
  covers-cache/
  screenshots/
  xemu/
    xemu.toml
    xemu.log
    audio.wav
    d3d11-shader-cache/
    xbox_snapshots.qcow2
    chihiro_snapshots.qcow2
```

`screenshots/` holds F8 captures. `covers-cache/` and `xemu.toml` are safe to
delete and are rebuilt. Save states live in the HDD image, or in
`xbox_snapshots.qcow2` when the HDD cannot hold them; a Chihiro launch uses its
own snapshot store.

Firmware, HDD images and games are never copied into the data folder. Only their
paths are stored in `settings.json`.

## Backup

Back up `settings.json`, the HDD image and its snapshot store, local covers and
screenshots if you need them. You do not need the caches or generated core files.

See the full map in the
[data-folder reference](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/data-folders.md).
