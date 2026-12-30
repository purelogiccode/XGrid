# 0001 - remove xbased dashboard and front-end UI

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/` and `core/xgrid2/`
- Reason: XGridCore2 is the only host for the fallback core; the Avalonia shell
  owns every user-facing screen. The tracked xbased tree should contain only
  the emulation core and its presentation support.

## Removed from the tracked core

- `native/app/ui/**` — xbased dashboard, settings, library, cheats UI, input
  mapping UI, i18n strings, fonts and other UI-only assets.
- `native/app/` front-end files — `win_main.c`, `win_mods.*`, `win_auto.*`,
  `win_devctl.*`, `win_devhost.c`, `win_session.*`, `win_game.*`, `leakcheck.*`,
  `osd.c`, `presets.*`, `shader_opts.*`, `soundtracks.*`, `wma_win.cpp`,
  `touch.*`, `gpu_driver.*`, `mod_fit.*`, `mod_jmp.*`, `desk.h`, `share_sdl.h`,
  `version.h.in`, `win/`, `mac/` and `uwp/`.
- `native/cmake/app_win.cmake`, `native/cmake/macos_icns.cmake` and
  `native/cmake/macos_sign.cmake` — the xbased executable/build targets.
- `native/compat/android/` and `native/third_party/adrenotools/` — Android app
  lifecycle and its custom GPU-driver loader.
- `native/third_party/stb/stb_image.h` and `stb_truetype.h` — UI image/font
  loaders (`stb_image_write.h` remains, used by the core HLE screenshot path).
- `tests/native/app/` — UI-only tests (`cover_own_test`, `xemu_resign_test`).
- `tools/brand/`, `tools/db/`, `tools/mods/` and `tools/release/` — icon, UI
  database, mod-authoring and xbased release packaging tools.
- `README.md`, `BUILDING.md`, `CHANGELOG.md` — upstream dashboard application
  documentation; `COPYING`, `LICENSE` and `XGRID-PROVENANCE.md` are kept.
- `shaders/README.md` was trimmed to the preset provenance/license table; the
  xbased dashboard option instructions are removed.

## Moved to the XGrid host (`core/xgrid2/`)

- `native/app/present.c` -> `core/xgrid2/present.c` (include updated;
  presentation code unchanged).
- `native/app/vsync.c` -> `core/xgrid2/vsync.c` (include updated).
- `native/app/win_aslr.c` and `.h` -> `core/xgrid2/win_aslr.c` and `.h`
  (include updated).
- `native/app/app.h` -> `core/xgrid2/present.h` (trimmed to the presentation,
  OSD hook and vsync declarations XGridCore2 uses).

## Other edits

- `core/xbased/native/CMakeLists.txt`: removed the xbased executable include and
  the `XBASED_DEVCTL` option; removed the removed `xbased` target from platform
  compat helper calls.
- `core/xbased/native/cmake/macos.cmake`: updated a stale host comment.
- `core/xbased/tools/native/host-tests.sh`: removed the two removed UI tests and
  the SDL app-test setup.
- `core/xgrid2/CMakeLists.txt` and `core/xgrid2/xgrid_main.c`: build and link
  the moved presentation, vsync and ASLR files; call `xb_aslr_check()` and
  `nc_vsync_start()` from the host entry point.
- `core/xgrid2/CMakeLists.txt` comments now state the tracked tree has no
  xbased dashboard target.
