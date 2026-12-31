# Logging and diagnostics

XGrid routes diagnostics through **Serilog**. The shell, CLI and library code
write to one rolling log; warnings and errors can be forwarded to the bug-report
service. The **Activity** page shows the same events in the app.

## Activity

**Activity** records the launch plan, resolved core identity and path,
renderer, scale, RAM, disc, audio backend, core start/stop and failures. The
header names the active core session with its manifest version/build. The
**About** page shows the configured core, path, manifest features and active
session core identity; **Export diagnostics** includes both configured and
active core identities plus their feature lists. Save-state and automatic
session sidecars record the core id, version and build, so states cannot be
mixed between the primary xgrid core and secondary xbased Core2. While a machine
runs, the header also shows the guest title ID, flip rate, frame time, flips, draw calls, emulated VRAM, the
monitor refresh rate, the configured and resolved frame-rate limits and the
active Vulkan presentation/HDR mode from the core's profiling state. Separate
lines show shader and pipeline cache hits, misses, last compile time and
evictions, plus audio backend mode (WASAPI for the primary core, SDL for
Core2), frequency, buffer length, engine or callback period, queued frames and
underruns. A final line shows whole-host CPU, the shell process CPU
share, its thread count and working set. **Severity** and **category** filters narrow
the list. **Copy selected** copies only the selected lines, **Copy all** copies
every visible line, **Open log folder** opens the rolling logs and **Export
diagnostics** writes a shareable text bundle with host identity, the live core
snapshot and the activity log. The log is selectable: drag over lines and press
`Ctrl+C`, or use **Select all**. The view follows the newest line while
**Auto-scroll** is on. The log dock shows the newest lines while you play and is
selectable in the same way.

## Log files

| Platform | Default folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\XGrid\logs` |
| Linux | `~/.local/share/XGrid/logs` |
| macOS | the .NET local application-data folder under `XGrid/logs` |

Files are `xgrid-YYYYMMDD.log`; 14 days are kept. Override with
`XGRID_LOG_DIRECTORY` or set `XGRID_LOG_LEVEL` to `Verbose`, `Debug`,
`Information`, `Warning`, `Error` or `Fatal`. `XGRID_FRONTEND_TRACE=1` enables
debug-level frontend/native diagnostics.

The core writes `<data>/xemu/xgrid.log`. The shell captures the core process's
stdout and stderr on every host, so raw QEMU output is in that file on Linux and
macOS too. When Vulkan debug capability or quirk overrides are selected, the
core logs the effective configuration there; see [Developer mode](Developer-Mode).

The core's `DIAGNOSTICS` command returns build identity, OS, CPU, renderer,
graphics device, recent structured events and the newest crash report. A
faulted-session bug report includes that snapshot, the core log tail and the
native backtrace text; the binary dump stays local.

## Bug reports and statistics

Warnings and errors are queued to the bug-report service on a background worker
(ten per minute maximum). A report contains the environment, application
version, message and exception details. It does not contain game data, firmware,
save states or screenshots. Expected input failures, such as a wrong path, an
invalid image or a truncated snapshot, stay in the local log and are not
submitted.

One usage hit is sent at launch with the application ID and version only.

Opt out:

```text
XGRID_DISABLE_BUG_REPORTS=1
XGRID_DISABLE_STATISTICS=1
XGRID_DISABLE_UPDATE_CHECK=1
```

## Update check

After the window opens, XGrid checks the latest GitHub release at most once per
day. If a newer version exists, the dialog offers **Download update**, **Open
GitHub**, **Skip this version** or **Later**. The download action fetches the
package for your platform and verifies its published size and SHA-256; the
staged package can then be installed with **Install now** (restart after exit) or
**Install on restart** (next exit), or opened manually. Nothing is installed
without your choice.
Offline and metered connections skip the automatic check, and **Settings →
Updates** always has **Check now**. The repository is public, so no token is
required; `XGRID_GITHUB_TOKEN` is optional and only raises the API rate limit.

## RenderDoc frame capture

The core has an opt-in RenderDoc capture hook at the NV2A guest-frame boundary
for OpenGL and Vulkan, off by default. Set `XGRID_RENDERDOC_FRAMES` (`0`
default, or `1`..`300`) and optionally `XGRID_RENDERDOC_DELAY_FRAMES`
(`0`..`1000000`) in the core launch environment and inject RenderDoc into the
`XGridCore` process. Without the variable the core does not load RenderDoc or
change the render loop; the shell never loads RenderDoc or receives pixels.
RenderDoc writes its own local capture files, never committed or uploaded. See
[Developer mode](Developer-Mode).

## Reporting a bug

Include the version, platform, renderer, core build, the Activity lines and the
matching log excerpt. Use the
[issue tracker](https://github.com/purelogiccode/XGrid/issues). For
vulnerabilities, use private reporting per
[SECURITY.md](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

Full guide: [Logs and diagnostics](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/diagnostics.md)
and [Privacy and data](Privacy).
