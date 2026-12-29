# Test matrix

The suite is organized by assembly and by boundary. The full Release run is the
release gate; the matrix below is the map for a focused change.

## Suites

| Suite | Primary boundaries | Needs firmware or a GPU? |
| --- | --- | --- |
| `XGrid.Diagnostics.Tests` | Serilog report layout, environment snapshot, version comparison, HTTP clients, report queue, donation verification, environment overrides | No |
| `XGrid.Frontend.Tests` | Settings, launch arguments, library query/cache, cover matching/store/download, screenshots, localization, tooltips, session policy, netplay framing, view models | No |
| `XGrid.Core.Tests` | Launch settings, TOML writer, paths, display sink, core capabilities, hosting contract | No |
| `XGrid.Cpu.Tests` | Decoder, interpreter, TCG/JIT planning and emission, paging, interrupts, FPU/SSE/MMX, oracle corpus | No |
| `XGrid.Memory.Tests` | Address space, physical memory, snapshots, endianness, dirty watches | No |
| `XGrid.Bus.Tests` | PCI, PIC, PIT, SMBus, USB/OHCI, ACI, NVNet, pad input, sockets | No |
| `XGrid.Storage.Tests` | ATA/ATAPI, IDE DMA, DVD, qcow2 and overlay images | No |
| `XGrid.Audio.Tests` | APU, DSP porting, mixer, snapshots, sinks | No |
| `XGrid.Graphics.Tests` | Display frames and frame diffing | No |
| `XGrid.Nv2a.Tests` | PFIFO, PGRAPH, shaders, textures, scanout, register reports | No |
| `XGrid.GpuGl.Tests` | GL state mapping, shader generation, presentation; live GPU paths are opt-in | Live paths need a GPU |
| `XGrid.Input.Tests` | Pad mapping, XInput and SDL3 translation | No |
| `XGrid.Xbe.Tests` | XBE headers, sections, libraries, TLS, malformed files | No |
| `XGrid.XboxFs.Tests` | FATX, XDVDFS, HDD editor, save/content re-signing, custom soundtracks, extracted game folder detection, Chihiro netboot and Redump conversion | No |
| `XGrid.Integration.Tests` | Machine boot, discs, EEPROM, snapshots, NVNet, test ROMs | Some paths need a built core |

## Scenario matrix

| Change | Minimum focused run | Then |
| --- | --- | --- |
| Settings or paths | `XGrid.Frontend.Tests` + `XGrid.Core.Tests` | Full suite |
| Diagnostics or bug reports | `XGrid.Diagnostics.Tests` | Full suite |
| Library, covers, screenshots | `XGrid.Frontend.Tests` | Full suite |
| Network framing or lobby contract | `XGrid.Frontend.Tests` | Optional live lobby probe |
| CPU decode or execution | `XGrid.Cpu.Tests` | Full suite |
| Device or interrupt | `XGrid.Bus.Tests` | Integration tests |
| Storage format | `XGrid.Storage.Tests` | Integration tests |
| Audio | `XGrid.Audio.Tests` | Full suite |
| NV2A or shaders | `XGrid.Nv2a.Tests` + `XGrid.GpuGl.Tests` | Full suite |
| Native core | Native build + integration/headless checks | Release gates |

## Focused commands

```powershell
# One suite
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --nologo

# One class
dotnet test tests/XGrid.Diagnostics.Tests/XGrid.Diagnostics.Tests.csproj `
  -c Release --filter "FullyQualifiedName~BugReportText"

# One test
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --filter "FullyQualifiedName~CoverStoreEdgeTests.SaveImageAsync_RejectsMalformedIdsAsync"
```

`--no-build` is safe after a successful build. Rebuild after changing a project
reference, a package or a generated source.

## Deterministic rules

The default suite must run on Windows, Linux and macOS without firmware, a disc,
a GPU or a network:

- use `Path.GetTempPath()` and a unique folder per test;
- dispose temporary folders and tolerate a leftover file;
- inject `HttpClient` handlers instead of calling a live service;
- format with `CultureInfo.InvariantCulture`;
- avoid fixed sleeps when a signal is available;
- do not mutate process-wide environment variables in parallel tests;
- isolate live GPU or lobby probes behind an explicit environment variable.

## Live probes

```powershell
# Lobby room, UDP bridge and TCP relay
$env:XGRID_LOBBY_TEST = '1'
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --filter "FullyQualifiedName~NetplayTests"
Remove-Item Env:\XGRID_LOBBY_TEST
```

Live GPU tests are documented in the test file headers; they are skipped when
the host cannot create the required context.

## Coverage

CI enforces a 60% line and 50% branch floor on the Linux leg. Coverage is a
review aid, not a target: a high line count without assertions or failure
branches is not useful.

```powershell
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj `
  -c Release --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory artifacts/coverage
```

## Adding tests

1. Pin a public contract or a bug that was observed.
2. Add the success and at least one failure/boundary case.
3. Keep the test independent of the host and of test order.
4. Put the test in the assembly that owns the boundary.
5. Update this matrix or [Testing](testing.md) when a new suite appears.

## Related pages

- [Testing](testing.md)
- [Quality gates](quality-gates.md)
- [Code inspection](inspection.md)
