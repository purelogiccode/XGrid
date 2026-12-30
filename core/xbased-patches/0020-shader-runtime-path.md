# 0020 - Custom librashader runtime path

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/slang.c`,
  `core/xbased/hw/xbox/hle/vk/slang.h`,
  `core/xbased/native/third_party/librashader/librashader_ld.h`
- Reason: Core2 only loaded librashader beside its executable or from the
  platform search path, so the shell's **Settings → Graphics → Shader runtime**
  path (`XGRID_LIBRASHADER`) was rejected for Core2 while it worked on the
  primary core.

## Change

- The HLE slang loader checks `XGRID_LIBRASHADER` first. The override must name
  an existing regular file (`GetEnvironmentVariableW`/`GetFileAttributesW` with
  wide paths on Windows, `g_file_test`/`dlopen` on POSIX); an invalid or missing
  override falls through to the programme folder and platform search as before.
  The ready/failure diagnostics mention the override and program folder, and
  the header comment documents the lookup order.
- The vendored `librashader_ld.h` already guarded its Unix `_LIBRASHADER_LOAD`
  default for xbased's own loader; the Windows and macOS defaults now use the
  same `#ifndef` guard so the custom loader is not overwritten by a macro
  redefinition.
- `XGridCore2` already receives `XGRID_LIBRASHADER` from the shell's shared
  launch environment, so no extra host option is needed. Core2's manifest
  advertises `shader-runtime`; Settings keeps the selected path for Core2, and
  the launch plan clears it when a secondary manifest lacks the feature.
- No new dependencies or license changes.
