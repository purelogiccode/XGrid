# Release checklist

Build the release tree from the clean commit that will be tagged.

## Before the build

- [ ] Bump `Directory.Build.props`.
- [ ] Add/update `docs/release-notes/v<version>.md`.
- [ ] Update the release-notes index, docs and wiki.
- [ ] Build the Windows and Linux cores on their own hosts.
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
pwsh -File scripts/package.ps1 -Version <version> `
  -Rids win-x64,linux-x64 `
  -CoreRoot wt-data/release-cores
pwsh -File scripts/package-verify.ps1
```

- [ ] Four archives: CLI and frontend for two RIDs.
- [ ] Manifest commit matches the tag and `dirty: false`.
- [ ] Checksums match.
- [ ] Licenses, notices and source availability present.
- [ ] No firmware, games, symbols or PDBs.
- [ ] Linux/macOS execute bits present.

## Publish

- [ ] `git status` clean.
- [ ] Create the annotated tag.
- [ ] Push master and tags.
- [ ] Upload archives, checksums and `package-manifest.json`.
- [ ] Attach SBOM and OSV scan.
- [ ] Verify one downloaded archive and start it on a clean data folder.

See [Releasing](https://github.com/purelogiccode/XGrid/blob/master/docs/development/releasing.md)
and the [full checklist](https://github.com/purelogiccode/XGrid/blob/master/docs/development/release-checklist.md).
