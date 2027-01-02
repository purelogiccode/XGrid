# Headless and command line

`XGrid` accepts settings overrides and can run the console
without opening the shell window. The core still boots and renders off-screen;
the run counts published frames for scripts and benchmarks.

The portable bundle and installer include `XGrid.Cli.exe` beside `XGrid.exe`.
It shares the same core and version and provides `test` for scripted render
test batches, `record` for headless gameplay proof recordings, `core-select`
for automatic per-title core selection, plus `boot`, `disc title|browse`,
`fatx`, `xdvdfs`, `xbe`, `sector` and the Chihiro converters for automation and
media checks.

Texture dumps and replacement packs work in headless runs too: when the title's
`texture-packs/<TITLEID>/selected.json` has `"dump": true`, both cores write
canonical `<hash>.png` files under `<data>/texture-dumps/<TITLEID>/`, and enabled
pack folders listed in that selection apply on the launch. See
[Texture packs](Texture-Packs).

Headless, benchmark and scripted runs work with either core. Core2 uses the same
counters-only shared header and frame counter while keeping its `Console2`
window hidden, with screenshots through its own capture path. A Core2 manifest
without `headless` (an older build) is still rejected by
`XGrid.exe --headless`/`--benchmark`, `XGrid.Cli test` and `XGrid.Cli record`
before launch with exit code `2` and a clear unsupported-core message.

## Examples

Boot a disc for 30 seconds:

```text
XGrid.exe --headless --seconds 30 --disc "D:\Games\Halo.iso"
```

Stop after 1,800 frames and write the JSON report:

```text
XGrid.exe --headless --frames 1800 --summary run.json --disc "D:\Games\Halo.iso"
```

Stop at a fixed guest frame and capture the final picture through the core:

```text
XGrid.exe --headless --guest-frames 600 --screenshot grab.png --disc "D:\Games\Halo.iso"
```

`--guest-frames` pauses the core at the limit. With `--screenshot` it captures
the last presented frame; without a screenshot it steps one frame so the run
still publishes a picture. Use a still point in the scene for repeatable images.

`--press-frame 27000:start,29000:a` sends scripted buttons at guest flip counts;
`--press 22:a` does the same at elapsed seconds. Each value is
`<when>:<button>[:<hold-ms>]`, the default hold is 150 ms, and both switches
accept comma-separated specs or may be repeated. `--press-pad 0` sends the press
to one pad instead of all four.

Benchmark with a fixed frame budget (600 frames by default):

```text
XGrid.exe --benchmark --summary bench.json --disc "D:\Games\Halo.iso"
```

Use explicit firmware and an isolated data folder:

```text
XGrid.exe --headless --seconds 20 ^
  --data-dir D:\Bench\data ^
  --core core\dist\XGridCore.exe ^
  --bios data\xemu\Complex_4627.bin ^
  --mcpx data\xemu\mcpx_1.0.bin ^
  --eeprom data\xemu\eeprom.bin ^
  --hdd D:\Bench\hdd.qcow2 ^
  --disc D:\Games\Halo.iso
```

A positional `.iso`, `.xiso`, `.chd`, `.cci`, `.zar` or Chihiro `.bin` path is a
`--disc` shortcut and powers on. An unquoted path that a launcher split at
spaces is reassembled first. A `.bin` uses the firmware configured in
**Settings → System → Sega Chihiro**.

## Common switches

| Switch | Meaning |
| --- | --- |
| `--disc <path>` | Disc image to insert and boot. |
| `--core <path>` | Explicit emulator binary for this run. |
| `--data-dir <path>` | Shell data folder for this run. |
| `--locale <code>` | UI language for this run (`en`, `de`, `ja`, `pt-br`, ...). |
| `--bios`, `--mcpx`, `--eeprom`, `--hdd` | Firmware and storage overrides. |
| `--renderer <OPENGL\|VULKAN\|NULL>` | Core renderer. |
| `--scale <1-8>` | Internal surface scale. |
| `--filtering <linear\|nearest>` | Core texture filtering. |
| `--filter <mode>` | Presentation filter: `nearest`, `bilinear`, `scanline`, `crt`, `sharp-bilinear`, `crt-curved`, `bicubic`, `lanczos`, `scale2x`, `crt-slot`, `crt-shadow`, `cas` or `fsr`. |
| `--aspect`, `--fit`, `--ram`, `--cpu-clock`, `--audio`, `--audio-device` | Display, memory, CPU clock cap and audio overrides. |
| `--headless`, `--benchmark`, `--seconds`, `--frames`, `--guest-frames`, `--screenshot`, `--screenshot-at`, `--screenshot-frame`, `--press-at`, `--press`, `--press-frame`, `--press-hold-ms`, `--press-pad`, `--summary` | Headless controls. |
| `-h`, `--help`, `--version` | Reference and version. |

`--screenshot-at 20,30` writes `<base>-20s.png` and `<base>-30s.png` and stops
after the last capture; `--screenshot-frame 27000,28000` does the same at guest
flips. `--press-at 22` presses A once for the dashboard. The gdbstub switches
are listed in [Developer mode](Developer-Mode).

Use `--` to stop parsing and pass the rest to Avalonia. Overrides are not saved to
`settings.json`. `--seconds`, `--frames`, `--guest-frames`, `--screenshot`,
`--screenshot-at`, `--screenshot-frame`, `--press`, `--press-frame`, `--summary`
and `--benchmark` imply `--headless`.

Without a limit, a headless run stops after 60 seconds and a benchmark stops
after 600 frames. A frame or guest-frame limit with no time cap runs until that
many frames or guest flips.

## Scripted render tests

`XGrid.Cli test` runs one or many Xbox disc images headlessly, captures
core-written PNG screenshots and writes `report.json`, `report.html`, per-title
logs and screenshots. It never opens the Avalonia shell or a game window. The
configured core must advertise `headless` (or be the primary xgrid core). Core2
advertises it and runs hidden with its counters-only sink using the Core2 launch
path; pass `--renderer VULKAN` when selecting Core2 with `--core` because it has
no OpenGL backend. An older Core2 manifest without the feature is rejected with
exit code `2` before any test starts.

```text
XGrid.Cli.exe test --folder "E:\Microsoft Xbox" --out D:\XGridTests\run
XGrid.Cli.exe test --disc "D:\Games\Halo.iso" --scenario render-smoke --out D:\XGridTests\halo
```

The built-in `render-smoke` scenario uses OpenGL 1x nearest, no audio, captures
at 20s and 30s and retries at 45s/60s in a fresh hidden core run when needed.
Primary-core scripted runs skip the console startup animation so titles reach
their menus sooner. Each title gets an isolated scratch copy of the EEPROM and
hard disk.
The dashboard baseline is captured once per output folder and cached while the
scenario, firmware, core version/build, RAM size and EEPROM profile are
unchanged. Use `--resume` to reuse completed results when those settings and
the dashboard signature match (otherwise it starts fresh), `--rerun-failed`, `--fail-fast`,
`--no-dashboard`, `--no-html`, `--keep-scratch`, and the same `--core`,
`--data-dir`, firmware, renderer, scale, filtering and audio overrides as a
headless run.

Custom JSON scenarios define `captures` (`atSeconds` or `atGuestFrame`),
`presses` (`button`, `atSeconds`/`atGuestFrame`, `holdMs`, `pad`) and
`retryCaptures`. Statuses are `rendered`, `dashboard`, `boot`, `black`,
`no-capture`, `timeout`, `core-error`, `recording-failed`, `canceled` or
`captured` (`requireRendered: false`). A render pass means a core screenshot was
non-black, not the boot animation and not the dashboard; it is not a
playability rating. Exit codes: `0` all passed, `1` failure or canceled, `2`
invalid configuration.

## Gameplay proof recordings

`XGrid.Cli record` records one proof video per title headlessly through the
core's own recorder. No Avalonia window or visible game window is shown: the
core runs hidden, encodes its own picture and audio, and only receives the path
and settings. Titles run sequentially, one core session at a time. The built-in
`gameplay-proof` scenario drives scripted input, records a 3-minute video at
30 fps from 18s to 198s and captures core screenshots at 200s and 202s.

```text
XGrid.Cli.exe record --folder "E:\Microsoft Xbox" --out D:\XGridProofs\all --resume
XGrid.Cli.exe record --disc "D:\Games\Halo.iso" --out D:\XGridProofs\halo --encoder nvenc
XGrid.Cli.exe record --disc "D:\Games\Halo.chd" --out D:\XGridProofs\core2 ^
  --core core\dist\xgrid2\XGridCore2.exe --renderer VULKAN
```

Recording overrides are `--encoder`, `--record-fps`, `--record-quality`,
`--record-start` and `--record-seconds`; inputs, batch controls, firmware and
graphics overrides match `test`. Output adds `proofs.md` (title table with
result, video link, duration, encoder, core and YouTube columns),
`youtube.json` (optional slug/title-ID to URL mapping), `youtube-metadata.json`
and `youtube-descriptions/<slug>.txt` (upload titles, the `XGrid` playlist name
and descriptions with core, measured FPS, XGrid version, video renderer
configuration and resolution), `videos/<slug>.mp4|avi` and per-attempt
recording metadata in `report.json` (including the core flavor, executable,
version and measured guest FPS). A title is `Playable` when its recording is
verified and at least one screenshot is rendered; watch the video before
publishing. Core2 records MJPEG AVI with a header rate matching the measured
capture duration and shares one capture path with screenshots, so custom Core2
scenarios should keep captures outside the recording window. Fill in
`youtube.json` and run again with `--resume` to refresh the table and YouTube
metadata without re-recording. An unreadable mapping is left untouched, and
removing a link clears it from the refreshed report.

## Automatic core selection

`XGrid.Cli core-select` runs each title headlessly on the primary xgrid core and
Core2 with the same renderer, picture options and scripted input, then picks the
better core. After `--warmup` seconds (default 20) it measures a `--seconds`
window (default 20): guest FPS and presented frames, guest frame-time
percentiles and 1% low, and the rolling presented-frame cadence
(p50/p95/p99/max interval). The score is `guestFps × (1 − hitchRatio)`, where
`hitchRatio = max(0, presentedP99 / presentedP50 − 1)`; a core without a valid
rendered screenshot cannot win. Core2 must beat the primary score by
`--min-gain` percent (default 2) to switch, so ties and near-ties stay on the
primary core.

```text
XGrid.Cli.exe core-select --folder "E:\Microsoft Xbox" --out D:\XGridCoreSelect\run
XGrid.Cli.exe core-select --list games.txt --out D:\XGridCoreSelect\run --resume
XGrid.Cli.exe core-select --disc "D:\Games\Halo.iso" --out D:\XGridCoreSelect\halo --apply
```

`report.json` keeps both core measurements, scores, the reason and screenshots;
`--resume` reuses completed titles while settings and core builds match, and
`--shard-index`/`--shard-count` split a large list across hosts. With `--apply`
the winner is written to the per-title `Core` override in `settings.json`
(`title:XXXXXXXX`, or the image path when no title ID is known); existing
overrides are kept unless `--overwrite` is passed. Close the shell while
applying. Exit codes: `0` all resolved, `1` unresolved titles/write errors or
canceled, `2` invalid configuration.

Full details: [Command line and headless](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/headless.md)
and [Video recording](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/recording.md).

## Output and exit codes

```text
xgrid: renderer=OPENGL scale=1 filtering=linear filter=nearest size=640x480
xgrid: audio=none
xgrid: frames=1800 seconds=30.04 firstFrame=1.20 fps=60.02 frameTime=16.66ms stop=frames exit=0
xgrid: guestFrames=1799
```

## Renderer parity

`scripts/frame-parity-check.ps1` runs OpenGL and Vulkan at the same guest frame,
captures one screenshot from each and compares the PNGs by hash and a small
picture-diff tolerance:

```powershell
pwsh -File scripts/frame-parity-check.ps1 -Disc "D:\Games\Halo.iso" -GuestFrames 600
```

Choose a still point in the scene; an animated frame is a timing test rather
than a renderer comparison. When a scene is still except for a small
timing-dependent overlay, `-Crop L,T,R,B` restricts the comparison and the
recorded anchor to the still region. The recorded 4x4 Evo 2 title uses
`-GuestFrames 28000 -Crop '0,0,1,0.72'` to compare the logo and vehicle while
excluding the blinking "Press START" prompt. `-PressFrames` drives a scene that
needs controller input. The check needs firmware, an HDD image and the game
media, so it runs on a development or release host.

| Code | Meaning |
| --- | --- |
| `0` | Clean run. |
| `1` | Core failure or an unwritable summary. |
| `2` | Invalid switches, firmware or media. |
| `3` | No frames were published. |

Audio defaults to the `none` (null) sink. The hard disk is written at shutdown,
so benchmark jobs should use a copy. Off-screen rendering still needs a working
OpenGL context; on a Linux server without a display, run under Xvfb.

Full guide: [Command line and headless](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/headless.md)
and [Configuration](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/configuration.md).
