# xbased source provenance

This tree is a source import of **xbased 1.4.10**, the fallback emulation core
used by XGrid for titles that do not run well on the xemu-lineage core.

- Upstream: <https://github.com/crazyriddler/xbased>, version **1.4.10**
  (2026-12).
- License: **GPL-3.0-or-later** (`COPYING`). The third-party parts under
  `licenses/` and the per-file copyright/license notices in `native/`, `hw/`,
  `tests/`, `tools/` and `shaders/` keep their original terms.
- Imported from the read-only reference snapshot in
  `References2/xbased-1.4.10`, then trimmed to the emulation core used by the
  XGrid fallback host. The import and removals are recorded in
  `core/xbased-patches/`.

## What is included

`hw/`, `native/` core libraries (`core`, `cpu`, `dev`, `hle`, `kernel`, `net`,
`state`, `arcade`, `compat`, `cmake`, `third_party`), `licenses/`, `shaders/`,
`tests/` (core tests), `tools/fetch_deps.sh` and `tools/native/`, plus
`COPYING`, `LICENSE` and `.clang-format`.

## What is left out

The upstream repository's `cheats/`, `mods/`, `docs/`, `android/` and
`.github/` directories are not imported: they are runtime data, user
documentation and the Android/GitHub packaging of xbased's own dashboard.

xbased's dashboard and front-end UI are also removed from this tree: its
`native/app/ui/`, `native/app/win_*`/`mac`/`uwp` app targets, UI-only assets,
UI tests and release/mod tooling are not part of XGridCore2. The presentation
layer that XGridCore2 needs (`present.c`, `vsync.c`, `win_aslr.c/.h` and a
trimmed `present.h`) now lives in `core/xgrid2/`. There is no `xbased`
executable target here; only the core libraries, the host tests and the
dependency fetcher remain.

## XGrid additions

The XGrid fallback core host lives in `core/xgrid2/` and builds
`XGridCore2.exe` by `scripts/build-native-xbased.ps1` on Windows or
`XGridCore2` by `scripts/build-native-xbased.sh` on Linux and macOS. Any change
made to a file under `core/xbased/` is recorded as a patch in
`core/xbased-patches/`.

The core's third-party build dependencies are not committed; the build script
fetches them at the pinned revisions in `core/xbased/tools/fetch_deps.sh`.
