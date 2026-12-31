# Repository layout

```text
XGrid.sln                     solution
Directory.Build.props         shared build settings (warnings as errors, version)
src/
  XGrid.Frontend.Avalonia/    the desktop shell
  XGrid.Localization/         embedded locale catalogs and UI text lookup
  XGrid.Core.Xemu/            shell ↔ core integration
  XGrid.Diagnostics/          Serilog, bug reports, statistics, updates, donations
  XGrid.Input/                pad model and mapping
  XGrid.Xbe/                  XBE header/certificate reader
  XGrid.XboxFs/               FATX/XDVDFS readers
  XGrid.Cli/                  validation CLI (managed oracle harness)
  XGrid.Core/                 managed reference machine
  XGrid.Cpu/                  managed CPU oracle
  XGrid.Memory/               managed memory oracle
  XGrid.Storage/              managed storage oracle
  XGrid.Bus/                  managed device oracle
  XGrid.Nv2a/                 managed GPU oracle
  XGrid.GpuGl/                managed GL oracle
  XGrid.Graphics/             managed graphics helpers
  XGrid.Audio/                managed audio oracle
core/
  xgrid-core/                 XGrid's native additions
  hw/xbox/chihiro/            ported Sega Chihiro machine
  block/blkmemory.c           Chihiro DIMM memory-backed block driver
  xemu-patches/               patch record for upstream edits
  XEMU_VERSION, XEMU_COMMIT   lineage base markers
  XEMU_REVIEWED_COMMIT        selective-port review watermark
  dependencies.json           native dependency inventory
  msys2-packages.lock         Windows build-host package lock (MINGW64)
  xbased-clang64-packages.lock Windows Core2 build-host package lock (CLANG64)
  XGrid.Xemu.Tree.csproj      solution anchor for the native build
  dist/                       native build output (git-ignored)
tests/                        unit, integration and compatibility tests
tools/                        diagnostics and oracle tooling
benchmarks/                   BenchmarkDotNet projects
scripts/                      build, test, format, core, package and check scripts
docs/                         documentation site and reference
wiki/                         GitHub-wiki-ready pages
data/                         local firmware/media (git-ignored)
```

## Product layer

- `src/XGrid.Frontend.Avalonia` - the shell. Cover matching, the local index and
  the online catalog client live in `Services/Covers/`. The Avalonia tree
  localization pass lives in `Localization/`.
- `src/XGrid.Localization` - embedded JSON locale catalogs and the runtime
  lookup used by the shell and command-line locale override.
- `src/XGrid.Core.Xemu` — launch planning, generated configuration, process
  hosting, display/input sinks, playback and save-state wrappers.
- `src/XGrid.Diagnostics` — Serilog configuration, the warning/error bug-report
  queue, the startup statistics call, the GitHub update check, the verified update download and the donation
  verification client.
- `core/` — the native core tree.
- `scripts/build-native-xemu.ps1` — core build (Windows/MSYS2).
- `scripts/build-native-xemu.sh` — core build (Linux).
- `scripts/build-native-xbased.ps1` — secondary xbased core (Core2) build
  (Windows CLANG64).
- `scripts/build-native-xbased.sh` — secondary xbased core (Core2) build
  (Linux/macOS).
- `scripts/xemu-upstream-audit.ps1` — classify an upstream release against
  XGrid-owned paths.
- `scripts/xemu-owned-paths.txt` — native modules and paths the audit must
  treat as XGrid-owned.
- `scripts/msys2-lock.ps1` — record or verify the Windows build-host packages.
- `scripts/package.ps1` — release tree.
- `scripts/package-covers.ps1` — build the cover catalog with ffmpeg.
- `scripts/publish-covers.ps1` — mirror the cover catalog to R2 with rclone.

## Validation layer

The managed validation oracle projects (`XGrid.Core`, `XGrid.Cpu`,
`XGrid.Memory`, `XGrid.Storage`, `XGrid.Bus`, `XGrid.Nv2a`, `XGrid.GpuGl`,
`XGrid.Graphics`, `XGrid.Audio`) and `XGrid.Cli` are retained as a **reference
oracle** for regression tests and differential checks. They are not part of the
shipped emulator.

`tests/` covers both layers. The tests are designed to run without firmware or
game data. See [Testing](testing.md).

## Documentation

- `docs/` — the user manual, reference, development notes and legal pages. The
  Docsify entry point is `docs/index.html`; the sidebar is `docs/_sidebar.md`.
- `wiki/` — shorter GitHub-wiki pages that link to the full manual.
- `README.md` — project landing page and quick start.
- `CONTRIBUTING.md`, `SECURITY.md` — repository policies.

## Rules

- `data/`, `dist/`, `publish/`, `cores/` (per-RID core staging) and native build
  trees are git-ignored.
- Never commit firmware, BIOS images, EEPROMs, HDD images or game data.
- Core edits belong in `core/xgrid-core/`; upstream file edits are recorded in
  `core/xemu-patches/`.
- Keep documentation next to the behavior it describes.
- `References2/`, when present, is a read-only oracle. Do not modify it.
