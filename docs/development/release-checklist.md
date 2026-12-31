# Release checklist

Use this checklist for every public build. The release tree must be built from
the clean commit that will be tagged; a later documentation or packaging change
means a new commit and a new package.

## 1. Prepare the version

- [ ] Set `<Version>` in `Directory.Build.props`.
- [ ] Add or update `docs/release-notes/v<version>.md`.
- [ ] Update `docs/release-notes/index.md`.
- [ ] Confirm the About page, CLI `--version` and package all read the same
      version.
- [ ] Update the wiki pages that describe user-visible behaviour.

## 2. Build the native cores

Build each core on its own host:

```powershell
pwsh -File scripts/build-native-xemu.ps1                        # Windows x64
pwsh -File scripts/build-native-xemu.ps1 -Architecture arm64    # Windows ARM64
pwsh -File scripts/fetch-librashader.ps1 -Rid win-x64 -Destination core/dist
pwsh -File scripts/fetch-librashader.ps1 -Rid win-arm64 -Destination wt-data/release-cores/win-arm64
```

```bash
bash scripts/build-native-xemu.sh          # Linux x64 and Linux ARM64
bash scripts/build-native-xemu-macos.sh    # macOS Apple Silicon
```

The Windows cores must carry the pinned `librashader.dll` beside each core
executable (including `XGridCore2.exe` under `core/xgrid2/`); every core folder
carries the four bundled `.slangp` presets under `presets/`.
The same products come from the manual `native-media.yml` workflow, which builds
them on hosted runners, stages Core2 for `win-x64` and `linux-x64` under
`core/xgrid2/`, and uploads `xgrid-cores`, `xgrid-appimages`, `xgrid-dmg` and
the staged `xgrid-macos-bundle`. Use it when a release host is unavailable; the
[Releasing](releasing.md) runbook lists the dispatch and the run IDs
`release.yml` consumes.

Run the firmware-free smoke on every built core:

```powershell
pwsh -File scripts/core-smoke.ps1                        # GPU host: probe + null run
pwsh -File scripts/core-smoke.ps1 -AudioDriversOnly      # build host without OpenGL
```

- [ ] Windows `win-x64` core built and carries `librashader.dll` and the bundled presets.
- [ ] Windows `win-arm64` core built and carries `librashader.dll` and the bundled presets.
- [ ] Linux `linux-x64` core built on Ubuntu 22.04 (glibc 2.35) and stripped.
- [ ] Linux `linux-arm64` core built on Ubuntu 24.04 (glibc 2.39) and stripped.
- [ ] Linux cores link no RDMA libraries (`libibverbs` or `librdmacm`).
- [ ] macOS `osx-arm64` core built, its portable bundle staged with bundled
      Homebrew dylibs, and its DMG assembled and signed ad-hoc.
- [ ] `xgrid-core.json` is present beside each core, and the four bundled
      `.slangp` presets are under `presets/` on every core.
- [ ] The native core smoke passes for each built core; the Windows ARM64 null
      run runs on the ARM64 release host.
- [ ] Native dependency records are current.

## 3. Run the managed gates

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
dotnet test XGrid.sln -c Release --nologo --no-build
dotnet format XGrid.sln --no-restore --verify-no-changes
jb inspectcode XGrid.sln --format=Text --output=wt-data/inspectcode.txt `
  --severity=WARNING --no-swea
```

- [ ] Release build: 0 warnings, 0 errors.
- [ ] Full suite passes on the release host.
- [ ] Formatting is clean.
- [ ] InspectCode has no warnings in managed projects.
- [ ] Native core smoke or headless check passes for the changed platform.
- [ ] Presentation filters produce a picture on OpenGL and Vulkan:
      `pwsh -File scripts/present-filter-check.ps1`.
- [ ] Bundled Vulkan shader presets load, accept parameters and fall back
      without librashader on a Windows Vulkan GPU host:
      `pwsh -File scripts/present-preset-check.ps1`.
- [ ] The [compatibility matrix](../reference/compatibility-matrix.md) is run on
      the native hosts and its results are recorded.

## 4. Check the product surface

- [ ] First run reaches the library.
- [ ] Settings save and reload.
- [ ] A game boots with the packaged core.
- [ ] Save state write/load works on the changed platform.
- [ ] Network play room create/join works when the lobby is reachable.
- [ ] Chihiro launch works when the firmware is available.
- [ ] Screenshots land in `<data>/screenshots`.
- [ ] Activity and the rolling log contain no unexpected errors.

## 5. Package and verify

```powershell
# First pass produces the per-RID bundles (frontend, CLI and core).
pwsh -File scripts/package.ps1 -Version <version> `
  -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64 `
  -CoreRoot wt-data/release-cores -NoVerify

# On the matching Linux host, extract XGrid-linux-<arch>.tar.gz and:
# bash scripts/build-linux-appimage.sh --source <extracted> `
#   --output wt-data/appimages/linux-<arch>/XGrid-linux-<arch>.AppImage
# On the Apple Silicon host, stage the portable bundle and build the DMG:
# bash scripts/stage-release-bundle.sh --rid osx-arm64 `
#   --core wt-data/release-cores/osx-arm64 --version <version> `
#   --output wt-data/mac-bundles/osx-arm64
# bash scripts/build-macos-dmg.sh --source wt-data/mac-bundles/osx-arm64 `
#   --output wt-data/dmg/osx-arm64/XGrid-osx-arm64.dmg --version <version>

# Second pass adds the installers, AppImages, macOS portable bundle and DMG to
# the checksums and manifest.
pwsh -File scripts/package.ps1 -Version <version> `
  -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64 `
  -CoreRoot wt-data/release-cores -AppImageRoot wt-data/appimages `
  -MacBundleRoot wt-data/mac-bundles -MacDmgRoot wt-data/dmg -Installer
pwsh -File scripts/package-verify.ps1
```

- [ ] Five bundles, each with the frontend, `XGrid.Cli` and the core; every
      bundle carries `core/xgrid/presets/*.slangp`, and Windows bundles carry
      `core/xgrid/librashader.dll`.
- [ ] If Core2 was staged for a RID (the `native-media.yml` workflow stages
      `win-x64` and `linux-x64`), that bundle carries `core/xgrid2/` with its
      executable, `xgrid-core.json`, `COPYING`, `LICENSE`, runtime library and
      `shaders/*.slangp`, and `package-manifest.json` records `core2`.
- [ ] The macOS portable archive carries `core/xgrid/libs/*.dylib` and no
      Homebrew dependency paths.
- [ ] Two Linux AppImages with the matching ELF machine, and a signed arm64 DMG.
- [ ] `package-manifest.json` records the tagged commit and `dirty: false`.
- [ ] If signing secrets are configured, `signed` is true and `signtool verify
      /pa` passes for every Windows first-party binary and installer.
- [ ] Every archive has a published `SHA256SUMS-<rid>.txt` / `SHA256SUMS.txt`
      entry matching its bytes; the updater needs no signing key or manifest.
- [ ] The update gate installs the previous release, applies the new one and
      verifies the installed version, settings and a save-state file:
      `pwsh -File scripts/update-release-gate.ps1 -Dist dist -PreviousTag <tag>`.
- [ ] SHA-256 files match the archives.
- [ ] License files, notices and source-availability text are present.
- [ ] No firmware, HDD image, game data, PDB or symbol files are included.
- [ ] Windows CLI `--version` matches the release.
- [ ] `scripts/package-smoke.ps1` installs, runs and uninstalls the x64 setup;
      repeat on an ARM64 host for the ARM64 setup.
- [ ] Linux execute bits are present.

## 6. Review legal and privacy

- [ ] `THIRD_PARTY_NOTICES.md` covers new dependencies or ported files.
- [ ] `docs/legal/release-licensing.md` and `source-availability.md` are current.
- [ ] New UI text is translated in all nine catalogs, or explicitly falls back.
- [ ] Telemetry and bug-report changes are reflected in the privacy page.
- [ ] Donation or service endpoint changes are reflected in the reference.

## 7. Tag and publish

Only after the tree is clean and verified:

```powershell
git status --short
git tag -a v<version> -m "XGrid <version>"
git push origin master --tags
```

- [ ] Tag points at the commit recorded in `package-manifest.json`.
- [ ] Release notes are attached.
- [ ] Archives, checksums and `package-manifest.json` are uploaded together.
- [ ] The release workflow attaches the native SBOM and OSV scan.
- [ ] The announcement links the compatibility page and known limitations.

## 8. After publishing

- [ ] Smoke-download one archive and verify its checksum.
- [ ] Start the downloaded build on a clean data folder.
- [ ] Watch the issue tracker and the ApplicationStats dashboard for a spike in
      startup or bug-report failures.
- [ ] Record the release date and any follow-up fixes.

## Related pages

- [Releasing](releasing.md)
- [Quality gates](quality-gates.md)
- [Testing](testing.md)
- [Native dependencies](dependencies.md)
- [Source availability](../legal/source-availability.md)
