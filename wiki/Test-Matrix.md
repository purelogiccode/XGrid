# Test matrix

The full Release suite is the release gate. Focused suites make a change faster
to validate.

## Suites

| Suite | Covers |
| --- | --- |
| `XGrid.Diagnostics.Tests` | Serilog reports, environment, versioning, HTTP clients, queue, donations, environment overrides |
| `XGrid.Frontend.Tests` | Settings, library, covers, screenshots, localization, tooltips, session, netplay framing, view models |
| `XGrid.Core.Tests` | Launch settings, TOML, paths, display sink, capabilities, hosting |
| `XGrid.Cpu.Tests` | Decoder, interpreter, TCG/JIT, paging, interrupts, FPU/SSE/MMX |
| `XGrid.Memory.Tests` | Address space, RAM, snapshots, endianness, dirty watches |
| `XGrid.Bus.Tests` | PCI, PIC, PIT, SMBus, USB, ACI, NVNet, pad, sockets |
| `XGrid.Storage.Tests` | ATA/ATAPI, DMA, DVD, qcow2, overlay |
| `XGrid.Audio.Tests` | APU, DSP, mixer, snapshots, sinks |
| `XGrid.Graphics.Tests` | Frames and frame diffing |
| `XGrid.Nv2a.Tests` | PFIFO, PGRAPH, shaders, textures, scanout |
| `XGrid.GpuGl.Tests` | GL state, shaders, presentation; live paths opt-in |
| `XGrid.Input.Tests` | Pad mapping, XInput and SDL3 |
| `XGrid.Xbe.Tests` | XBE headers, sections, libraries, TLS |
| `XGrid.XboxFs.Tests` | FATX, XDVDFS, Chihiro conversion |
| `XGrid.Integration.Tests` | Machine boot, discs, EEPROM, snapshots, NVNet |

## Focused run

```powershell
dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj -c Release --nologo
dotnet test tests/XGrid.Diagnostics.Tests/XGrid.Diagnostics.Tests.csproj -c Release --nologo
```

Use `--no-build` after a successful build. Use `--filter
"FullyQualifiedName~ClassName"` for one class.

## Rules

- Tests run without firmware, a disc, a GPU or the internet.
- Use temp folders and inject HTTP handlers.
- Live lobby tests require `XGRID_LOBBY_TEST=1`.
- Do not mutate process-wide environment variables in parallel tests.
- Add success, boundary and failure cases for each new contract.

See the [full test matrix](https://github.com/purelogiccode/XGrid/blob/master/docs/development/test-matrix.md)
and [Testing](Testing).
