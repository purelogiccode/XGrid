# Release licensing

An XGrid release is a GPL binary distribution. The package must carry the license
set and the corresponding source must be available.

## What every archive carries

- `COPYING` — the GPL-2.0 text.
- `LICENSE` — the project notice.
- `THIRD_PARTY_NOTICES.md` — every redistributed component and ported file.
- `README.md`, `RELEASE-NOTES.md`, `VERSION`.

Checksums and `package-manifest.json` are published beside the archives.

## The Windows core package

The `win-x64` and `win-arm64` bundles also redistribute:

- `XGrid.Cli.exe` - the validation CLI;
- `XGridCore.exe`;
- `xgrid-core.json`;
- the runtime DLLs those binaries import;
- `core/xgrid/presets/` (the bundled CRT and video-signal shader presets);
- `core/xgrid/librashader.dll` (the pinned MPL-2.0 shader-preset runtime,
  fetched and SHA-256 verified by the release workflow).

The core is GPL-2.0; the runtime DLLs keep their own licenses. The notices list
them, including the LGPL-3.0-or-later libraries that make the combined package
GPL-3.0-or-later where included. `licenses/MPL-2.0.txt` covers the librashader
runtime; the bundled presets retain their per-file GPL-2.0-or-later, MIT and
public-domain notices in `core/xgrid/presets/` and in `THIRD_PARTY_NOTICES.md`.
The video-signal presets are GPL-2.0-or-later (`ntsc-simple` by DariusG).

The fallback core `XGridCore2.exe` is GPL-3.0-or-later, built from the trimmed
xbased core in `core/xbased/` (dashboard/UI removed; see
`core/xbased-patches/`). Its archive carries the xbased source tree's
`COPYING` and `licenses/` notices; it is a separate program from the
xemu/QEMU core.

## The Linux core package

The `linux-x64` archive also redistributes:

- `XGrid.Cli` — the validation CLI;
- `XGridCore` - the standalone core;
- `xgrid-core.json` — the renderer/audio capability manifest;
- `core/xgrid/presets/` - bundled shader presets;
- `core/xgrid/librashader.so` when the optional runtime was built beside it;
- `LICENSE.txt` — the core's generated component license summary.

The core links the host's system libraries (SDL3, GLib, libepoxy, zstd, LZ4 and
the rest) rather than bundling them, so those libraries are not redistributed
with the archive and keep their own upstream licenses on the host. The core
source is the same tracked `core/` tree.

## The Linux AppImage

The AppImage redistributes the published frontend and core plus the core's
non-system libraries under `usr/lib/xgrid/lib`. Those libraries keep their
upstream licenses, which `THIRD_PARTY_NOTICES.md` records; host GL, X11/Wayland,
audio and udev libraries are not bundled.

## The macOS application

The DMG redistributes the shell, the `XGrid.Cli` validation CLI and the core
inside `XGrid.app`, including the bundled shader presets beside the core and the
core's non-system libraries under `Contents/MacOS/core/xgrid/libs` (plus the
optional `librashader.dylib` when built). Those libraries keep their upstream
licenses, which `THIRD_PARTY_NOTICES.md` records.
The bundle is ad-hoc signed and not notarized.

## Source

The corresponding source is this repository at the released tag:

- the Avalonia shell and integration projects under `src/`;
- the tracked core under `core/`;
- XGrid's native additions under `core/xgrid-core/`;
- the upstream edit record under `core/xemu-patches/`;
- the secondary xbased core source under `core/xbased/` and its edit record
  under `core/xbased-patches/`;
- the build scripts under `scripts/`.

See [Source availability](source-availability.md).

## Verification

```powershell
pwsh -File scripts/package.ps1
pwsh -File scripts/package-verify.ps1
```

`package-verify.ps1` checks license completeness, archive contents, the bundled
core, checksums and the manifest. It also verifies that the release commit
tracks the secondary core source (`core/xbased/`) and patch record
(`core/xbased-patches/`), and rejects archives carrying firmware or
disc-image files such as `.bin`, `.chd`, `.iso`, `.xiso`, `.cci`, `.zar` and
`.qcow2`.

## What must not ship

- BIOS/flash ROM images;
- MCPX boot ROMs;
- EEPROM dumps;
- HDD images;
- game discs or extracted game data;
- code-signed binaries claiming to be official unless they are.

## Dependency license texts

The full license texts of the redistributed libraries ship in `licenses/` in
every release archive. `licenses/README.md` maps each component to its text; the
copyright lines remain in `THIRD_PARTY_NOTICES.md`. The package gate requires
every text in the folder in every archive.

When a dependency's license text changes, or a component is added or removed,
update the folder and the mapping in the same change.

## Changes to the license set

If a release adds or removes a redistributed component:

1. update `THIRD_PARTY_NOTICES.md`;
2. update this page and [Licensing](licensing.md);
3. re-run the package gate;
4. record the change in the release notes.

## Not legal advice

Review the actual license texts before distributing a modified build.

## Related pages

- [Licensing](licensing.md)
- [Source availability](source-availability.md)
- [Releasing](../development/releasing.md)
