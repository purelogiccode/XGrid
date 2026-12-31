# Releasing

XGrid releases are portable archives built from one versioned source tree.

## Version

For the end-to-end sequence, use the
[release checklist](release-checklist.md).

The product version has one source: `Directory.Build.props` (`<Version>`). The
CLI, the frontend About page and the release packages read the same value.

Release notes must exist at:

```text
docs/release-notes/v<version>.md
```

The release notes index is [`docs/release-notes/index.md`](../release-notes/index.md).

## Build the release tree

```powershell
pwsh -File scripts/package.ps1
```

Optional:

```powershell
pwsh -File scripts/package.ps1 -Version 0.6.0 -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64
```

The script publishes the frontend and CLI as one self-contained bundle for:

- `win-x64`
- `win-arm64`
- `linux-x64`
- `linux-arm64`
- `osx-arm64`

It writes deterministic archives with fixed timestamps, sorted entries, the
license set, release notes, `VERSION`, per-RID checksums and
`package-manifest.json`.

For a Windows core, `package-manifest.json` also records every shipped
`core/xgrid/*.dll` name, version resource and SHA-256 under `core.libraries`.
Verification fails when the archive and that record disagree, so the dependency
inventory stays visible in the release artifacts.

When the secondary xbased core is staged for any RID, `package-manifest.json`
records it under `core2` (`name: xbased`, version, build, `path: core/xgrid2`
and the RIDs that ship it). A bundle that ships Core2 carries `XGridCore2.exe`,
`xgrid-core.json`, `librashader.dll` (or the platform library), `COPYING`,
`LICENSE` and `shaders/` with the built-in presets; `package-verify.ps1` checks
all of those, the Core2 manifest identity and the executable architecture.
Archives without Core2 files must not be listed in `core2.rids`. The
`native-media.yml` workflow stages Core2 for `win-x64` and `linux-x64`
automatically; `scripts/stage-release-bundle.sh` copies an optional staged
`xgrid2/` folder into Linux AppImage and macOS bundle stages.

The release workflow also generates `sbom-native.cdx.json` from the native
manifest and host lock, runs `osv-scanner` against it, and attaches both files
to the release. See [Native dependencies](dependencies.md).

### Bundled core and CLI

A bundle carries the validation CLI and the core when a build for that RID is
available:

```text
# win-x64 and win-arm64
XGrid.exe
XGrid.Cli.exe
core/xgrid/XGridCore.exe
core/xgrid/xgrid-core.json
core/xgrid/librashader.dll
core/xgrid/presets/*.slangp
<runtime DLLs>

# linux-x64 and osx-arm64
XGrid
XGrid.Cli
core/xgrid/XGridCore
core/xgrid/xgrid-core.json
core/xgrid/LICENSE.txt
core/xgrid/presets/*.slangp

# osx-arm64 additionally carries the bundled Homebrew runtime libraries
core/xgrid/libs/*.dylib
```

[Build the core first](building.md) on its own host:

```powershell
pwsh -File scripts/build-native-xemu.ps1   # Windows
pwsh -File scripts/fetch-librashader.ps1 -Rid win-x64 -Destination core/dist
pwsh -File scripts/fetch-librashader.ps1 -Rid win-arm64 -Destination cores/win-arm64
```

```bash
bash scripts/build-native-xemu.sh          # Linux
bash scripts/build-native-xemu-macos.sh    # macOS Apple Silicon
```

The packager requires `librashader.dll` and the bundled presets in every
Windows core, and the four `.slangp` presets in every bundled core. Linux and
macOS load a separately built `librashader.so` or `librashader.dylib` from
beside each core or `XGRID_LIBRASHADER`; those runtimes are not downloaded by
the packaging scripts.

The default lookup is `core/dist`, which matches the host's RID. To package
several RIDs from one host, build each core on its platform and collect the
outputs in per-RID folders, then pass the parent directory:

```text
cores/
  win-x64/       # core/dist from Windows x64 (with librashader.dll and presets/)
  win-arm64/     # core/dist from Windows ARM64 (with librashader.dll and presets/)
  linux-x64/     # core/dist from Linux x64 (with presets/)
  linux-arm64/   # core/dist from Linux ARM64 (with presets/)
  osx-arm64/     # core/dist from macOS Apple Silicon (with presets/)
```

```powershell
pwsh -File scripts/package.ps1 -CoreRoot cores
```

The packager refuses a requested `win-*`, `linux-*` or `osx-*` bundle without
its core. For `osx-arm64`, pass `-MacBundleRoot` with a portable bundle staged
on Apple Silicon so the archive carries the bundled Homebrew runtime dylibs;
building on macOS also bundles the core automatically. `-SkipCore` is a
development escape and produces bundles that cannot emulate;
`package-verify.ps1` accepts that tree only with `-SkipCoreCheck`.

The secondary xbased core is optional per RID. Stage its build output as an
`xgrid2/` subfolder beside the primary core output, for example
`cores/win-x64/xgrid2/` with `XGridCore2.exe`, `xgrid-core.json`,
`librashader.dll`, `COPYING`, `LICENSE` and `shaders/`; without `-CoreRoot`, the
host's `core/dist/xgrid2/` is used when its RID matches the bundle. A bundle
without a staged `xgrid2/` folder does not ship Core2, and the `core2` manifest
object lists only the RIDs that do.

```text
cores/
  win-x64/
    XGridCore.exe
    xgrid-core.json
    presets/
    xgrid2/
      XGridCore2.exe
      xgrid-core.json
      librashader.dll
      COPYING
      LICENSE
      shaders/
```

### Linux AppImage

Build the AppImage on the Linux host that also built the core, using the
published frontend directory from `publish/frontend/<rid>/` or the extracted
`XGrid-linux-<arch>.tar.gz` bundle when packaging on another host:

```bash
bash scripts/build-linux-appimage.sh \
  --source publish/frontend/linux-x64 \
  --output /tmp/XGrid-linux-x64.AppImage
```

Set `APPIMAGETOOL` or pass `--tool` when `appimagetool` is not in `PATH`.
Repeat on the ARM64 host for `linux-arm64`. Build Linux x64 media on Ubuntu
22.04 (glibc 2.35) and Linux ARM64 media on Ubuntu 24.04 (glibc 2.39):
`build-linux-appimage.sh` bundles the host's non-system libraries, so building
on a newer distribution raises the runtime glibc requirement. Stage the results
under the parent directory passed to `-AppImageRoot`:

```text
appimages/
  linux-x64/XGrid-linux-x64.AppImage
  linux-arm64/XGrid-linux-arm64.AppImage
```

```powershell
pwsh -File scripts/package.ps1 -CoreRoot cores -AppImageRoot appimages
```

The package verifier checks the AppImage ELF machine, SHA-256 sum, per-RID
checksum file and manifest row.

### macOS portable bundle and DMG

Stage the portable bundle on the Apple Silicon host. It publishes the frontend
and CLI, copies the core into `core/xgrid/`, and runs
`scripts/bundle-macos-dylibs.sh` to copy the core's Homebrew runtime libraries
into `core/xgrid/libs/`, rewrite the install names to
`@executable_path/libs/`, deduplicate the rpath and re-sign the Mach-O files
ad-hoc:

```bash
bash scripts/stage-release-bundle.sh \
  --rid osx-arm64 \
  --core wt-data/release-cores/osx-arm64 \
  --version <version> \
  --output wt-data/mac-bundles/osx-arm64
```

Place the staged bundle under the parent directory passed to `-MacBundleRoot`;
the Windows release job consumes it when it archives the portable tree:

```text
mac-bundles/
  osx-arm64/
    XGrid
    XGrid.Cli
    core/xgrid/XGridCore
    core/xgrid/libs/*.dylib
```

```powershell
pwsh -File scripts/package.ps1 -CoreRoot cores -MacBundleRoot mac-bundles
```

Build the app bundle and DMG from the same staged portable bundle (or pass
`--source publish/frontend/osx-arm64 --core <core>` to let the script bundle a
raw core itself):

```bash
bash scripts/build-macos-dmg.sh \
  --source wt-data/mac-bundles/osx-arm64 \
  --output wt-data/dmg/osx-arm64/XGrid-osx-arm64.dmg \
  --version <version>
```

The script writes `Info.plist` and the icon, signs the application ad-hoc and
creates a compressed DMG. It is not notarized. Stage the DMG under the parent
directory passed to `-MacDmgRoot`:

```text
dmg/
  osx-arm64/XGrid-osx-arm64.dmg
```

```powershell
pwsh -File scripts/package.ps1 -CoreRoot cores -MacBundleRoot mac-bundles -MacDmgRoot dmg
```

The package verifier checks the DLL/dylib library sets of the bundled cores, the
portable archive and DMG checksums, their per-RID checksum files, the manifest
rows, the portable dylib directory and the `koly` DMG trailer.

### Compatibility gate

Run the packaged bundles through the
[compatibility matrix](../reference/compatibility-matrix.md) on their native
hosts before a release. The matrix covers boot, picture, input and save-state
evidence; record each tested title and any `No frame` result in the release
checklist or notes.

The packager strips Windows and Linux cores when the packaging host matches
their platform. A cross-staged Linux core is packaged as supplied; strip it on
its own host first if size matters. The macOS portable archive is produced from
the staged bundle, so its core is already signed with bundled dylibs. The gate
warns but accepts an unstripped core.

## Verify

```powershell
pwsh -File scripts/package-verify.ps1
pwsh -File scripts/package-smoke.ps1 -Dist dist -Rid win-x64
```

The same gate runs at the end of `scripts/package.ps1`. A release host runs it
for the five release RIDs; the tree carries five bundles, two Windows
installers, two Linux AppImages, the macOS DMG, the per-RID and combined
checksum files and `package-manifest.json`.

The gate checks:

- license files in every archive;
- notices coverage for ported files;
- expected archives for every RID;
- executable presence, magic and Unix execute bits;
- no symbols or firmware/game data;
- SHA-256 sums and manifest;
- the Windows CLI `--version`;
- the bundled core for every RID the manifest names, including its runtime
  libraries and license text where the platform needs them;
- that a Windows, Linux or macOS release tree really contains those cores;
- that the package manifest version matches the requested version, the tree was
  not dirty and the recorded commit is the current `HEAD`.

Package the release from the clean commit that will be tagged. If a
documentation or packaging change lands after the build, repackage rather than
tagging the stale `dist` tree.

## Publish

The release artifact is the local `dist/` tree produced by `scripts/package.ps1`,
because it is the path that bundles and verifies the per-platform cores.

```text
dist/
  XGrid-<rid>.zip|.tar.gz
  XGrid-Setup-win-<arch>.exe
  XGrid-linux-<arch>.AppImage
  XGrid-osx-arm64.dmg
  SHA256SUMS-<rid>.txt
  SHA256SUMS.txt
  package-manifest.json
```

When the tree is final:

1. Tag the clean commit (`git tag -a v0.6.0 -m "XGrid 0.6.0"`).
2. Create a draft release and upload the verified tree:

   ```powershell
   gh release create v0.6.0 dist/* --draft --title "XGrid 0.6.0" `
     --notes-file docs/release-notes/v0.6.0.md
   ```

3. Inspect the assets and checksums, then publish the draft.

### CI release workflow

The manual `release.yml` workflow is the CI path for the same single bundles. It
verifies the source on Windows and Linux, generates the SPDX and native SBOMs,
consumes the native media artifacts, repackages every bundle with
`scripts/package.ps1`, runs `package-verify.ps1`, smoke-tests the Windows x64
and ARM64 installers, both AppImages, the DMG and the macOS portable archive,
then drafts or publishes the release.

The artifacts come from `native-media.yml`, which builds every native product on
hosted runners. Dispatch it from the commit that will be tagged and keep its run
ID:

```powershell
gh workflow run native-media.yml -f version=0.6.0
gh run list --workflow native-media.yml --limit 1
```

It uploads:

```text
xgrid-cores/
  win-x64/       # core/dist: XGridCore.exe, xgrid-core.json, librashader.dll, presets/, DLLs
    xgrid2/      # Core2: XGridCore2.exe, xgrid-core.json, librashader.dll, COPYING, LICENSE, shaders/
  win-arm64/     # same layout (Core2 optional)
  linux-x64/     # XGridCore, xgrid-core.json, LICENSE.txt, presets/
    xgrid2/      # Core2: XGridCore2, xgrid-core.json, librashader.so, COPYING, LICENSE, shaders/
  linux-arm64/   # same layout (Core2 optional)
  osx-arm64/     # XGridCore, xgrid-core.json, LICENSE.txt, presets/ (Core2 optional)

xgrid-appimages/
  linux-x64/XGrid-linux-x64.AppImage
  linux-arm64/XGrid-linux-arm64.AppImage

xgrid-dmg/
  osx-arm64/XGrid-osx-arm64.dmg

xgrid-macos-bundle/
  osx-arm64/     # staged portable bundle with core/xgrid/libs/*.dylib
```

The producer builds the Windows cores under MSYS2 (MINGW64 and CLANGARM64), the
Linux cores against SDL3 3.4.x, and the macOS core with Homebrew. It also builds
the optional Core2 for Windows x64 under CLANG64 and Linux x64 on the Ubuntu
22.04 baseline with its librashader runtime, running its host tests, and stages
those folders under `cores/<rid>/xgrid2/`. It runs the `-audio-drivers` probe on
every primary core. Hosted runners have no OpenGL 4.0 context, so the null run
is a GPU-host check (see
[Quality gates](quality-gates.md#native-core-smoke)). The same run ID owns all
four artifacts.

Dispatch the release with the tag and the producer's run ID:

```powershell
gh workflow run release.yml `
  -f tag=v0.6.0 `
  -f cores_run_id=<run> `
  -f appimage_run_id=<run> `
  -f dmg_run_id=<run> `
  -f publish=false
```

The workflow repackages the managed bundles, so the artifact names and layout
are the same as the local `dist/` tree. The installers, AppImages, DMG and
macOS portable archive are checked on their native runners before the release
job can run.

## Licensing checklist

- `COPYING` is the GPL-2.0 text.
- `LICENSE` is the project notice.
- `THIRD_PARTY_NOTICES.md` covers every redistributed component and ported file.
- The core source and `core/xemu-patches/` are available with the release.
- `licenses/` carries the dependency license texts; the gate checks every text
  in every archive.
- No firmware or game data is included.

See [Release licensing](../legal/release-licensing.md) and
[Source availability](../legal/source-availability.md).

## Signing

Windows Authenticode signing is optional and driven by the release secrets:

| Secret | Meaning |
| --- | --- |
| `XGRID_SIGN_PFX_BASE64` | Base64-encoded code-signing PFX (preferred for CI). |
| `XGRID_SIGN_PFX` | Path to a PFX on the packaging host. |
| `XGRID_SIGN_PASSWORD` | PFX password. |
| `XGRID_SIGN_THUMBPRINT` | Thumbprint of a certificate in the CurrentUser or LocalMachine store, instead of a PFX. |
| `XGRID_SIGN_TIMESTAMP` | Optional timestamp URL; defaults to `http://timestamp.digicert.com`. |

When any certificate input is present, `scripts/package.ps1` signs the
first-party Windows binaries (`XGrid.exe`, `XGrid.Cli.exe` and `XGridCore.exe`)
before creating each archive, and signs each installer after Inno Setup writes
it. Signatures are verified with `signtool verify /pa` before the archive and
installer hashes are recorded, so the checksums cover the signed bytes. The
package manifest records `signed: true`.

`scripts/sign-windows.ps1` can also sign or verify a release tree directly.
Pass `-SkipSignatureVerify` only for a self-signed test certificate; a
production certificate must chain to a trusted root. An EV certificate may be
needed to avoid SmartScreen warnings immediately; a standard certificate builds
reputation over time. The release notes must state whether the build is signed.

macOS builds are ad-hoc signed and not notarized, so Gatekeeper still asks for
confirmation. Users can verify the published SHA-256 checksums. See
[Installation](../getting-started/installation.md#first-launch-warnings).

### Update metadata and checksums

The updater uses the GitHub Releases API directly; there is no update signing
key, signed manifest or release signing secret. Each release must publish the
standard archives and their `SHA256SUMS-<rid>.txt` / `SHA256SUMS.txt` files.
`scripts/package.ps1` writes those checksum files and `package-manifest.json`,
and `scripts/package-verify.ps1` verifies the archives against them.

The updater selects `XGrid-win-<arch>.zip` on Windows (portable archive),
`XGrid-linux-<arch>.AppImage` on Linux when present, and `XGrid-osx-arm64.dmg`
on macOS. It downloads to `%LOCALAPPDATA%\XGrid\updates\<version>\` and verifies
the asset size and published SHA-256 before staging. Keep the checksum files in
the release assets; missing checksums make the package undownloadable.

### Update gate

The release workflow's `update-gate` job downloads the previous release,
installs (or extracts) it into a temporary folder, applies the new package with
the new `XGrid.Cli update apply` and verifies the installed version plus an
unchanged `settings.json` and save-state file. Run it locally with:

```powershell
pwsh -File scripts/update-release-gate.ps1 -Dist dist -PreviousTag v0.8.0
```

Linux uses the AppImage path. Windows uses the portable archive by default and
the installer only when it has a valid Authenticode signature or `-Native` is
passed. macOS uses the portable archive unless `-Native` is given, because the
ad-hoc DMG is refused until Developer ID signing and notarization are
configured.

See [Updating XGrid](../getting-started/updating.md) for the client behavior.

## Related pages

- [Building from source](building.md)
- [Quality gates](quality-gates.md)
- [Release notes index](../release-notes/index.md)
