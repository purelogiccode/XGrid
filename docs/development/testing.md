# Testing XGrid

The test suite is part of the product gate. It is split by assembly so a focused
change can run quickly, while the full solution run remains the release
condition.

## Test projects

| Project | Covers |
| --- | --- |
| `XGrid.Diagnostics.Tests` | Serilog report text, environment snapshot, version comparison, diagnostics HTTP clients, bug-report queue and donation verification. |
| `XGrid.Frontend.Tests` | Settings persistence, launch arguments, input mapping, library scanning, cover matching and caching, locale catalogs, placeholder/baseline/localization-key audits, static-view and tooltip coverage, filters/sorts, frame filters, pacing, screenshots, save-state/playback runners, updates and presentation models. |
| `XGrid.Testing.Tests` | Render-test scenario parsing, media discovery, scratch/launch planning, PNG decoding and image analysis, report serialization and HTML output. |
| `XGrid.Core.Tests` | Core capabilities, launch settings, TOML writer, paths, display sink, ZArchive directory parsing, the core hosting contract and Core2 shell integration tests against `tests/XGrid.FakeCore`. |
| `XGrid.FakeCore` | Protocol-faithful fake Core2 process used by the managed shell integration tests; not shipped. |
| `XGrid.Cpu.Tests` | Decoder, interpreter and JIT execution, paging, interrupts, FPU/SSE and the CPU oracle corpus. |
| `XGrid.Memory.Tests` | Address space, physical memory, endianness, snapshots and dirty-watch behavior. |
| `XGrid.Bus.Tests` | PCI, PIC, PIT, SMBus, USB/OHCI, ACI, NVNet, pad input and socket helpers. |
| `XGrid.Storage.Tests` | ATA/ATAPI, IDE channels, DMA, DVD images, qcow2 and overlay disks. |
| `XGrid.Audio.Tests` | APU voices, DSP porting, frame counter, snapshots, sinks and the tee backend. |
| `XGrid.Graphics.Tests` | Display frames and frame diffing. |
| `XGrid.Nv2a.Tests` | PFIFO, PGRAPH, shaders, textures, scanout and register reports. |
| `XGrid.GpuGl.Tests` | OpenGL state mapping, shader generation, presentation and live GPU paths. |
| `XGrid.Input.Tests` | Pad mapping, XInput and SDL3 translation. |
| `XGrid.Xbe.Tests` | XBE headers, sections, libraries, TLS, oversized section totals and malformed files. |
| `XGrid.XboxFs.Tests` | FATX and XDVDFS readers, including oversized entries and truncated images; hard-disk editing and save/content re-signing; custom-soundtrack ST.DB/WMA import; extracted game folder detection. |
| `XGrid.Integration.Tests` | Machine boot, discs, EEPROM, snapshots and network integration. |

The `XGrid.Cpu.Tests` oracle corpus records x64 host FXSAVE state, so it runs
on x64 only; the other decoder, interpreter, FPU/SSE and JIT tests run on every
architecture. The raw-emitter differentials run on Windows x64 only.

## Commands

```powershell
# Restore once after a project or package change
dotnet restore XGrid.sln

# Release build; warnings are errors
dotnet build XGrid.sln -c Release --no-restore --nologo

# Full suite without rebuilding
dotnet test XGrid.sln -c Release --no-build --nologo

# One project
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj -c Release --nologo

# One class
dotnet test tests/XGrid.Diagnostics.Tests/XGrid.Diagnostics.Tests.csproj `
  -c Release --filter "FullyQualifiedName~DonationVerificationClientTests"

# One test
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --filter "FullyQualifiedName~KeyboardKeysTests.TryParse_RejectsMissingOrUnknownNames"
```

`dotnet test XGrid.sln` builds the test projects if `--no-build` is omitted. Use
`--no-build` for repeated local runs after a successful build.

### Network-play loopback

`NetplayTests` has deterministic loopback tests that do not use the internet. A
local authenticated v2 rendezvous and host-star relay stub verifies slot-token
HMAC tags, exchanges host and leaf endpoints and carries relayed datagrams. The
suite covers two-session and four-console direct fan-out, a relay-only four-peer
run, one console leaving and rejoining, mixed direct/relay pairs, Auto relay
fallback delivering each frame once, DHCP offers for `10.77.0.100`-`.103`, and
the v2 challenge-proof TCP relay for the Chihiro cabinet link. They cover the
same `NetplaySession` and `ChihiroLinkSession` paths the shell uses.

### Live lobby probe

The network-play tests that create real rooms are opt-in so the default suite
never depends on the internet:

```powershell
$env:XGRID_LOBBY_TEST = '1'
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --filter "FullyQualifiedName~NetplayTests"
Remove-Item Env:\XGRID_LOBBY_TEST
```

They create a room on `https://lobby.purelogiccode.com`, exchange a framed
Ethernet frame between a host and join transport, run the full bridge with a
DHCP request, and pipe bytes through the v2 lobby TCP relay for the Chihiro
cabinet-link test. Without the variable they return without touching the
network.

## Coverage

Collect coverage for a focused project:

```powershell
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory artifacts/coverage
```

CI enforces a 60% line / 50% branch floor on the Linux leg. Coverage is a review
aid, not a target: a high line count with no assertions or no failure branches is
not useful. Prefer tests that pin a contract or a bug that was actually observed.

## Deterministic tests

CI runs the suite on Windows and Linux, plus manual/nightly Apple Silicon
macOS managed and native-core legs. Keep tests independent of the host so every
leg behaves the same way:

- use `Path.GetTempPath()` and a unique folder per test;
- dispose temporary folders in `Dispose` and tolerate a leftover file;
- do not depend on a real firmware image, disc, GPU, audio device or network;
- inject `HttpClient` handlers instead of calling a live service;
- set culture-sensitive formatting explicitly with `CultureInfo.InvariantCulture`;
- avoid fixed sleeps; use a `SemaphoreSlim`, `TaskCompletionSource` or a bounded
  wait when a background worker must be observed;
- do not modify process-wide environment variables in parallel tests.

The native core tests may need a built `core/dist/XGridCore` binary. They are skipped
or isolated where the core is unavailable; the shell and diagnostics tests do
not need the core.

## Data fixtures

Tests and the repository use synthetic data only. Never add firmware, BIOS/HDD
or EEPROM images, game images, real `UDATA`/`TDATA` dumps, save files, memory
cards, account data or third-party achievement manifests. Parser tests build
small synthetic byte arrays or files in unique temporary directories, cover
valid, malformed, truncated and out-of-range input, and delete the directory in
disposal. A future local `UDATA`/`TDATA` or save metadata reader must stay
read-only on those synthetic fixtures, with no network or Xbox Live/account
integration.

RenderDoc is an optional external debugging tool; no test or gate requires it.
`test-xgrid-renderdoc` covers the opt-in environment parser and guest-frame
schedule with synthetic state transitions, and RenderDoc captures (`.rdc`) are
local debugging artifacts that stay out of the repository and release packages.

## What to test

| Change | Minimum tests |
| --- | --- |
| Parser or settings model | Valid values, invalid values, null/empty input, round trip. |
| File or network boundary | Success, not-found/empty, malformed response, transport failure. |
| Background worker | Delivery, ordering, failure isolation and shutdown. |
| UI state | The pure view-model or helper, not the rendered control. |
| Bug fix | A regression test that fails on the old behavior. |

UI rendering, native game-window focus and live GPU paths are covered by the
smoke and headless scripts, not by unit tests.

## Static analysis

The solution also runs `dotnet format --verify-no-changes` and
`jb inspectcode`. See [Test matrix](test-matrix.md), [Code inspection](inspection.md) and
[Quality gates](quality-gates.md).

## Related pages

- [Quality gates](quality-gates.md)
- [Code inspection](inspection.md)
- [Building from source](building.md)
