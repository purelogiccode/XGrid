# Testing

The suite is part of the release gate. It is split by assembly so focused changes
run quickly.

## Main projects

| Project | Covers |
| --- | --- |
| `XGrid.Diagnostics.Tests` | Logging, bug reports, statistics, update and donation clients. |
| `XGrid.Frontend.Tests` | Settings, launch args, input, library, covers, filters, screenshots, save-state and playback runners. |
| `XGrid.Core.Tests` | Core capabilities, launch settings, TOML writer, paths, display sink and hosting contract, including Core2 shell integration against `tests/XGrid.FakeCore`. |
| Managed oracle projects | CPU, memory, bus, storage, audio, NV2A, OpenGL, XBE, FATX/XDVDFS. |
| `XGrid.Integration.Tests` | Boot, discs, EEPROM, snapshots and network integration. |

## Commands

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
dotnet test XGrid.sln -c Release --no-build --nologo

# One project
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj -c Release --nologo

# One test
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --filter "FullyQualifiedName~KeyboardKeysTests"
```

## Conventions

- Tests must not need firmware, a disc, a GPU, an audio device or a live service.
- Use a unique temp folder per test and dispose it.
- Inject `HttpClient` handlers instead of touching the network.
- Use `CultureInfo.InvariantCulture` for formatting.
- Avoid fixed sleeps; use a semaphore or completion source.
- Do not change process environment variables in parallel tests.

Coverage is a review aid. CI enforces 60% line / 50% branch on Linux.

## Data fixtures

Use synthetic data only: no firmware, BIOS/HDD/EEPROM, games, real
`UDATA`/`TDATA` dumps, saves, memory cards, account data or third-party
achievement manifests. Parser tests build temporary fixtures and cover
malformed, truncated and out-of-range input. Any future `UDATA`/`TDATA` or save
metadata reader stays read-only with no network/account integration.

`test-xgrid-renderdoc` covers the opt-in RenderDoc environment parser and
frame-boundary schedule without RenderDoc installed; `.rdc` captures never go
into the repository or packages.

## Static analysis

`dotnet format --verify-no-changes` and `jb inspectcode` are part of the gate.
See [Quality gates](https://github.com/purelogiccode/XGrid/blob/master/docs/development/quality-gates.md)
and [Code inspection](https://github.com/purelogiccode/XGrid/blob/master/docs/development/inspection.md).

The Core2 reference-title smoke set runs local discs through the shell's
headless Core2 path with scripted pad presses, a non-black gameplay screenshot
check, WAV audio capture and exit validation:

```powershell
pwsh -File scripts/core2-reference-smoke.ps1 -GamesDir 'E:\Microsoft Xbox' -WorkDir 'C:\Temp\core2-reference'
```

The focused performance run measures startup/first frame, steady frame time,
1% low, input delivery latency and core process memory on a fixed scene and
compares the medians with a saved baseline:

```powershell
pwsh -File scripts/core-performance.ps1 -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 -WorkDir 'C:\Temp\core-performance'
pwsh -File scripts/core-performance.ps1 -Core core/dist/xgrid2/XGridCore2.exe `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' -GuestFrames 900 -Runs 3 `
  -WorkDir 'C:\Temp\core-performance' -Baseline benchmarks/core-performance/win-x64-core2.json
```

Full guide: [Testing](https://github.com/purelogiccode/XGrid/blob/master/docs/development/testing.md).
