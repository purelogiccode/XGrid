# Core performance baselines

`scripts/core-performance.ps1` runs one fixed scene on the shell's headless
benchmark path with scripted pad presses on an unused pad, records the core's
rolling input delivery latency (shell publish to controller poll) and samples
the core process working set and private memory. This folder holds the recorded
baselines; the script compares hardware-local medians with the matching file and
fails only on a large regression.

## Recorded baselines

| File | Runner | Scene | Mode |
| --- | --- | --- | --- |
| `win-x64.json` | PETERSONPC, Windows 11 x64, Ryzen 9 7900, GeForce RTX 4070 | `4x4 Evo 2 (USA).chd@900` on a fresh primary data folder per run | 900 guest frames |
| `win-x64-core2.json` | PETERSONPC, Windows 11 x64, Ryzen 9 7900, GeForce RTX 4070 | `4x4 Evo 2 (USA).chd@900` on a fresh Core2 data folder per run | 900 guest frames |

The primary baseline uses OpenGL; the Core2 baseline uses its Vulkan presenter.
Both use 640x480, scale 1, linear texture filtering, nearest presentation
filter and the null audio backend. Each run uses a fresh data folder, and the
script reads the selected
core's manifest so a secondary xbased manifest skips the firmware and HDD
requirements. Run it on an idle reference host with the matching media.

## Reproduce

Build the Release shell and the cores, then:

```powershell
pwsh -File scripts/core-performance.ps1 `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -WorkDir 'C:\Temp\core-performance' `
  -Baseline benchmarks/core-performance/win-x64.json

pwsh -File scripts/core-performance.ps1 `
  -Core core/dist/xgrid2/XGridCore2.exe `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -WorkDir 'C:\Temp\core-performance' `
  -Baseline benchmarks/core-performance/win-x64-core2.json
```

The script writes `performance.json` with per-metric medians and fails when p50
frame time, p99 frame time, 1% low, first-frame time, input-latency p99 or peak
private core memory regresses past its limit. Input latency samples are dropped
when older than one second (pauses), so the figure covers the shell write, the
shared-record read and the core's input polling cadence, not a guest title's
reaction time.

## Update

Record a new baseline only on the named reference host, with the host idle and
the same scene, after a deliberate change that affects the result:

```powershell
pwsh -File scripts/core-performance.ps1 `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -WorkDir 'C:\Temp\core-performance' `
  -Baseline benchmarks/core-performance/win-x64.json -UpdateBaseline
```

For Core2 add `-Core core/dist/xgrid2/XGridCore2.exe` and use
`benchmarks/core-performance/win-x64-core2.json`.
