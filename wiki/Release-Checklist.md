# Release checklist

Build the release tree from the clean commit that will be tagged.

## Before the build

- [ ] Bump `Directory.Build.props`.
- [ ] Add/update `docs/release-notes/v<version>.md`.
- [ ] Update the release-notes index, docs and wiki.
- [ ] Build the Windows x64/ARM64, Linux x64 (Ubuntu 22.04 baseline) / ARM64 (Ubuntu 24.04 baseline) and macOS arm64 cores on their own hosts.
- [ ] Fetch the pinned `librashader.dll` for each Windows RID with `scripts/fetch-librashader.ps1`; verify the four bundled `.slangp` presets are under `presets/` on every core.
- [ ] Build the two Linux AppImages with `appimagetool`, stage the macOS portable bundle with `scripts/stage-release-bundle.sh`, and build the macOS DMG with `scripts/build-macos-dmg.sh`.
- [ ] Verify `xgrid-core.json` beside each core.

## Gates

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
dotnet test XGrid.sln -c Release --nologo --no-build
dotnet format XGrid.sln --no-restore --verify-no-changes
jb inspectcode XGrid.sln --format=Text --output=wt-data/inspectcode.txt `
  --severity=WARNING --no-swea
```

- [ ] Build: 0 warnings, 0 errors.
- [ ] Full suite passes.
- [ ] Formatting clean.
- [ ] Managed InspectCode warnings zero.
- [ ] Native smoke/headless check passes.
- [ ] All presentation filters produce a picture on OpenGL and Vulkan
      (`scripts/present-filter-check.ps1`).
- [ ] Bundled Vulkan shader presets pass `scripts/present-preset-check.ps1`
      on a Windows Vulkan GPU host, including the missing-runtime fallback.

## Product smoke

- [ ] First run reaches the library.
- [ ] Settings save and reload.
- [ ] A game boots.
- [ ] Save state writes and loads.
- [ ] Screenshots land in `<data>/screenshots`.
- [ ] Network play room create/join works when reachable.
- [ ] Activity/log has no unexpected errors.

## Package

```powershell
# First pass publishes the five bundles (frontend, CLI and core).
pwsh -File scripts/package.ps1 -Version <version> `
  -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64 `
  -CoreRoot wt-data/release-cores -NoVerify

# On each Linux host, extract XGrid-linux-<arch>.tar.gz and build the AppImage.
# On the Apple Silicon host, stage the portable bundle with bundled dylibs and
# build the DMG. The second pass adds the installers, both AppImages, the macOS
# portable bundle and the DMG to the checksums and manifest.
pwsh -File scripts/package.ps1 -Version <version> `
  -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64 `
  -CoreRoot wt-data/release-cores -AppImageRoot wt-data/appimages `
  -MacBundleRoot wt-data/mac-bundles -MacDmgRoot wt-data/dmg -Installer
pwsh -File scripts/package-verify.ps1
```

- [ ] Five bundles, each with the frontend, `XGrid.Cli` and the core, plus two installers and the DMG; every bundle carries `core/xgrid/presets/*.slangp`, Windows bundles carry `core/xgrid/librashader.dll`, and the macOS portable archive carries `core/xgrid/libs/*.dylib`.
- [ ] Two Linux AppImages with the matching ELF machine.
- [ ] Manifest commit matches the tag and `dirty: false`.
- [ ] Checksums match.
- [ ] Licenses, notices and source availability present.
- [ ] No firmware, games, symbols or PDBs.
- [ ] Linux execute bits present.

## Publish

- [ ] `git status` clean.
- [ ] Create the annotated tag.
- [ ] Push master and tags.
- [ ] Upload archives, checksums and `package-manifest.json`.
- [ ] Attach SBOM and OSV scan.
- [ ] Verify one downloaded archive and start it on a clean data folder.

See [Releasing](https://github.com/purelogiccode/XGrid/blob/master/docs/development/releasing.md)
and the [full checklist](https://github.com/purelogiccode/XGrid/blob/master/docs/development/release-checklist.md).
