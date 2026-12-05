# Core benchmark baselines

`scripts/core-benchmark.ps1` runs the shell's headless path against the core's
counters-only display sink. This folder holds one recorded baseline per runner
and scene. The script compares a new run with the matching file and fails only
on a large regression.

## Recorded baselines

| File | Runner | Scene | Mode |
| --- | --- | --- | --- |
| `win-x64.json` | PETERSONPC, Windows 11 x64, Ryzen 9 7900, GeForce RTX 4070 | `4x4 Evo 2 (USA)` on a fresh HDD copy, 900 guest frames | guest frames |

The reference settings are recorded in each file: OpenGL, scale 1, linear
texture filtering, nearest presentation filter, 1280x960 and the null audio
backend. Keep the renderer, scale, filter, firmware, disc and HDD identical
when comparing runs.

## Reproduce

Build the Release shell and the core, then run on an idle host:

```powershell
pwsh -File scripts/build-native-xemu.ps1
dotnet build XGrid.sln -c Release
pwsh -File scripts/core-benchmark.ps1 `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -RunnerName win-x64 `
  -SceneName '4x4 Evo 2 (USA)@900' `
  -Baseline benchmarks/core-benchmark/win-x64.json
```

`-GuestFrames` stops on a fixed number of guest flips. It is the preferred
scene mode because every run measures the same emulated work; the wall-clock
rate includes boot and is not gated. Without it the script stops on presented
frames and gates the presented rate, median frame time and 1% low.

## Update

Record a new baseline only on the named reference host, with the host idle and
the same scene, after a deliberate change that affects the result:

```powershell
pwsh -File scripts/core-benchmark.ps1 `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -RunnerName win-x64 `
  -SceneName '4x4 Evo 2 (USA)@900' `
  -Baseline benchmarks/core-benchmark/win-x64.json -UpdateBaseline
```

The file records the host, scene, settings and medians. The comparison reads
only `metrics`; the other fields document the measurement. Guest mode gates
`frameTimeP50Ms`, `frameTimeP99Ms` and `onePercentLowFps` with 15% limits;
presented mode gates `fps` (5%), `frameTimeP50Ms` (10%) and
`onePercentLowFps` (8%).

This is a performance regression check, not a compatibility or picture-quality
test. Use the frame-parity and title matrix checks for those.
