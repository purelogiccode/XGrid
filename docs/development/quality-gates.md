# Quality gates

The local gates are the source of truth. CI runs the same commands on the
supported matrix.

## Local gates

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
dotnet test XGrid.sln -c Release --nologo --no-build
dotnet format XGrid.sln --no-restore --verify-no-changes
python scripts/localization-audit.py
```

- **Warnings are errors** (`TreatWarningsAsErrors`).
- Nullable is enabled; implicit usings are disabled.
- XML documentation is required for every public type and member, including the
  Avalonia shell; missing comments fail the build.
- The build is deterministic.
- The test suite needs no firmware or game data.
- Diagnostic logging goes through Serilog, never `Console.WriteLine` or
  `Debug.WriteLine`, and caught exceptions are logged before they are handled.
- Every interactive control in the Avalonia views has a tooltip.
- `scripts/localization-audit.py` checks catalog key parity, format
  placeholders, static and literal resource coverage, orphans and the reviewed
  English-fallback baseline. See [Localization](localization.md) for the
  maintenance plan; adding a locale without a reviewed catalog and maintainer
  is out of policy.

See [Testing](testing.md) for the suite layout and
[Code inspection](inspection.md) for the InspectCode workflow.

The convenience scripts wrap the same commands:

```powershell
pwsh -File scripts/build.ps1
pwsh -File scripts/test.ps1
pwsh -File scripts/format.ps1
```

## Cross-machine check

A local branch, stash or uncommitted edit exists only in the clone that created
it. Before a session ends on a machine, `scripts/git-audit.ps1` reports every
branch, commit, tag, stash and file change that is not reachable from a remote:

```powershell
pwsh -File scripts/git-audit.ps1
```

It exits non-zero while anything is stranded; `-ReportOnly` reports without
failing. See [Working across machines](version-control.md) for the close-out
routine and the recovery steps for another clone.

## CI

`.github/workflows/ci.yml` runs on push, pull request, merge queue, nightly and
manual dispatch:

- Release build with warnings as errors.
- Full test suite on Linux x64 and Windows. Linux collects coverage and enforces
  a 60% line / 50% branch floor. A hosted Apple Silicon macOS build/test job and
  a hosted Linux ARM64 build/test job run on manual and nightly dispatch.
- Native core build on Linux x64 from the tracked `core/` tree, with the
  `-audio-drivers` probe; the hosted Linux ARM64 core job runs the same build,
  native tests and probe on manual and nightly dispatch.
- Native format ratchet: new `xgrid-core` and `ui/xemu*` files must be
  clang-format clean; existing files are listed in the baseline.
- Nightly clang-tidy gate over the first-party native files with an accepted
  findings baseline.
- Native ASan/UBSan build on Linux with the portable core and the short fuzz
  pass; the logs are uploaded with the job.
- Scoped TSan gate on Linux for the shared input section, seqlock/rumble,
  mailbox and event ring, nightly and on manual dispatch.
- Nightly native coverage report for `core/xgrid-core` (excluding vendored
  code), gated at 47% lines and uploaded as an artifact.
- Nightly link-time-optimized native build and test run.
- Host include boundary: `core/hw/` and `core/system/` may not include a
  platform SDK directly; the gate fails on a new include and on a stale
  baseline entry.
- Native core build on Windows x64 and ARM64 under MSYS2 (MINGW64 and
  CLANGARM64), with the same probe, on manual and nightly runs. The x64 null run,
  still-scene GL/Vulkan render parity and benchmark follow on the self-hosted
  Windows x64 GPU runner (`gpu` label).
- Native core build on macOS Apple Silicon with Homebrew dependencies, renderer
  and audio probes, provenance/host gates and an uploaded core artifact on
  manual and nightly runs.
- Deterministic build check: two clean builds must produce identical assemblies.
- `dotnet format --verify-no-changes`.
- InspectCode gate on warnings. Accepted findings live in
  `inspectcode-baseline.json`; style warnings are kept as a CI artifact and are
  not published as code-scanning security alerts.
- NuGet vulnerability audit, including transitive packages.

Other workflows:

| Workflow | Trigger | Purpose |
| --- | --- | --- |
| `codeql.yml` | push, pull request, weekly, manual | CodeQL C# security analysis (`security-extended`). |
| `codeql-native.yml` | native changes, weekly, manual | Build-free CodeQL C/C++ analysis of the first-party native paths. |
| `dependency-review.yml` | pull request, manual | Dependency review on pull requests. |
| `native-media.yml` | manual | Build the five cores, both AppImages and the DMG the release workflow consumes. |
| `release.yml` | manual | Release publish/attestation pipeline. |
| `xemu-upstream-report.yml` | weekly, manual | Opens or updates one issue when upstream xemu, a release-tagged dependency or the dependency manifest is behind. |

## Security settings

The public repository uses GitHub's free security features:

- Dependabot alerts and security updates.
- Secret scanning with push protection.
- Private vulnerability reporting.
- CodeQL code scanning for the managed C# shell.
- Dependency review on pull requests.

The InspectCode warning gate is separate from security scanning; its accepted
style findings do not appear on the security page.

The release tree is produced locally with `scripts/package.ps1` and verified by
`scripts/package-verify.ps1`.

## Core gates

Before adopting an upstream release, run the selective-port audit and follow
the [upstream update runbook](xemu-upgrade.md).

The native dependency records are checked before the native build:

```powershell
python .github/scripts/xemu_upstream_report.py --check
pwsh -File scripts/msys2-lock.ps1          # Windows build host
```

The first command is offline and verifies the manifest against the tree. The
second compares the installed MSYS2 packages with `core/msys2-packages.lock`.
See [Native dependencies](dependencies.md).

The upstream edit record is checked against the pristine baseline:

```powershell
python .github/scripts/tree_provenance_check.py
```

Every file that differs from `References2/xemu-0.8.139` must be named in a
`core/xemu-patches/*.patch` record or listed in
`scripts/xemu-owned-paths.txt`. The check is read-only and ignores line-ending
differences, build outputs and downloaded subprojects. The `native-core` CI job
runs it when the local-only oracle is present; run it on a workstation with
`References2/` before a release.

The portable core trees are checked for host SDK includes before the native
build:

```powershell
python .github/scripts/host_include_check.py
python .github/scripts/test_host_include_check.py
```

`core/hw/` and `core/system/` are compiled on every host, so a direct
`<windows.h>`, `<X11/...>`, `<Cocoa/...>` or SDL include there belongs behind a
host interface instead. The gate fails on a new include and on a baseline entry
that has become stale; `.github/scripts/host-include-baseline.json` is empty, so
there are no recorded exceptions and the list can only stay empty.
`.github/scripts/test_host_include_check.py` covers the scanner, the comment
handling, every platform pattern and the baseline ratchet.

The separate-process control channel has a live acceptance check:

```powershell
pwsh -File scripts/remote-control-check.ps1
pwsh -File scripts/remote-control-check.ps1 -Relaunch
```

It starts `XGridCore.exe` against a private HDD copy and a session-local shared
input section, authenticates to the loopback channel, pauses and steps,
saves/loads/deletes a snapshot (with size and error queries), ejects and reloads
the disc (checking `DISC ERROR`), attaches and detaches a freshly formatted
8 MiB FATX memory card while checking `XMU ATTACHED` and `XMU PATH`, records a
short clip, records controller input and replays it to completion, reads,
writes and hashes guest memory, validates the binary `STATS` header, reads
`EVENTS` and `CONFIG`, probes the disc twice through the media cache, browses
the disc and the card, captures a core-side screenshot, and applies live
fullscreen enter/leave, presentation and audio settings. It also reads the HTTP
port, sends an authenticated `POST /command` and `GET /events`, and checks that
a bad token is rejected. `-Relaunch` stops the core and verifies a second
session with the same configuration and token, including a clean memory-card
slot. It needs the built core, development firmware and a bootable disc.

The native build is checked for first-party warnings:

```powershell
python .github/scripts/native_warning_check.py --log wt-data/xemu-build.log
```

It fails on a warning in `core/xgrid-core/` (excluding vendored `thirdparty/`)
or in the modified `core/ui/xemu*` host files. Warnings in vendored code and
downloaded Meson subprojects are ignored, so the gate tracks our own regressions
without forcing changes to third-party code. Both native CI jobs run it.

The native core is built locally, and the `native-core` CI job rebuilds it on
Linux from the tracked tree:

```powershell
pwsh -File scripts/build-native-xemu.ps1
```

On Linux, `bash scripts/build-native-xemu.sh` builds the same tree and writes the
renderer/audio manifest.

The shell tests cover launch planning, generated configuration, display/input
sinks, save-state orchestration, filters, settings, the library and the
command-line parser. Media and emulation checks are described in the script
headers under `scripts/`.

The headless path has its own end-to-end smoke check; it needs a built core, a
Release frontend and the development firmware:

```powershell
pwsh -File scripts/headless-check.ps1 -Seconds 20 -Disc 'D:\Games\Halo.iso'
```

The script renders off-screen, writes a JSON report and fails when no frames were
published.

Every presentation filter has a picture check. It runs the packaged frontend
once per renderer and filter, captures the core-owned screenshot, and fails when
a filter produces a black or empty picture:

```powershell
pwsh -File scripts/present-filter-check.ps1
pwsh -File scripts/present-filter-check.ps1 -Renderers OPENGL -Filters fsr,nearest
```

The check needs the local firmware, HDD and a test disc; it stays out of CI for
the same reason as the headless smoke check.

The optional Vulkan shader-preset stack has a visible-window check. It runs the
core with the xgu sample, captures the presented window with `PrintWindow`, and
verifies that each bundled preset renders, changes the picture, accepts
parameters and resets/disables back to the baseline. It then launches a copy of
the core without `librashader.dll` to verify the warning and built-in-filter
fallback:

```powershell
pwsh -File scripts/fetch-librashader.ps1
pwsh -File scripts/present-preset-check.ps1
```

The check needs a Windows desktop session, a Vulkan GPU, local firmware and a
scratch HDD (the script creates a small qcow2 overlay when `qemu-img` is
available). Captures and `result.json` stay in `wt-data/present-preset/`.

The shader-preset presentation benchmark runs the visible Vulkan window on the
same sample at a fixed fast-forward speed and records the rolling presented-frame
p50/p95/p99/mean for the built-in filter and the three bundled CRT presets
(`crt-lottes`, `crt-geom` and `crt-guest-advanced`). The
headless `core-benchmark.ps1` does not create the Vulkan swapchain, so this
harness is the presentation-cost gate for the preset chain:

```powershell
pwsh -File scripts/present-preset-benchmark.ps1 -Runs 3
pwsh -File scripts/present-preset-benchmark.ps1 -Runs 3 -UpdateBaseline
```

Its reference baseline is `benchmarks/present-preset/win-x64.json`; it fails on
a material p50/p95/p99/mean regression or preset overhead over the built-in
filter. It runs in the opt-in `native-benchmark` CI job alongside the headless
benchmark. The preset check and this benchmark drive a visible Vulkan swapchain
and capture it with `PrintWindow`, so the self-hosted GPU runner must be active
in an interactive desktop session; a Session 0 runner service cannot present
this window.

The fixed-workload benchmark uses the same headless path and the core's
counters-only display sink. It runs a set number of guest flips (preferred) or
presented frames, records the median frame time, p99 and 1% low, and compares
them with a saved baseline:

```powershell
pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 900
pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 900 -UpdateBaseline
```

The recorded reference baseline is `benchmarks/core-benchmark/win-x64.json`
(PETERSONPC, `4x4 Evo 2 (USA)` at 900 guest frames, OpenGL, 1280x960). Guest
mode gates the guest frame p50, p99 and 1% low instead of the boot-dominated
wall-clock rate:

```powershell
pwsh -File scripts/core-benchmark.ps1 `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -RunnerName win-x64 `
  -SceneName '4x4 Evo 2 (USA)@900' `
  -Baseline benchmarks/core-benchmark/win-x64.json
```

The script also accepts a secondary Core2 binary; when `xgrid-core.json` says
`core: "xbased"` it skips the firmware and HDD requirements and records the
Core2 presenter's result. Its baseline is
`benchmarks/core-benchmark/win-x64-core2.json` (PETERSONPC,
`4x4 Evo 2 (USA)` at 900 guest frames, Vulkan, 640x480). Core2's `STATS`
fills the guest frame-time percentiles from its rolling presented cadence, so
guest-frame gating works for both cores:

```powershell
pwsh -File scripts/core-benchmark.ps1 `
  -Core core/dist/xgrid2/XGridCore2.exe `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 `
  -RunnerName win-x64-core2 `
  -SceneName '4x4 Evo 2 (USA)@900' `
  -Baseline benchmarks/core-benchmark/win-x64-core2.json
```

It needs the built core, the Release frontend and, for the primary core, the
development firmware/HDD.
Run it on an **idle** self-hosted/release host; a large frame-time or 1% low
regression fails the check. **Performance is a merge gate:** a correct change
that materially regresses p99, 1% low or first-frame time is not done. Do not
refresh the baseline without a reviewed before/after. A busy shared desktop is
not a stable benchmark host; results from one are advisory. Other runners
record their own `benchmarks/core-benchmark/<runner>.json` beside it. The
`native-benchmark` CI job is opt-in with `XGRID_BENCHMARK_ENABLED=true` and
needs the `XGRID_BENCHMARK_FIRMWARE`, `XGRID_BENCHMARK_HDD`,
`XGRID_BENCHMARK_DISC` and `XGRID_RENDER_PARITY_DISC` repository variables
(the preset benchmark uses the fixed sample named by
`XGRID_RENDER_PARITY_DISC`); enable it only when the GPU host is quiet.

`scripts/core-performance.ps1` is the focused performance run. It executes the
same fixed-scene guest-frame benchmark with scripted pad presses on an unused
pad, samples the core process working set and private bytes while it runs, and
records median startup/first-frame time, steady guest frame time, p99, 1% low,
input delivery latency (p50/p95/p99/max) and peak core memory:

```powershell
pwsh -File scripts/core-performance.ps1 -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' `
  -GuestFrames 900 -Runs 3 -WorkDir 'C:\Temp\core-performance'
pwsh -File scripts/core-performance.ps1 -Core core/dist/xgrid2/XGridCore2.exe `
  -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' -GuestFrames 900 -Runs 3 `
  -WorkDir 'C:\Temp\core-performance' `
  -Baseline benchmarks/core-performance/win-x64-core2.json
```

The recorded reference baselines are `benchmarks/core-performance/win-x64.json`
and `win-x64-core2.json` for the same `4x4 Evo 2 (USA).chd@900` scene; the
script gates p50/p99 frame time, 1% low, first frame, input-latency p99 and
peak private memory against the matching baseline. The input metric is the
time from the shell publishing a changed XGDI pad record to the core's
emulated controller poll (samples over one second are dropped as pauses), so
it includes the shell write, the shared-record seqlock read and the core's
input polling cadence; it is not a guest title's own reaction time.

The guest memory path has a round-trip check against a booted core:

```powershell
pwsh -File scripts/memory-abi-check.ps1 -Disc 'D:\Games\Halo.iso'
```

It writes a pattern into unused high RAM over the control channel, verifies the
read-back and polling hash, restores the original bytes and confirms an
out-of-range request fails.

The recording audio path has its own end-to-end check:

```powershell
pwsh -File scripts/recording-audio-check.ps1 -Disc 'D:\Games\Halo.iso'
pwsh -File scripts/recording-audio-check.ps1 -Disc 'D:\Games\Halo.iso' -Renderer VULKAN
```

It records a short video through the control channel, then uses `ffprobe` to
verify the selected video codec (`h264`, `av1` or `mjpeg`), one 48 kHz stereo
PCM stream, matching audio/video durations, and packet timestamps whose start
offset and end drift stay within the limits (50 ms and 200 ms by default; adjust
with `-MaxStartOffsetMs` and `-MaxEndDriftMs`); `ffmpeg` must decode the file
cleanly and count its video frames. `-Encoder auto|hardware|software|x264|nvenc|amf|qsv|videotoolbox|av1`
passes the optional `RECORD START` preference and checks `RECORD ENCODER`
against the resolved codec; `-RequireHardware` fails when the core falls back to
x264/mjpeg; and `-CompareSoftware` records a second software file and verifies
the same dimensions, frame-count tolerance and duration (the second file may be
video-only when the guest stopped producing APU audio; its audio is still
checked when present). It also asks the core
for a screenshot and checks that the PNG is non-empty, so both the recording and
the still capture exercise the ring. The second run exercises the Vulkan
readback ring; the default run exercises the GL capture framebuffer and PBO ring,
including the asynchronous recording lease. Use `-Seconds 10` (or longer) to
catch slow drift; the script works with both the x264 MP4 build and the MJPEG
AVI fallback. The hardware/software parity legs are part of the self-hosted GPU
checks.

The core baseline and disc boot checks are in
[The native core](core.md#build-and-validation).

### Native core smoke

`scripts/core-smoke.ps1` verifies a freshly built core without firmware, a game
or a hard-disk image:

```powershell
pwsh -File scripts/core-smoke.ps1
pwsh -File scripts/core-smoke.ps1 -AudioDriversOnly   # build hosts without OpenGL
```

It runs the `-audio-drivers` probe, requires `none`, `wav` and (on Windows)
`dsound`, then starts the Xbox machine with the NULL renderer and no guest
firmware until the core reports `xgrid-core: machine ready`. The null run still
needs an OpenGL 4.0 context, so hosted CI runs only the probe; the null run is a
self-hosted or release-host check. Windows ARM64 is covered on the release host
when the hosted runner cannot provide a context.

The XGrid native suite runs as one gate:

```powershell
pwsh -File scripts/native-test.ps1
```

```bash
bash scripts/native-test.sh
```

It builds and runs the `test-xgrid-*` unit tests plus the `xbox` Meson suite
(point size, GLSL point size and point sprites, swizzle, texture bounds, vertex
inline, vertex shader carryover and PTIMER). The `native-core` and
`native-sanitize` CI jobs run it after the warning gate.

The sanitizer job uses a separate build tree and disables Vulkan, because the
sanitized core is about the portable core, control/media parsers and fuzz
harness:

```bash
bash scripts/build-native-xemu.sh --sanitize
ASAN_OPTIONS=detect_leaks=0:abort_on_error=1:strict_string_checks=1 \
UBSAN_OPTIONS=halt_on_error=1:print_stacktrace=1 \
XGRID_TEST_TIMEOUT_MULTIPLIER=5 \
  bash scripts/native-test.sh
```

`--sanitize` passes `-Dasan=true -Dubsan=true`. Use a separate checkout or
worktree; do not mix the flags with a normal build directory.

The nightly TSan gate covers the shared input section, the input seqlock and
rumble publication, the frame mailbox and the event ring:

```bash
bash scripts/build-native-xemu.sh --tsan
bash scripts/native-tsan-test.sh
```

`--tsan` passes `-Dtsan=true` and disables Vulkan. The test script builds the
four scoped test binaries and runs them under `setarch -R`, which disables
address-space randomization for TSan on recent kernels. Any race aborts the
test.

Native coverage is gated nightly at 47% lines by default:

```bash
bash scripts/build-native-xemu.sh --coverage
python3 -m pip install --target wt-data/gcovr gcovr
bash scripts/native-coverage.sh
```

The script runs the `test-xgrid-*` unit tests and writes
`wt-data/native-coverage/coverage.txt`; it filters to `core/xgrid-core` and
excludes `thirdparty/`. gcovr runs from the build tree so the relative source
paths in the first-party coverage notes resolve; downloaded subprojects
(glslang and the toolchain headers) have no source next to their notes on the
runner, so gcovr is told to ignore `source_not_found` and
`no_working_dir_found` instead of failing the report. The current reference
report is 48.3% lines, 45% functions and 40% branches. The line floor is 47%;
override it with `XGRID_NATIVE_COVERAGE_FLOOR`. Raise it only after the report
has been stable for a few runs.

The nightly LTO job builds the release profile and runs the same native suite:

```bash
bash scripts/build-native-xemu.sh -j4 --lto
bash scripts/native-test.sh
```

`--lto` passes `-Db_lto=true`, which is the release default on Linux and
Windows x64 (`--no-lto`/`-NoLto` opts out). Release builds also pass
`-Dqom_cast_debug=false` (`--qom-cast-debug`/`-QomCastDebug` restores runtime
cast checks). Instrumented `--sanitize`, `--tsan` and `--coverage` builds keep
LTO off and QOM cast debugging on unless `--lto` is forced. Assertions and the
global hardening flags remain enabled because QEMU rejects `NDEBUG` and
`G_DISABLE_ASSERT`, and the measured hardening-flag cost is within benchmark
noise; PGO is not enabled because a reproducible two-pass profile build is not
wired into release packaging.

New native files are checked with clang-format:

```bash
python3 -m pip install --target wt-data/clang-format clang-format==23.1.5
XGRID_CLANG_FORMAT=wt-data/clang-format/clang_format/data/bin/clang-format \
  bash scripts/native-format-check.sh
```

`.github/scripts/clang-format-baseline.txt` accepts the files that predate the
gate. New files under `core/xgrid-core` (excluding `thirdparty`) and `ui/xemu*`
must be clean. Format a baseline file and remove it from the list to tighten the
gate; `--write` accepts the current file set in a reviewed change.

The nightly clang-tidy gate runs the clang static analyzer checks over the same
files and accepts the current report in
`.github/scripts/clang-tidy-baseline.json`:

```bash
python3 -m pip install --target wt-data/clang-tidy clang-tidy==23.1.6
python3 .github/scripts/clang_tidy_gate.py \
  --build core/build \
  --clang-tidy wt-data/clang-tidy/clang_tidy/data/bin/clang-tidy
```

It needs a normal native build for `compile_commands.json`. Files without a
compile command (platform-only or no-Vulkan stubs) are skipped. The baseline
counts accepted findings per file and check; a count may not grow. Use
`--write` to accept the current report in a reviewed change. The gate found the
HTTP token double free, which is fixed.
The two scripts keep the same test list; add a new native test to both.

`test-xgrid-fuzz`, `test-xgrid-fuzz-block` and `test-xgrid-control-parse` are
part of that suite. They cover mutated XBE/XDVDFS/FATX images, generated
ZAR/CHD/CCI containers opened through the block graph, and the control-line
grammar. The unit pass is short; `scripts/native-fuzz.ps1` and
`scripts/native-fuzz.sh` run the long pass nightly, and the `*-last.txt` /
`*-current.bin` files in the temp folder make a crash reproducible. See
[Parser fuzzing](fuzzing.md).

The command dispatcher has a native unit test:

```powershell
ninja -C core/build tests/unit/test-xgrid-command.exe
core/build/tests/unit/test-xgrid-command.exe
```

It covers version and argument validation, unknown ids, handler execution,
duplicate registration and independent registries.

Runtime settings have their own native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-settings.exe
core/build/tests/unit/test-xgrid-settings.exe
```

It pins the launch > command > environment > TOML > default order, the
read-only layers, value ranges, the overlay-style keys, assignment parsing, the
JSON report, the `config` event and independent settings objects.

The overlay graph history has its own native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-graphs.exe
core/build/tests/unit/test-xgrid-graphs.exe
```

It checks the empty graph, append order, the wrap that keeps the newest samples
and reset.

The media probe and browser have a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-media.exe
core/build/tests/unit/test-xgrid-media.exe
```

It covers a synthetic XISO, the retail XGD game-partition offset, AVL and
sector-sentinel root tables, truncated headers and certificates, UTF-16 title
names, JSON escaping, a loose XBE, and an ISO read through the direct image
reader. The browse cases add XDVDFS root and subdirectory listings, index
selection, truncation, a synthetic FATX memory-unit image, FAT-chain and
superblock rejection, and both filesystems opened by path.

The extracted game folder reader and block driver have their own native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-folder.exe
core/build/tests/unit/test-xgrid-folder.exe
```

It covers the synthesized descriptor and directory tables, media probe and
browse of a folder and its `default.xbe`, host-file content reads with sector
padding, the `xgridfolder` block driver, loose executable rejection, overlong
names and duplicate case-insensitive names. File-tree ZArchive synthesis shares
the same builder.

The media worker has its own native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-media-worker.exe
core/build/tests/unit/test-xgrid-media-worker.exe
```

It probes and browses ISO, XBE and a synthetic entry-form ZArchive from a
separate thread, checks the `MEDIA_PROGRESS` stages, and covers the timeout
path and its late cleanup.

The machine-less media mode has its own gate:

```powershell
pwsh -File scripts/media-service-check.ps1
```

It starts the core with `-media-service`, authenticates to the loopback
channel, probes and browses a still sample, asserts that a machine command such
as `PAUSE` is rejected, and verifies the HTTP listener's `/health`,
`POST /command` media probe, `/events` and invalid-token rejection. The shell
starts one such process lazily for library and pre-launch identity, so this
gate covers the contract the shell depends on. Run the same gate against the
fallback core with
`pwsh -File scripts/media-service-check.ps1 -Core core/dist/xgrid2/XGridCore2.exe`;
the native `XGridCore2HostTests` target covers the Core2 `MEDIA` command
parser, the shared `CONFIG` settings resolver compatibility path and command
parser, XMU memory-unit FATX validation/attach/writeback, the `--mu` CLI
options, XDVDFS/XBE/FATX JSON builders, and the `DISPLAY` overlay commands,
style ranges, panel text and rasteriser.

`pwsh -File scripts/media-service-check.ps1 -Core core/dist/xgrid2/XGridCore2.exe
-Disc data/test-samples/zar/hello.zar` covers Core2's ZArchive probe and browse
when that local sample is present.

For Core2 itself, `pwsh -File scripts/build-native-xbased.ps1 -HostTests` (or
`bash scripts/build-native-xbased.sh --host-tests` on Linux) builds the core
and runs `XGridCore2HostTests`, `udptest`, `xbdmtest` (the xbdm.dll pool and
performance-counter import stubs for development builds), `zartest` (the
shared ZArchive reader, xbased wrapper, entry/file-tree synthesis and damage
refusal),
`xcheattest` (Xbox `.etm`/`.xbtf` trainer parsing and option metadata) and
`texpacktest` (the shared Xbox texture format decoder, canonical RGBA hash,
PNG/DDS replacement loader and mip generation). xbased's host test
suite also compiles `tests/native/core/zar_test.c` as `native/zar_test`,
`tests/native/core/xcheat_test.c` as `native/xcheat_test` and
`tests/native/core/texpack_test.c` as `native/texpack_test`. The primary core's
trainer parser, option application and XBE injection have the native
`tests/unit/test-xgrid-trainers.exe` unit test (`test-xgrid-trainers` in meson;
`test-xgrid-mods` also links the module), and the shared texture pack module has
`test-xgrid-texture-packs.exe` (`test-xgrid-texture-packs` in meson) for format
decode, hash, PNG/DDS load, pack priority and dumps. The xbased HLE host tests build
and run with `cmake`/`ctest` over `core/xbased/tests/hle`, and
`pwsh -File scripts/core2-smoke.ps1 -Disc <bootable-disc>` performs a live
Vulkan smoke launch (line control handshake, live `DISC LOAD` reload of the
same disc with completed status, HTTP `/health`, `/stats`, `/events`,
`/command` and `/config` checks including `CONFIG SET`/`RESET`
effective-value updates, invalid-token rejection, screenshot and clean quit with
both port files removed). The
reference-title smoke set runs local titles through the shell's headless Core2
path with scripted pad presses, a final core-side screenshot and WAV capture,
checking first-frame time, frames, a non-black sample, the WAV and clean exit;
it writes per-title logs and `reference-smoke.json`:

```powershell
pwsh -File scripts/core2-reference-smoke.ps1 -GamesDir 'E:\Microsoft Xbox' -WorkDir 'C:\Temp\core2-reference'
```

The managed `XGrid.Core.Tests` `Core2ShellIntegrationTests` launch
`tests/XGrid.FakeCore` — a protocol-faithful fake Core2 process — through
`XemuCoreSession`/`XemuCoreProcess` to cover the Core2 launch arguments
(including `--mu` memory-unit paths) and input-sink environment,
pause/step/speed, pad writes, screenshot requests, save states, memory cards,
statistics, refused command errors, graceful stop, graceful-stop timeout kill,
crash log/fault reporting, restart and Windows process-job cleanup. CI runs the
Windows CLANG64 build, manifest/CLI checks and both test suites in
`native-core2-windows`, the Linux build script, manifest/CLI checks and both
host test suites in `native-core2-linux`, and the GPU smoke in
`native-core2-windows-smoke` when `XGRID_RENDER_PARITY_DISC` is configured.
InspectCode and the managed gates cover the shell side; the Linux Core2 job
covers the POSIX control, XGDI, media and HLE host suites. On the Windows build
host, `pwsh -File scripts/msys2-lock.ps1 -Core2` verifies the CLANG64 package
lock.

The probe cache has its own native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-media-cache.exe
core/build/tests/unit/test-xgrid-media-cache.exe
```

It checks a hit, invalidation after a same-size header change, invalidation
after a size change, rejection of a non-JSON result and the default per-user
cache directory.

The Xbox DVD authentication builder has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-dvd-auth.exe
core/build/tests/unit/test-xgrid-dvd-auth.exe
```

It checks the MODE SENSE(10) page `0x3e` reply, MODE SELECT(10) challenge state
and response lookup, the encrypted Sphinx challenge table, the security
sector's certificate timestamp, SHA-1 digest and RSA signature test vector, and
the compatibility public-key blob.

The guest video timing helper has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-video-timing.exe
core/build/tests/unit/test-xgrid-video-timing.exe
```

It pins the VGA CRTC vertical-total conversion (525-line NTSC, 625-line PAL50
and the reset value) and the 50 Hz/60 Hz vblank interval choice.

The PVIDEO overlay decoder has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-pvideo.exe
core/build/tests/unit/test-xgrid-pvideo.exe
```

It covers both overlay register sets, the shared color key, per-overlay enable
bits, the derived input sizes for a maximum `SIZE_IN` (unity and non-unity
deltas), the input-size cap and the register reset. The shader test also checks
the generated programmable vertex-shader helper set and that the ILU tables are
only emitted when the program uses them.

The Vulkan debug override parser has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-vk-overrides.exe
core/build/tests/unit/test-xgrid-vk-overrides.exe
```

It checks the capability and quirk names, `-name`/`+name`/`-name`/`all`
parsing, left-to-right overrides, malformed-token rejection, defaults
preservation and formatted log masks.

The event ring has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-events.exe
core/build/tests/unit/test-xgrid-events.exe
```

It covers the stable code, the callback, the sequence lookup, the JSON
encoding, the log helper and independent rings.

The context policy has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-context.exe
core/build/tests/unit/test-xgrid-context.exe
```

It checks one context per process, one machine per process across context
lifetimes, and the running flag. The same executable runs concurrent
shared-memory stress tests: one thread publishes pad records and rumble updates
while another reads the section, and a display writer publishes frames while a
reader checks the header and frame counter. The tests fail on any torn field,
odd sequence or counter regression.

The lifecycle has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-lifecycle.exe
core/build/tests/unit/test-xgrid-lifecycle.exe
```

It checks phase order, stop-on-failure, the code 10 event, and the required
step set.

The fixed-function shader generator has a native test:

```powershell
ninja -C core/build tests/unit/test-xgrid-shaders.exe
core/build/tests/unit/test-xgrid-shaders.exe
```

It checks that two-sided lighting emits the back ambient, diffuse and specular
terms with the selected colour sources, that single-sided lighting does not, and
that the generated light colours use the `rgb` swizzle with material alpha read
from the lighting context instead of a separate uniform. It also checks the
pixel-shader texture component swizzle used on portability devices, including
the identity no-op and the depth-texture format markers.

Recording has container-level native tests:

```powershell
ninja -C core/build tests/unit/test-xgrid-record-avi.exe
ninja -C core/build tests/unit/test-xgrid-record-mp4.exe
ninja -C core/build tests/unit/test-xgrid-record-queue.exe
```

They feed synthetic frames and 48 kHz stereo audio through the live recorder
and the container encoder, then parse the produced file. Each file must contain
one video and one audio stream, media data and (for MP4) a duration of at least
one second. The AVI target always builds and covers the MJPEG fallback; the MP4
target builds when x264 is available and also covers encoder preference parsing,
runtime hardware probes with x264 fallback, direct NVENC/AMF/QSV/VideoToolbox
probes when a host provides them, the AV1 `av1C` configuration builder and
hardware-sized recording for H.264 and AV1. The container tests cover both the
copied frame path and the asynchronous capture-lease path. The queue test checks
in-order delivery, capture-lease ownership and rejection release, the
dropped-frame counter on a full queue and reset. Because encoding runs on the
worker, the container tests save or stop first, which drains the queue.
`scripts/native-test.*` selects only the targets the build configured.

`scripts/vulkan-validation-check.ps1` runs a windowed Vulkan core with the
Khronos validation layer and explicit synchronization validation enabled. It
fails on any `Validation Error`, `VUID-` or `SYNC-` message, or when no frame is
presented. The dashboard run covers the VGA path; pass a 3D title to cover the
display pass and the presenter handoff:

```powershell
pwsh -File scripts/vulkan-validation-check.ps1
pwsh -File scripts/vulkan-validation-check.ps1 -Disc 'D:\Games\Halo.iso'
pwsh -File scripts/vulkan-validation-check.ps1 -Disc 'D:\Games\Halo.iso' -PresentMode vrr
pwsh -File scripts/vulkan-validation-check.ps1 -Disc 'D:\Games\Halo.iso' -HdrMode hdr10
```

The layer is staged in `wt-data/vk-layer` on the Windows test host; point
`VK_LAYER_PATH` at another installation when needed. This is a development and
release-host check because hosted CI runners have no GPU surface.

On a Linux GPU host the same check runs the core directly with
`[display.vulkan] validation_layers = true` in the launch TOML. An X11 run must
log `VK_KHR_xlib_surface`; a Wayland run (start a compositor and set
`SDL_VIDEODRIVER=wayland`) must log `VK_KHR_wayland_surface`. Both must reach
`[vk present] first frame presented` without a `Validation Error`, `VUID-` or
`SYNC-` message. The X11 and Wayland platform checks are manual because hosted
runners have no Vulkan surface; set `VK_ICD_FILENAMES` to the real GPU ICD or to
lavapipe for a code-path check.

### HDR and VRR matrix

The Windows x64 HDR host (RTX 4070, HDR display, 960x540 window, native aspect
and scale fit) ran the recording check with `-HdrMode hdr10` and `-HdrMode
scrg` on ten titles each:

| Title | HDR10 | scRGB |
| --- | --- | --- |
| 4x4 Evo 2 (USA) | pass | pass |
| 007 - Agent Under Fire (USA) | pass | pass |
| 007 - Everything or Nothing (USA) | pass | pass |
| 007 - From Russia with Love (USA) | pass | pass |
| 007 - Nightfire (USA) | pass | pass |
| 50 Cent - Bulletproof (France) | pass | pass |
| Bad Boys II (Germany) | pass | pass |
| Destroy All Humans! (Germany) | pass | pass |
| Halo - Combat Evolved (USA) | pass | pass |
| Ninja Gaiden Black (USA) | pass | pass |

Both formats reached the expected swapchain (`hdr=1` on
`A2B10G10R10_UNORM_PACK32`, `hdr=2` on `R16G16B16A16_SFLOAT`) and produced a
video, audio and screenshot. `scripts/vulkan-validation-check.ps1 -HdrMode
hdr10|scrg` and `-PresentMode vrr` are clean.

`scripts/hdr-presentation-check.ps1` automates the display-side part of the
matrix on the HDR host. It runs the still sample in SDR, HDR10 and scRGB with a
visible Vulkan swapchain, requires the core log to report the requested
`hdr=0|1|2` and the matching HDR swapchain format (HDR10 `A2B10G10R10`/
`A2R10G10B10` or scRGB `RGBA16F`), and requires the core-owned captures to be
byte-identical:

```powershell
pwsh -File scripts/hdr-presentation-check.ps1
```

It captures at 3 s, before the still sample's display reconfiguration; on the
RTX 4070 host a visible Vulkan swapchain can lose the device when that
reconfiguration runs. This proves mode selection and SDR capture stability, not
the final panel colour. Visual colour accuracy with a colorimeter remains the
manual review.

For Core2, `scripts/core2-hdr-check.ps1` runs the same SDR, HDR10 and scRGB
modes through `XGridCore2.exe`, requires the `present: swapchain ... format N
hdr=N` log to match and requires the core-owned SDR screenshots to be
byte-identical. On an HDR-enabled display omit `-AllowSdrFallback` so HDR10 and
scRGB must activate; on a non-HDR test display pass `-AllowSdrFallback` to
require the logged fallback and identical SDR captures:

```powershell
pwsh -File scripts/core2-hdr-check.ps1
pwsh -File scripts/core2-hdr-check.ps1 -AllowSdrFallback
```

`scripts/present-mode-check.ps1` runs the dashboard with vsync, mailbox,
immediate and VRR presentations, reads the core's swapchain log and the binary
`STATS` block, and requires the reported `present_mode` to match the mode the
core actually selected after fallback. A VRR request that falls back to mailbox
or FIFO reports mailbox or vsync, not VRR:

```powershell
pwsh -File scripts/present-mode-check.ps1
```

On the Windows host the resolved table is `fifo/1`, `mailbox/2`, `immediate/3`
and `immediate/4` with `wait=1` for VRR.

`scripts/frame-parity-check.ps1` compares a fixed scene between OpenGL and
Vulkan. It runs both renderers with `--guest-frames`, captures the core's final
picture with `--screenshot`, and passes on byte-identical PNGs or within the
small picture-diff tolerance (mean, peak and changed-pixel share). The guest
frame must be a still point; an animated frame is not a renderer comparison.
A run has a `-TimeoutSeconds` guard (600 by default) and the check fails if
either renderer does not reach the requested guest frame, so a scene that never
flips cannot hang the gate. It needs firmware, an HDD image and the game media:

```powershell
pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 600
```

The historical **4x4 Evo 2 (USA)** scene at guest frame **600** is not a valid
parity anchor: it sits inside the title transition, and the title keeps moving
after it. The recorded 4x4 scene is the title at guest frame **28000**, reached
without input. The logo, vehicle and background are still; only the blinking
"Press START" prompt changes. `-Crop '0,0,1,0.72'` restricts the comparison to
the still region above the prompt, and the win-x64 OpenGL anchor is the
`04382C26...` pixel hash. The reference host's Vulkan crop differs by a peak of
2 levels and passes the cross-renderer tolerance. The still xgu sample remains
the byte-identical 3D gate; the
4x4 title adds a real-game scene. Record a new scene with `-UpdateAnchors`; the
script writes the per-backend SHA-256 to
`scripts/frame-parity-anchors.json`. A later run of the same scene and platform
then fails if either renderer's picture changed, even when both backends change
together:

```powershell
pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 600 -UpdateAnchors
pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 600
```

`-Crop L,T,R,B` takes fractions of the picture and applies to both the diff and
the recorded anchor. Use it only when the excluded area is a timing-dependent
overlay; the compared region must still be byte-identical or within the
tolerance. With a crop the guest counters may differ because the overlay
advanced, so the counter check is skipped and the compared picture decides.
OpenGL is the strict anchor; Vulkan is accepted within the cross-renderer
tolerance. `-PressFrames` drives a scene that
needs controller input, using the same `<frame>:<button>[:<hold-ms>]` syntax as
the headless switch.

Anchors are keyed by scene and platform (`win-x64`, `linux-x64`, `osx-arm64`)
and are recorded on the reference GPU. On a different GPU run with
`-SkipAnchors` or record a host-specific anchor with a `-Scene` suffix. The
dashboard is not a deterministic scene: it displays the host clock. Animated
boot frames are timing-dependent, so use a still point. Without a crop, the
check fails when the two guest counters differ and the PNGs differ; that catches
a scene that moved between the captures instead of recording it as an anchor.
`-Keep` keeps the run folders and screenshots; `-ReuseExisting` re-checks
existing captures without booting the core again.

The script copies the HDD image twice so the two runs do not share save data.
Use `-Keep` to inspect the run folders and screenshots, or tighten
`-MaxMeanDifference`, `-MaxPeakDifference` and `-MaxChangedPercent` for a
stricter comparison.

The `native-frame-parity` CI job runs the recorded scene on the self-hosted
Windows GPU host on the nightly and manual schedules. Set the repository
variables `XGRID_FRAME_PARITY_FIRMWARE` (the directory with the BIOS, MCPX and
EEPROM), `XGRID_FRAME_PARITY_HDD` and `XGRID_FRAME_PARITY_DISC`; the job is
skipped while any of them is unset. It builds the frontend, downloads the x64
core artifact, and runs the check with
`-Scene '4x4 Evo 2 (USA) title@28000' -GuestFrames 28000 -Crop '0,0,1,0.72'`.
The job uses the Windows x64 runner with the `gpu` label. The 4x4 scene is
enabled with `XGRID_FRAME_PARITY_SCENE_ENABLED=true`; the still-sample
`native-render-parity` job remains the deterministic 3D gate. The 4x4 job
passes `-TimeoutSeconds 1800` and a 90-minute job timeout because the reference
host's OpenGL path reaches guest frame 28000 slowly. Hosted CI runners
have no media or GPU; anchors for
`linux-x64` and `osx-arm64` are recorded on those reference hosts with
`-UpdateAnchors`. The macOS Vulkan 3D path is validated with the still xgu
sample and Smashing Drive; B11 is closed, and the remaining gate is the
Linux/macOS anchor pair (B12).

`scripts/event-check.ps1` runs the shell headless against the core with a real
disc and requires the Activity output to carry `[core:core] starting` and
`[core:core] stopped`. It needs firmware, the HDD image and one game image, so
it is a development and release-host check:

```powershell
pwsh -File scripts/event-check.ps1 -Disc 'D:\Games\Halo.iso'
```

`scripts/wasapi-soak.ps1` samples the core's audio statistics while a guest
runs and fails on a lost voice or a new underrun. It uses a working copy of the
HDD image, so the development image is untouched. The ten-minute run is the
release-host acceptance; `-StallSeconds` suspends the core long enough to drain
the endpoint and verifies that the underrun counter moves. `-LatencyMs 10` or
`20` requests the shared-mode low-latency engine and reports the negotiated
period; `-RequireLowLatency` fails when the endpoint falls back to 50 ms:

```powershell
pwsh -File scripts/wasapi-soak.ps1 -Minutes 10 -Disc 'D:\Games\Halo.iso'
pwsh -File scripts/wasapi-soak.ps1 -Minutes 1 -StallSeconds 4
pwsh -File scripts/wasapi-soak.ps1 -Minutes 10 -LatencyMs 10 -RequireLowLatency
```

The soak needs a real Windows audio endpoint and firmware/HDD media, so it is a
development and release-host check.

`scripts/core-soak.ps1` is the stateful soak. It runs from a private copy of the
HDD image and cycles snapshot save/load, disc eject/load, presentation filters
and overlays, and an OpenGL/Vulkan relaunch every `-CyclesPerSegment` cycles. It
samples the core's private memory and fails when a segment grows by more than
`-MaxGrowthMB` after warmup:

```powershell
pwsh -File scripts/core-soak.ps1 -Minutes 20
pwsh -File scripts/core-soak.ps1 -Renderers VULKAN -Minutes 3
pwsh -File scripts/core-soak.ps1 -Cycles 20 -CyclesPerSegment 4 -Keep
```

Vulkan, OpenGL and the NULL renderer stay flat in this loop. A snapshot load
invalidates the OpenGL vertex-buffer cache instead of re-uploading the whole
VRAM image, so an OpenGL soak no longer needs a Vulkan-only workaround.
`-NoDiscChanges` and `-NoPresentationChanges` narrow a diagnostic run. The
report is `wt-data/core-soak/soak.json`.

`scripts/snapshot-render-check.ps1` proves the snapshot restore is picture-stable
on both renderers. It boots a still sample, pauses, captures the core screenshot,
saves and loads a snapshot, steps one frame and captures again. The two PNGs must
be byte-identical (or within the small frame-diff tolerance):

```powershell
pwsh -File scripts/snapshot-render-check.ps1 -Renderer OPENGL
pwsh -File scripts/snapshot-render-check.ps1 -Renderer VULKAN
```

Both renderers currently produce the same SHA-256 before and after the load. The
check uses the core's own screenshot path; the shell never reads a frame.
`-Width`/`-Height` set the game window size, `-CoreConfig
'key=value;key=value'` adds core launch settings for the run, `-SkipSnapshot`
stops after the pre-save capture, and `-ShowWindow` keeps the core window
visible so a Vulkan swapchain is created. The HDR check uses the last three
options. The hard-disk copy is deleted after the core stops; pass `-KeepHdd` to
keep it for failure inspection.

`scripts/render-parity-check.ps1` wraps that harness into a deterministic
OpenGL/Vulkan picture comparison. It runs the same still 3D sample through both
renderers and requires the pre-save PNGs to be byte-identical or within a tight
host-rounding tolerance (mean 1.0, peak 4, changed 0.05%):

```powershell
pwsh -File scripts/render-parity-check.ps1
```

This is the companion to the guest-frame scene above: a test ISO can render a
still 3D picture without flipping the guest display, so the wall-clock boot is
stable where a title loading screen may be time-varying. The Windows host
records the sample at `-BootSeconds 8`; `linuxgpu` records it at
`-BootSeconds 3`, before the sample's display reconfiguration, where Intel
OpenGL and llvmpipe Vulkan are byte-identical. The Linux host's Ivy Bridge
Vulkan device is incomplete, so the Linux run selects the loader's llvmpipe
device with `VK_ICD_FILENAMES`. Use `-SkipSnapshot` on a host where the
snapshot-load check is unavailable; the renderer picture comparison still runs.
The Windows anchor is `EC7517…` on OpenGL and `69AC2F…` on Vulkan; the
difference is 10 pixels at peak 3 in a 5x13 region, within the tolerance.

`-UpdateAnchors` records the per-backend SHA-256 in
`scripts/render-parity-anchors.json` for the scene and platform (`win-x64`,
`linux-x64`, `osx-arm64`); a later run fails if the OpenGL picture changes, and
a Vulkan-only change must stay within the cross-renderer tolerance. Use
`-SkipAnchors` on a different GPU or host and
record a host-specific anchor with a `-Scene` suffix. The Windows and Linux
anchors are recorded; the macOS entry remains the B12 gate. A real Mac GPU is
needed because the hosted Apple Silicon host exposes `Apple Software Renderer`
for OpenGL, so its OpenGL capture is black; its Vulkan capture is within 0.01
mean and 0.02% changed of
the Windows GL anchor, but a real Mac GPU is needed for the GL/Vulkan pair.
The presenter now waits for the device before replacing an out-of-date
swapchain; the still-scene gate is byte-identical again. The 4x4 frame-600
capture is a title transition, not a renderer difference: the Vulkan frame at
the stable title point reproduces the recorded `34DB7C52...` picture, while the
OpenGL title continues to move. The frame gate now rejects a scene whose guest
counters differ and whose pictures differ, so an animated frame cannot be
recorded as a still anchor.

The still gate also exercises the region-aware surface-to-texture copy and the
register-group draw-state cache; the 4x4 Evo 2 frame-600 OpenGL capture still
matches its historical anchor (`34DB7C52...`).

`scripts/crash-report-check.ps1` proves the crash-report path. It starts the
core with `XGRID_CRASH_TEST=1`, which faults before the machine starts, so it
needs no firmware, GPU or audio endpoint:

```powershell
pwsh -File scripts/crash-report-check.ps1
```

Windows must leave a `.dmp`, a `.txt` summary and a `.json` event in the
report folder; Linux and macOS must leave the backtrace summary and the JSON
event. The check parses the event and requires `type` 3 and `level` 2. A POSIX
summary can be symbolized after the run with `python scripts/symbolize-crash.py
<report>`.

## Documentation gate

- Every documentation page must render as Markdown.
- Internal links must resolve within `docs/`.
- Code samples must be copy-pasteable and use the current command names.
- Do not link to removed historical pages.
- Keep `wiki/` in sync when user-visible behavior changes.

## Packaging gate

```powershell
pwsh -File scripts/package.ps1
pwsh -File scripts/package-verify.ps1
```

`package-verify.ps1` checks license completeness, archive contents, the bundled
Windows and Linux cores, Unix execute bits, SHA-256 sums, the package manifest
and the CLI version. See [Releasing](releasing.md).

The release workflow also generates the native CycloneDX SBOM
(`sbom-native.cdx.json`) and scans it with `osv-scanner`; both files are
attached to the release.

The provenance, host-boundary, core-baseline, package and git gates run in one
command with a stable order:

```powershell
pwsh -File scripts/release-gates.ps1 -Rids win-x64
pwsh -File scripts/release-gates.ps1 -Rids win-x64 -BuildPackage
```

It verifies an existing release tree by default; `-BuildPackage` runs
`scripts/package.ps1` first. The wrapper fails if any gate fails and prints a
per-gate summary. `package-verify.ps1` still refuses a dirty working tree, so
commit before the final run.

## Pull requests

- Keep one logical change per pull request.
- Include tests for behavior changes.
- Update documentation with the change.
- Do not commit firmware, HDD images or game data.
- Do not break the license/provenance records.

See [Contributing](contributing.md).
