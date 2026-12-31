# Logs and diagnostics

XGrid routes its diagnostic output through **Serilog**. The shell, the CLI and
the library code write to the same rolling log; warnings and errors can also be
forwarded to the centralized bug-report service. The **Activity** page shows the
same events inside the application.

Every control in the shell has a tooltip. Hover a button, menu item, path box,
slider or toggle to read what it does before changing it.

## The Activity page

**Activity** is the first place to look after a failed launch. It records:

- the launch plan and selected core;
- renderer, scale, RAM and audio backend;
- the inserted disc;
- process start/stop and exit codes;
- warnings and errors from the shell and hosting layer.

The Activity header names the active core session and its manifest
version/build, and each launch logs the resolved core identity and executable
path. The **About** page shows the configured core, its path, manifest feature
list and the active session core identity.

While a machine runs, the Activity header also shows the core's live
diagnostics: XBE title ID, guest flip rate, last frame time, total flips, draw
calls, emulated VRAM and the monitor refresh rate, plus the configured and
resolved frame-rate limits. Separate lines show shader and pipeline cache hits,
misses, last compile times and evictions, and the audio backend mode (WASAPI
for the primary core, SDL for Core2), frequency, buffer length, engine or
callback period, queued frames and underruns. The counters come from the core's
own profiling state;
the shell does not sample the picture. The core serves them over the control
channel, and older core builds leave the lines hidden. A final line
shows the shell's host-load sample: whole-host CPU, shell process CPU share,
thread count and working set.

Use the severity and category filters to narrow the list. **Copy selected** copies
only the lines selected in the text box; **Copy all** copies every visible line.
**Open log folder** opens the rolling-log directory. **Export diagnostics**
writes a text bundle with host identity, the configured and active core
identities (including manifest version/build and feature lists), the live core
snapshot, the current activity log and the core diagnostics snapshot; it is safe
to attach to an issue. Save-state and automatic-session sidecars also record the
core id, version and build so a state written by the primary xgrid core is
rejected by Core2 and vice versa. The log is selectable: drag over one or more
lines and press `Ctrl+C`.
**Select all** selects the whole visible log. The view follows the newest line
while **Auto-scroll** is on. The log dock at the bottom of the main window shows
the newest lines while you play and behaves the same way.

## Log files

Serilog writes one file per day to the per-user local application-data folder:

| Platform | Default folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\XGrid\logs` |
| Linux | `~/.local/share/XGrid/logs` |
| macOS | the .NET local application-data folder under `XGrid/logs` |

Files are named `xgrid-YYYYMMDD.log`; the last 14 days are kept. Set
`XGRID_LOG_DIRECTORY` to write somewhere else, or `XGRID_LOG_LEVEL` to
`Verbose`, `Debug`, `Information`, `Warning`, `Error` or `Fatal`.

`XGRID_FRONTEND_TRACE=1` raises the level to `Debug` for the native display and
game-window diagnostics.

The core writes its own log to `<data>/xemu/xgrid.log`, and the shell mirrors
the core's events into Activity and the rolling log. The shell captures the
core process's stdout and stderr on every host, so raw QEMU output is in that
file on Linux and macOS as well as Windows.

The core's `DIAGNOSTICS` command returns a JSON snapshot (build identity, OS,
CPU, renderer, graphics device, recent structured events and the newest crash
report). The shell caches it while the machine runs and includes it in a
faulted-session bug report. The report carries the crash summary and native
backtrace text; the minidump file itself stays local.

## What is logged

- application start and stop, version, data folder and command line;
- core start, stop and exit codes;
- settings read/write failures, corrupt settings files and their backups;
- media and display failures, with exception and stack trace at debug level;
- warning and error events from the shell and the emulator hosting layer;
- Vulkan capability, quirk and debug-override lines when a debug override is
  selected (see [Developer mode](developer-mode.md#vulkan-debug-capability-and-quirk-overrides)).

Hot emulator paths check `Log.IsEnabled` before formatting, so the rolling file
does not slow down normal execution. A caught exception is logged before it is
handled: expected shutdown and cancellation paths use `Debug`, recoverable user
failures use `Warning` or `Error`, and fatal startup failures use `Fatal`.

## Crash reports

The core writes its own crash report because only the crashing process can
describe its death. Windows writes a minidump and a text summary; Linux and
macOS write a backtrace summary and still let the OS apply its core-dump policy.
The shell logs the newest report in the crash folder.

On Linux and macOS, resolve the raw backtrace offsets to functions and source
lines from the source tree:

```text
python scripts/symbolize-crash.py ~/.local/share/XGrid/xemu/dumps/xgrid-crash-*.txt
```

Pass `--core` when the core is not at `core/dist/XGridCore` and `--tool` to
choose `llvm-symbolizer` instead of `addr2line`. A Windows minidump can be
opened in a debugger; the text summary is already symbolized by the operating
system.

For a hung core, attach gdb or lldb without killing it:

```text
bash scripts/attach-core.sh --pid <core pid> --full
```

The script prints every thread backtrace and detaches. Without `--pid` it uses
the newest `XGridCore` process. Linux may require a permissive
`/proc/sys/kernel/yama/ptrace_scope` or the same-user parent relationship.

## Bug reports

Warnings and errors are queued to
`https://www.purelogiccode.com/bugreport/api/send-bug-report`. The queue runs on
a background worker and respects the service limit of ten reports per minute.
The application never waits for the network on the UI thread.

Expected input and environment failures are logged to the console and the
rolling file but are not submitted. This covers a wrong path, a file that is
not an XDVDFS, FATX or XBE image, a truncated snapshot, an invalid command-line
option and a missing audio endpoint. Unexpected shell, hosting and emulator
failures remain reportable.

Every submitted report contains:

```text
=== Environment Details ===
Date
Application Name
Application Version
OS Version
Architecture
Bitness
Windows, Linux or MacOsX Version
Processor Count
Base Directory
Temp Path

=== Error Details ===
Error message

=== Exception Details ===
Type
Message
Source
StackTrace
```

A faulted core adds a `=== Core Details ===` block with the core identity
(primary xgrid or secondary xbased), version, commit, renderer, graphics device,
exit code, uptime, the newest crash report path, recent core events and the tail
of the core log. The shell's fault summary also names the active core identity
and executable path. The exception section
then uses `Type: XGridCoreFault`, `Source: xgrid-core` and the native backtrace
instead of a managed exception. The minidump or crash dump file is never
uploaded. The core log tail can contain local file paths that appeared in the
core's own messages; see [Privacy and data](../legal/privacy.md#bug-reports).

Set `XGRID_DISABLE_BUG_REPORTS=1` to disable forwarding. The log file is still
written.

## Usage statistics

At launch the shell sends one hit to
`https://www.purelogiccode.com/ApplicationStats/stats` with the application ID
`xgrid` and the running version. This populates the usage dashboard. The call is
best-effort: a network failure, an offline machine or a rate limit does not
affect startup. Headless runs send the same hit.

Set `XGRID_DISABLE_STATISTICS=1` to opt out.

## Update check

After the main window opens, the shell asks GitHub for the latest release. If the
tag is newer than the running build, a small dialog shows the current and latest
versions. **Download update** fetches the release package for this platform and
checks its published size and SHA-256; once staged, **Install now** applies it after
the shell and core exit and restarts, **Install on restart** queues it for the
next exit, and **Open verified package** remains available for manual install.
**Open GitHub** opens the release page and **Later** keeps the current build. If
the repository has no release yet, the checker falls back to tags; the download
action is then unavailable and the dialog points at the release page.

The download is user-initiated. The verified file is stored under the platform
local application-data folder in `XGrid/updates/<version>/`; nothing is executed
or installed until you choose **Install now**, **Install on restart** or the
manual open action after verification.

The repository is public, so no authentication is required. `XGRID_GITHUB_TOKEN`
is optional and only raises the GitHub API rate limit. A missing token never
disables the check.

Set `XGRID_DISABLE_UPDATE_CHECK=1` to skip it.

## Environment variables

| Variable | Effect |
| --- | --- |
| `XGRID_FRONTEND_DATA_DIR` | Data folder override. |
| `XGRID_CORE` | Core executable override (`XGRID_XEMU_CORE` is a legacy alias). |
| `XGRID_LOG_DIRECTORY` | Log folder override. |
| `XGRID_LOG_LEVEL` | Minimum Serilog level. |
| `XGRID_FRONTEND_TRACE` | `1` enables debug-level frontend/native diagnostics. |
| `XGRID_DISABLE_BUG_REPORTS` | `1` disables warning/error forwarding. |
| `XGRID_DISABLE_STATISTICS` | `1` disables the startup usage hit. |
| `XGRID_DISABLE_UPDATE_CHECK` | `1` disables the GitHub release check. |
| `XGRID_GITHUB_TOKEN` | Optional token for a higher GitHub API rate limit. |
| `XGRID_BUGREPORT_API_KEY` | Override the bug-report API key. |
| `XGRID_STATS_API_KEY` | Override the statistics API key. |
| `XGRID_DONATION_ENDPOINT` | Override the donation verification endpoint. |
| `XGRID_DONATION_PAGE` | Override the donation page URL. |
| `XGRID_DONATION_API_KEY` | Override the donation API key. |

The command line controls the emulator itself. See
[Configuration](../reference/configuration.md) and
[Command line and headless](headless.md).

## Reporting a good bug

Include:

- XGrid version and platform;
- renderer and core build;
- the exact message from Activity and the matching `xgrid-YYYYMMDD.log` lines;
- the image format (ISO/CHD/CCI/ZAR) and whether the same title works in
  upstream xemu 0.8.139;
- steps to reproduce, if they are reliable.

Use the [issue tracker](https://github.com/purelogiccode/XGrid/issues) for
emulation and UI bugs. Report vulnerabilities privately through
[GitHub Security Advisories](https://github.com/purelogiccode/XGrid/security/advisories)
or [`SECURITY.md`](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

## Related pages

- [Privacy and data](../legal/privacy.md)
- [Service endpoints](../reference/service-endpoints.md)
- [Supporting XGrid](donations.md)
- [Troubleshooting](../reference/troubleshooting.md)
