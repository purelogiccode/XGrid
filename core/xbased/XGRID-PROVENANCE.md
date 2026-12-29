# xbased source provenance

This tree is a source import of **xbased 1.4.10**, the fallback emulation core
used by XGrid for titles that do not run well on the xemu-lineage core.

- Upstream: <https://github.com/crazyriddler/xbased>, version **1.4.10**
  (2026-12).
- License: **GPL-3.0-or-later** (`COPYING`). The third-party parts under
  `licenses/` and the per-file copyright/license notices in `native/`, `hw/`,
  `tests/`, `tools/` and `shaders/` keep their original terms.
- Imported from the read-only reference snapshot in
  `References2/xbased-1.4.10`; the upstream sources in this directory are
  unmodified.

## What is included

`hw/`, `native/`, `licenses/`, `shaders/`, `tests/`, `tools/` and the upstream
root files (`COPYING`, `LICENSE`, `BUILDING.md`, `README.md`, `CHANGELOG.md`,
`.clang-format`) are the upstream sources needed to build and test the core.

## What is left out

The upstream repository's `cheats/`, `mods/`, `docs/`, `android/` and
`.github/` directories are not imported: they are runtime data, user
documentation and the Android/GitHub packaging of xbased's own dashboard.

## XGrid additions

XGrid does not use xbased's dashboard. The XGrid fallback core host lives in
`core/xgrid2/` and builds `XGridCore2.exe` by `scripts/build-native-xbased.ps1`. Any
change made to a file under `core/xbased/` is recorded as a patch in
`core/xbased-patches/`.

The core's third-party build dependencies are not committed; the build script
fetches them at the pinned revisions in `core/xbased/tools/fetch_deps.sh`.
