# Command line and headless runs

Headless mode runs the console without the XGrid window. The core still boots
and renders off-screen: the display sink publishes frames into a shared section
and XGrid counts them, so a run can be part of a script, a benchmark or a
regression job without presenting a picture.

The same command line can override settings for one session without changing
`settings.json`. Use `--locale <code>` to choose the interface language for one
run, for example `--locale de`, `--locale ja` or `--locale pt-br`.

Texture dumps and replacement packs work in headless runs too: when the title's
`texture-packs/<TITLEID>/selected.json` has `"dump": true`, both cores write
canonical `<hash>.png` files under `<data>/texture-dumps/<TITLEID>/`, and enabled
pack folders listed in that selection are applied on the launch. See
[Texture packs](texture-packs.md).

Headless, benchmark and scripted modes work with either core. The primary core
publishes the full shared display section; Core2 publishes the same counters-only
header and frame counter while keeping its `Console2` window hidden, and its
screenshots go through the core's own capture path. A core manifest without the
`headless` feature (for example an older Core2 build) is still rejected by
`XGrid.exe --headless`, `--benchmark` (and the switches that imply headless),
`XGrid.Cli test` and `XGrid.Cli record` with exit code `2` before opening a
window or starting a core process.

The release bundle and installer ship two executables: `XGrid.exe` for the
desktop shell and `XGrid.Cli.exe` for scripted work. The CLI shares the same
core and version and exposes `test`, `record`, `core-select`, `boot`, `testrom`,
`fatx`, `xdvdfs`, `xbe`, `disc title|browse`, `sector`, the Chihiro converters
and the diagnostics probes. Keep it beside `XGrid.exe`; it is the supported
surface for automation, media identity checks, benchmarks, render-test batches,
gameplay proof recordings, automatic core selection and headless runs.

## Quick start

Boot a disc for 30 seconds and write a JSON report:

```text
XGrid.exe --headless --seconds 30 --summary run.json --disc "D:\Games\Halo.iso"
```

Stop after 1,800 published frames instead of a wall-clock limit:

```text
XGrid.exe --headless --frames 1800 --disc "D:\Games\Halo.iso"
```

Stop after a fixed number of guest flips and capture the final frame through
the core's screenshot path:

```text
XGrid.exe --headless --guest-frames 600 --screenshot grab.png --disc "D:\Games\Halo.iso"
```

`--guest-frames` pauses the core at the limit. With `--screenshot`, the core
captures the last presented frame; without a screenshot the runner steps one
frame so the run still publishes a picture. `--screenshot` asks the core to
write its composed picture to the given PNG; the shell only moves the file. Use
a still point in the scene for repeatable captures.

`--screenshot-at 20,30` keeps one run and captures `<base>-20s.png` and
`<base>-30s.png` at those elapsed seconds. `--screenshot` supplies the base
path. This is useful for a boot-to-game comparison without starting the core
twice. The run stops after the last scheduled capture; `--seconds` remains the
upper bound if a capture is missed. `--screenshot-frame 27000,28000` does the
same at guest flip counts and writes `<base>-27000f.png`; it is the deterministic
companion for a scene driven by guest-frame input. `--press-at 22` presses A
once at 22 elapsed seconds, which is useful for the dashboard's disc launch.

`--press-frame 27000:start,29000:a` sends scripted buttons at guest flip counts,
and `--press 22:a` does the same at elapsed seconds. Each value is
`<when>:<button>[:<hold-ms>]`; the default hold is 150 ms and a per-press hold
overrides it. Both switches accept comma-separated specs or may be repeated.
Buttons are `a`, `b`, `x`, `y`, `start`, `back`, `white`, `black`,
`dleft`, `dup`, `dright`, `ddown`, `l3`, `r3`, `lt` and `rt`. A press goes to
all four pads by default so the dashboard finds the active port; use
`--press-pad 0` for a menu that reads every pad and would otherwise move several
rows per press.

On Linux and macOS, use the executable name without `.exe`.

## Benchmark runs

`--benchmark` is a headless run with a fixed frame budget so repeated runs are
comparable. With no limit it stops after 600 presented frames; `--frames` or
`--seconds` still takes precedence. The counters-only sink used by headless
runs keeps the historical continuous presentation pace, so an unchanged guest
picture still advances the presented-frame counter; normal window and
full-pixel paths wait for a new guest frame or surface update instead.

```text
XGrid.exe --benchmark --disc "D:\Games\Halo.iso" --summary bench.json
```

Keep the renderer, scale, filtering and host identical between runs, and use a
copy of the hard-disk image so save data cannot change the result. The report
adds `frameTime`, the average interval between presented frames, next to `fps`.
Both are measured between the first and last frame, so boot time does not dilute
the result. When the core supports the extended statistics layout, the report also
carries guest frame-time percentiles, a p99-derived 1% low, present-late
counters and the last frame's NV2A cache/shader counters.

A frame or guest-frame limit has a 30-minute wall-clock guard; add `--seconds`
to choose a different cap. With neither limit, a normal headless run stops
after 60 seconds.

## Renderer parity

`--guest-frames` plus `--screenshot` gives a fixed-scene comparison: both
renderers stop at the same guest frame, and each captures its composed picture.
The repository wraps this in `scripts/frame-parity-check.ps1`, which runs
OpenGL and Vulkan, hashes the two PNGs and prints the picture diff when they
differ. Identical captures pass immediately; a small per-channel mean, peak and
changed-pixel tolerance keeps driver rounding from failing the check:

```powershell
pwsh -File scripts/frame-parity-check.ps1 -Disc "D:\Games\Halo.iso" -GuestFrames 600
```

Pick a guest frame where the picture is still. An animated frame is a timing
test, not a renderer comparison. When a scene is still except for a small
timing-dependent overlay, `-Crop L,T,R,B` (fractions of the picture) restricts
the diff and the recorded anchor to the still region. The recorded 4x4 Evo 2
title uses `-GuestFrames 28000 -Crop '0,0,1,0.72'` to compare the logo and
vehicle while excluding the blinking "Press START" prompt. `-PressFrames`
drives a scene that needs controller input. The check needs firmware, an HDD
image and the game media; it is a development and release-host gate, not a
managed unit test.

A test ISO can render a still 3D picture without flipping the guest display. For
that case use the wall-clock companion, which runs the snapshot harness on both
renderers and requires the captured pictures to be byte-identical:

```powershell
pwsh -File scripts/render-parity-check.ps1
```

## Disc inspection

The console CLI identifies and browses media through the core, so one command
handles ISO/XISO, CHD, CCI, ZArchive, extracted game folders with `default.xbe`
and FATX memory-unit images without booting a console:

```text
xgrid disc title "D:\Games\Halo.iso"
xgrid disc title "D:\Games\Halo.iso" --json
xgrid disc browse "D:\Games\Halo.iso"
xgrid disc browse "D:\Games\Halo.iso" 0 1
xgrid disc browse "D:\cards\player.bin" --json
```

`--json` prints the probe or listing as a JSON object for scripts. The command
starts a short-lived machine-less media service; no game window or guest boot is
involved. `xgrid fatx` and `xgrid xdvdfs` remain for low-level filesystem
inspection.

## Scripted render tests

`XGrid.Cli test` runs one or more games headlessly, captures screenshots
through the core's own screenshot path and writes per-title and aggregate
reports. No Avalonia window and no game window are shown; the core keeps its
offscreen display context and its window hidden, like a `--headless` run.
Scripted tests require a core whose manifest advertises `headless` (or the
primary xgrid core). Core2 advertises it and runs hidden with its counters-only
sink and core-written screenshots using the Core2 launch path; pass
`--renderer VULKAN` when selecting Core2 with `--core` because it has no
OpenGL backend. An older Core2 manifest without the feature still fails early
with exit code `2` and a clear unsupported-core message.

Test every supported Xbox image under a folder:

```text
XGrid.Cli.exe test --folder "E:\Microsoft Xbox" --out D:\XGridTests\run
```

Test explicit images or a path list:

```text
XGrid.Cli.exe test --disc "D:\Games\Halo.iso" --out D:\XGridTests\halo
XGrid.Cli.exe test --list games.txt --scenario render-smoke --out D:\XGridTests\run
```

The built-in `render-smoke` scenario uses OpenGL, 1x scale, nearest filtering
and no audio, captures at 20 s and 30 s, and retries in a fresh hidden core run
at 45 s and 60 s when the first captures are not a render. Primary-core
scripted runs skip the console startup animation so titles reach their menus
sooner. The scenario compares captures with a dashboard baseline captured once per output folder
(reused while the scenario, firmware paths, core version/build, RAM size and
EEPROM profile are unchanged). Use
`--no-dashboard` to capture without dashboard classification, `--no-html` to
skip the gallery, and `--seconds <n>` to override the per-attempt wall-clock
limit.

Core, firmware and storage come from `settings.json` (`--data-dir <dir>`) or
the usual core lookup, and can be overridden for one batch with `--core`,
`--bios`, `--mcpx`, `--eeprom` and `--hdd`. Graphics can be overridden with
`--renderer`, `--scale`, `--filtering`, `--filter`, `--audio` and
`--audio-device`.

Batch controls:

| Switch | Meaning |
| --- | --- |
| `--resume` | Reuse results already in `report.json` when the scenario settings, core version/build and dashboard signature match; otherwise start fresh. New titles still run. |
| `--rerun-failed` | With `--resume`, also retry titles that previously failed. |
| `--fail-fast` | Stop the batch after the first failed title. |
| `--keep-scratch` | Keep the per-attempt scratch HDD/EEPROM folders. |
| `--dashboard-distance <0-64>` | Perceptual-hash tolerance when matching the dashboard (default 8). |

Every attempt copies the EEPROM and hard disk into its own scratch folder, so
tests do not modify the configured storage or leak save data between titles.
The core's stdout/stderr log is copied beside the title's evidence. Output:

```text
<out>/
  report.json                 aggregate report and resolved scenario
  report.html                 filterable gallery of screenshots and verdicts
  dashboard/
    baseline.json             cached dashboard hashes
    captures/*.png
  titles/<slug>/
    attempt-1.log, attempt-2.log
    captures/<label>.png
  shader-cache/<slug>/
```

Each title reports one status:

| Status | Meaning |
| --- | --- |
| `rendered` | At least one core-captured frame was non-black, not the boot animation and not the dashboard. |
| `dashboard` | Captures matched the dashboard baseline: the disc did not launch. |
| `boot` | Only the Xbox boot animation was captured. |
| `black` | Captures were black or empty of visible content. |
| `no-capture` / `timeout` | A capture point was missed or the run hit its limit. |
| `core-error` / `canceled` | The core failed, did not start, or the batch was interrupted. |
| `recording-failed` | A recording scenario could not start, finalize or verify the video. |
| `captured` | The scenario set `requireRendered: false`; captures are evidence without a render verdict. |

A render verdict is a smoke test, not a playability rating: a logo, menu or FMV
counts, and the scenario does not prove gameplay or stability. Exit codes are
`0` when every tested title passed, `1` when a title failed or the run was
canceled, and `2` for invalid configuration, firmware or media inputs.

Custom JSON scenarios control renderer, scale, filtering, audio, capture times
or guest flips, scripted button presses and retry captures:

```json
{
  "name": "title-check",
  "renderer": "OPENGL",
  "surfaceScale": 1,
  "filtering": "nearest",
  "presentationFilter": "nearest",
  "audio": "none",
  "maxSeconds": 120,
  "requireRendered": true,
  "captures": [
    { "label": "20s", "atSeconds": 20 },
    { "label": "menu", "atGuestFrame": 600 }
  ],
  "presses": [
    { "button": "start", "atSeconds": 5, "holdMs": 150, "pad": -1 }
  ],
  "retryCaptures": [
    { "label": "45s", "atSeconds": 45 }
  ]
}
```

`captures` and `presses` need either `atSeconds` or `atGuestFrame`; button
names match `--press`, combinations use `+` (for example `a+start`), `holdMs`
is 1 to 2000, and `pad` is `-1` for all four pads or `0` to `3`. Capture
labels must be unique and filesystem-safe. The batch runs titles sequentially
so GPU load and timings stay deterministic; pressing Ctrl+C stops the current
core cleanly and writes the partial report. Classification runs after each
core exits, so it adds no per-frame work to emulation.

## Gameplay proof recordings

`XGrid.Cli record` records one gameplay proof video per title headlessly
through the core's own recorder. No Avalonia window or game window is visible:
the core runs with the hidden counters-only sink and writes its own picture and
audio to the video file; the CLI only sends the destination path and settings
over the local control channel. Primary-core scripted runs skip the console
startup animation so titles reach their menus sooner.

```text
XGrid.Cli.exe record --disc "E:\Microsoft Xbox\4x4 Evo 2 (USA).chd" --out D:\XGridProofs\4x4
XGrid.Cli.exe record --folder "E:\Microsoft Xbox" --out D:\XGridProofs\all --resume
XGrid.Cli.exe record --disc "D:\Games\Halo.iso" --out D:\XGridProofs\halo --encoder nvenc --record-seconds 180
```

The built-in `gameplay-proof` scenario uses OpenGL, 1x scale, nearest filtering,
30 fps recording and no audio (the core still captures the APU mix for the
video), drives a scripted button sequence, records one 3-minute core-side video
from 18 s to 198 s and captures core screenshots at 200 s and 202 s. The
30 fps capture rate leaves headroom for heavier titles so dropped GPU readbacks
do not shorten the 3-minute video timeline. It runs one hidden core session per
title, one title at a time, with an isolated scratch copy of the EEPROM and hard
disk, like `test`. The generated table records which core produced each video:
`Primary (XGridCore.exe)` or `Core2 (XGridCore2.exe)`. Each recording also
stores the guest frames and measured FPS counted by the core between recording
start and stop.

Core2 records through the same command with its launch path and MJPEG AVI
output:

```text
XGrid.Cli.exe record --disc "D:\Games\Halo.chd" --out D:\XGridProofs\core2 ^
  --core core\dist\xgrid2\XGridCore2.exe --renderer VULKAN
```

Core2 shares one presenter capture path between screenshots, frame hashes and
recording. The built-in scenario places its screenshots after the recording
window; in a custom Core2 scenario keep captures outside the recording start and
duration. Core2's AVI header rate follows the measured capture duration, so a
slower capture does not play back faster than real time.

Recording overrides are `--encoder <auto|hardware|software|x264|nvenc|amf|qsv|videotoolbox|av1>`,
`--record-fps <1-120>`, `--record-quality <1-100>`, `--record-start <seconds>`
and `--record-seconds <n>`. Inputs, batch switches (`--resume`, `--rerun-failed`,
`--fail-fast`, `--keep-scratch`, `--no-dashboard`, `--no-html`,
`--dashboard-distance`), core/firmware overrides and graphics overrides work as
they do for `test`. Pass `--no-dashboard` to skip dashboard baseline caching.

Output:

```text
<out>/
  report.json               aggregate report with per-attempt recording metadata
  report.html               gallery with embedded video players and screenshots
  proofs.md                 title table linking each recording, core and encoder
  youtube.json              optional slug/title-ID -> YouTube URL mapping
  youtube-metadata.json     upload manifest: playlist "XGrid" and per-video metadata
  youtube-descriptions/     one plain-text YouTube description per video
  videos/<slug>.mp4|avi     proof videos written by the core
  titles/<slug>/
    attempt-1.log
    captures/<label>.png
  dashboard/
  shader-cache/<slug>/
```

A title is marked `Playable` in `proofs.md` only when its recording was
finalized and verified (container header present and the core reported no error)
and at least one core screenshot from the run was `rendered` (not black, not the
boot animation and not the dashboard). A verified video is still linked for a
failed title so the evidence can be reviewed. The result is a proof-record
workflow, not an automated review: watch each video before publishing it.

Custom JSON scenarios can add a `recording` section:

```json
{
  "name": "halo-proof",
  "renderer": "OPENGL",
  "maxSeconds": 240,
  "captures": [ { "label": "200s", "atSeconds": 200 } ],
  "presses": [ { "button": "start", "atSeconds": 21 } ],
  "recording": {
    "startAtSeconds": 18,
    "durationSeconds": 180,
    "fps": 60,
    "quality": 80,
    "encoder": "auto"
  }
}
```

`recording.startAtSeconds` (or `startAtGuestFrame`), `durationSeconds`, `fps`,
`quality` and `encoder` are validated with the rest of the scenario; omit both
start triggers to start as soon as the core control channel is ready, and
`enabled: false` turns the section off. `--resume` reuses completed titles and
their videos only while the scenario settings, core version/build and dashboard
signature still match; changed settings or a new core build rerun the titles.
`youtube-metadata.json` and `youtube-descriptions/<slug>.txt` carry the upload
title, the `XGrid` playlist name and a description listing the core, measured
FPS, XGrid version, renderer configuration and resolution. Fill in
`youtube.json` (keyed by title slug, 8-digit title ID or disc file name), then
run the same command with `--resume` to refresh `proofs.md`, `report.json`,
`report.html` and the YouTube metadata without re-recording. An unreadable
`youtube.json` is left untouched, and removing a link clears it from the next
report.

## Automatic core selection

`XGrid.Cli core-select` benchmarks each supplied title on the primary xgrid
core and Core2 under identical settings, picks the faster core with fewer
dropped frames, and can write the winner into the title's per-title `Core`
override in `settings.json`:

```text
XGrid.Cli.exe core-select --folder "E:\Microsoft Xbox" --out D:\XGridCoreSelect\run
XGrid.Cli.exe core-select --list games.txt --out D:\XGridCoreSelect\run --resume
XGrid.Cli.exe core-select --disc "D:\Games\Halo.iso" --out D:\XGridCoreSelect\halo --apply
```

Each core boots hidden for `--warmup` seconds (default 20) to reach the title
screen, then is measured for `--seconds` (default 20) while the same scripted
Start/A/direction presses run. The measured window records guest flips per
second, presented frames, p50/p95/p99 guest frame times, the 1% low and the
core's rolling presented-frame cadence (samples, p50/p95/p99/max/mean interval).
The cadence hitch ratio is `max(0, presentedP99 / presentedP50 − 1)`: a core
whose presented frames run evenly has a ratio near zero, while a core with long
hitches is penalized. A core's score is `guestFps × (1 − hitchRatio)`, so more
frames per second and fewer dropped/hitched frames both raise the score. (The
raw `present_late_count` remains in the report as a diagnostic, but it is not
used for scoring because the two cores count pacing lateness differently.) A
core that produces no valid rendered screenshot (black, boot animation or no
capture at warm-up or the end of the window) cannot win.

Core2 must beat the primary score by `--min-gain` percent (default 2) to
switch; ties and near-ties stay on the primary core so results do not churn
between runs. Both cores run with the same renderer and picture options;
`--renderer AUTO` (the default) selects Vulkan for both cores when their
manifests list it. Core, firmware and graphics overrides match `test`
(`--core1`, `--core2`, `--data-dir`, `--bios`, `--mcpx`, `--eeprom`, `--hdd`,
`--renderer`, `--scale`, `--filtering`, `--filter`). The primary core uses one
shared scratch copy of the hard-disk image for the batch instead of copying it
for every title.

`report.json` records both runs, the scores, the reason for the choice and the
screenshot evidence under `titles/<slug>/primary` and
`titles/<slug>/secondary`. `--resume` reuses completed titles only while the
measurement settings and core versions/builds match, and `--shard-index` /
`--shard-count` split a large list across hosts. With `--apply`, the winning
core is written to `TitleOverrides` in `<data>/settings.json` as
`title:XXXXXXXX` (or the absolute image path when no title ID is known). An
existing per-title `Core` value is kept unless `--overwrite` is also passed.
The result is recorded per title as `applied`, `unchanged`, `kept-existing` or
`error`; close the shell while applying so a concurrent settings save cannot
replace the file. Exit codes are `0` when every title resolved and any requested
write succeeded, `1` when unresolved titles or write errors remain (or the run
was canceled), and `2` for invalid configuration.

## Isolated run

Run against explicit firmware and a scratch hard disk, using an isolated data
folder:

```text
XGrid.exe --headless --seconds 20 ^
  --data-dir D:\Bench\data ^
  --core core\dist\XGridCore.exe ^
  --bios data\xemu\Complex_4627.bin ^
  --mcpx data\xemu\mcpx_1.0.bin ^
  --eeprom data\xemu\eeprom.bin ^
  --hdd D:\Bench\hdd.qcow2 ^
  --disc D:\Games\Halo.iso ^
  --summary D:\Bench\halo.json
```

The command line applies to the one process. It never rewrites the saved
settings, so a normal launch afterwards uses the configured values again.

If `--disc` is omitted, a configured default disc is used. With no disc at all,
the core boots the dashboard from the hard-disk image; Core2 uses its
`xemu/hdd` folder and needs the manifest's `dashboard` feature.

## Debugger

`--gdb` opens the QEMU gdbstub on loopback, `--gdb-port` changes its port,
`--gdb-wait` starts the guest paused and `--gdb-remote` listens on all
interfaces instead of loopback. See
[Developer mode and the gdbstub](developer-mode.md) for the gdb, Ghidra and IDA
workflow.

## What the run prints

```text
xgrid: core=D:\repo\core\dist\XGridCore.exe
xgrid: disc=D:\Games\Halo.iso
xgrid: renderer=OPENGL scale=1 filtering=linear filter=nearest size=640x480
xgrid: audio=none
xgrid: frames=1800 seconds=30.04 firstFrame=1.20 fps=60.02 frameTime=16.66ms stop=frames exit=0
xgrid: guestFrames=1799
xgrid: frameTimes p50=16.70ms p95=20.40ms p99=27.20ms onePercentLow=36fps late=0 maxLate=0.00ms
xgrid: inputLatency samples=120 p50=7.50ms p95=14.80ms p99=15.20ms max=15.30ms
xgrid: summary=D:\Bench\halo.json
```

When `--screenshot` is set, the report also prints `xgrid: screenshot=<path>`.
The `inputLatency` line appears when scripted pad updates changed between core
polls; without presses the fields are omitted.

| Field | Meaning |
| --- | --- |
| `frames` | Frames the core published from its rendering loop. |
| `guestFrames` | Guest flips completed in the run, when the extended statistics layout is available. |
| `seconds` | Wall-clock run length, including start-up and shutdown. |
| `firstFrame` | Seconds from process start to the first published frame. |
| `fps` | Frames per second between the first and last frame, so boot time does not dilute a benchmark. |
| `frameTime` | Average milliseconds between presented frames (`1000 / fps`). |
| `frameTimeP50Ms`, `frameTimeP95Ms`, `frameTimeP99Ms` | Guest frame-time percentiles over the core's last 300 frames. |
| `onePercentLowFps` | p99-derived low frame rate; a single startup stall cannot collapse it. |
| `presentLateCount`, `presentLateMaxMs` | Presentations that missed a paced deadline while a frame-rate limit is set, and the worst lateness. |
| `inputLatencySamples`, `inputLatencyP50Ms`/`P95Ms`/`P99Ms`/`MaxMs` | Rolling window of shell-to-controller input delivery latency from scripted pad updates; present when at least one update changed between polls. |
| `shaderCompileMs`, `pipelineCompileMs` | Last GL shader/program compile and Vulkan pipeline creation, when the extended statistics layout is available. |
| `textureUploads`, `surfaceDownloads`, `surfaceUploads` | NV2A cache counters from the last completed guest frame. |
| `surfaceToTextureFallbacks` | Surface-to-texture CPU fallbacks in the last completed guest frame. |
| `shaderGenerations` | Shader generations in the last completed guest frame. |
| `screenshot` | The PNG the core captured at the end of the run, when `--screenshot` was set. |
| `stop` | `duration`, `frames`, `guest-frames`, `core` (the guest powered off) or `cancel` (Ctrl+C). |
| `exit` | The core's exit code. |

An older core without the extended statistics layout cannot honour
`--guest-frames`; the run stops with `stop=guest-frames-unavailable` and exit
code `1`.

The frame count starts with the first published frame, so a short run spends a
larger share of its wall time in the boot path.

## JSON report

`--summary <path>` writes the same fields, plus the resolved settings:

```json
{
  "core": "D:\\repo\\core\\dist\\XGridCore.exe",
  "disc": "D:\\Games\\Halo.iso",
  "renderer": "OPENGL",
  "surfaceScale": 1,
  "filtering": "linear",
  "presentationFilter": "nearest",
  "width": 640,
  "height": 480,
  "audio": "none",
  "frames": 1800,
  "guestFrames": 1799,
  "seconds": 30.04,
  "firstFrameSeconds": 1.2,
  "fps": 60.02,
  "frameTimeMs": 16.66,
  "frameTimeP50Ms": 16.7,
  "frameTimeP95Ms": 20.4,
  "frameTimeP99Ms": 27.2,
  "onePercentLowFps": 36,
  "presentLateCount": 0,
  "presentLateMaxMs": 0,
  "inputLatencySamples": 120,
  "inputLatencyP50Ms": 7.5,
  "inputLatencyP95Ms": 14.8,
  "inputLatencyP99Ms": 15.2,
  "inputLatencyMaxMs": 15.3,
  "textureUploads": 2,
  "surfaceDownloads": 2,
  "surfaceUploads": 0,
  "surfaceToTextureFallbacks": 0,
  "shaderGenerations": 0,
  "stop": "frames",
  "exitCode": 0,
  "result": 0
}
```

The folder is created when it does not exist. A summary or screenshot write
failure is reported and turns the process exit code into `1`.

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | The run completed and the core shut down cleanly. |
| `1` | The core failed to start, ended with an error, did not shut down in time, or did not write the requested screenshot. |
| `2` | A switch, firmware path, media path or generated core configuration was rejected. |
| `3` | The core ran but published no frames; check the renderer and that the binary is the XGrid core. |

A run with `--renderer NULL` presents no picture. The display path still
publishes frames, so the run ends normally; use it for diagnostics, not for
visual output.

## Session overrides

The full list is in [Configuration](../reference/configuration.md). Switches are
case-insensitive and accept both `--name value` and `--name=value`.

| Area | Switches |
| --- | --- |
| Launch | `--disc`, `--core`, `--data-dir`, `--bios`, `--mcpx`, `--eeprom`, `--hdd` |
| Graphics | `--renderer`, `--scale`, `--filtering`, `--filter`, `--aspect`, `--fit` |
| Machine | `--ram`, `--cpu-clock`, `--audio`, `--audio-device` |
| Headless | `--headless`, `--benchmark`, `--seconds`, `--frames`, `--guest-frames`, `--screenshot`, `--screenshot-at`, `--press-at`, `--summary`, `--gdb`, `--gdb-port`, `--gdb-wait`, `--gdb-remote` |

`--seconds`, `--frames`, `--guest-frames`, `--screenshot`, `--summary` and
`--benchmark` select headless mode even when `--headless` is omitted. A
positional image path also works when it ends in `.iso`, `.xiso`, `.chd`,
`.cci`, `.zar` or `.bin`; it implies `--autostart`. An
unquoted path that a launcher split at spaces is reassembled before it is
inserted. A `.bin` path boots the Sega Chihiro with the firmware configured in
**Settings → System → Sega Chihiro**. Use `--` to stop parsing and pass the rest
to Avalonia unchanged.

## CI recipe

A minimal Windows job can use a self-contained frontend plus a prepared data
folder:

```powershell
$env:XGRID_DISABLE_STATISTICS = '1'
$env:XGRID_DISABLE_UPDATE_CHECK = '1'
XGrid.exe --headless --seconds 15 `
  --data-dir C:\ci\xgrid-data `
  --disc C:\ci\games\smoke.iso `
  --summary C:\ci\artifacts\smoke.json

if ($LASTEXITCODE -ne 0) { throw "XGrid smoke run failed: $LASTEXITCODE" }
```

Keep firmware and game images out of the repository; stage them as CI secrets
or pre-provisioned runner assets. See
[Quality gates](../development/quality-gates.md) for the repository's own
`headless-check.ps1` gate.

## Host notes

- Headless mode uses the XGrid display sink. A stock upstream xemu binary has
  neither the sink nor the POSIX shared-memory transport, so it publishes no
  frames. Core2 implements the same 32-byte counters-only shared section and
  publishes its own screenshots through its capture path.
- The primary core still creates an OpenGL context for off-screen rendering, and
  Core2 creates a hidden Vulkan swapchain window. A host with a working desktop
  driver is enough on Windows; on Linux and macOS the SDL video backend must be
  able to create a hidden window (use Xvfb on a server without a display).
- Audio defaults to the `none` (null) backend for a headless run. Pass
  `--audio wav` to capture to `audio.wav` in the core working directory instead,
  or `--audio-device` with a backend-specific device.
- The hard-disk image is written when the core shuts down, including on a
  duration or frame limit. Use a copy of the image for repeatable benchmark runs.
- The run uses the configured renderer unless `--renderer` overrides it. For a
  throughput benchmark, keep the real renderer and compare runs on the same host.
- The core and firmware must be the XGrid build and the files you supply; no
  firmware or game data is bundled.

## Related pages

- [Configuration](../reference/configuration.md) — every switch and file.
- [Display and filters](display.md) — presentation and renderer settings.
- [Architecture](../reference/architecture.md) — the display sink and hosting.
- [Logs and diagnostics](diagnostics.md) — the rolling log and opt-outs.
