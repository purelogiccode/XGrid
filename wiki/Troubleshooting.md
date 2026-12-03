# Troubleshooting

Start with **Activity**. It records the launch plan, renderer, disc, audio backend
and failures. The full exception is in the rolling log under `XGrid/logs` in the
per-user local application-data folder.

## First checks

1. Is a BIOS configured and found?
2. Are the MCPX, EEPROM and HDD images present?
3. Is the core under `core/xgrid/` or at the configured path?
4. On Linux/macOS, is the core's own window visible?
5. What is the first error in Activity?

Use **File → Open Config Folder** to reach `settings.json` and `xemu.toml`.
Separate-process mode also writes `<data>/xemu/xgrid.log`.

## Power-on

| Message | Fix |
| --- | --- |
| "Choose a BIOS image first." | Set **Settings → System → BIOS image**. |
| "The emulator binary was not found." | Set **Emulator binary**, `XGRID_CORE`, or build `xemu/dist`. |
| "The in-process core library is not available…" | Build `xgrid_core.dll` or use the separate process deliberately. |
| The core opens its own window | Wayland or macOS hosting; X11 and Windows embed the picture. |
| Save-state entries disabled | The core control channel did not start; use a matching core build and check Activity. |
| A core crash closes the whole app | Switch **Core hosting** to **Separate process**. |

## Repeated core exits

`xemu/xgrid-crash.json` is written before a launch and cleared on a clean stop.
After two consecutive unexpected exits, the next start offers **Start in safe
mode** (OpenGL renderer and null audio) or **Start normally** to clear the
marker. A clean stop resets the count.

The core writes its own report before it dies: a minidump and summary under
`xemu/dumps/` on Windows, a backtrace summary there on Linux and macOS. The
shell logs the newest report after a fault or on the next start and never
uploads it.

## Display

| Symptom | Fix |
| --- | --- |
| Black display | Wait for the core; check Activity; try OpenGL and scale 1; set **AV pack** to **HDTV**. |
| Colored/stale bottom band after resize | Update the core; resizes avoid copied client bits, reconcile the target size, clear the full target, clamp edge sampling and render out-of-range rows as black. |
| No filters | Relaunch the separate process; in-process applies live. |
| Low FPS | Scale 1, OpenGL, close background work; try a 60 fps limit with **Skip missed frames**. |
| Vulkan missing | Build has no Vulkan; use OpenGL. |
| Headless no frames | Use the XGrid core; try `--renderer OPENGL`. |

## Input

| Symptom | Fix |
| --- | --- |
| Keyboard ignored | Focus the window; leave text fields; power on. |
| Controller not found | Connect it; check the Activity log and the OS device list. |
| Wrong button | Remap in Settings → Input. |
| Drift | Raise the dead zone. |
| Player 2-4 does nothing | Assign a controller slot to that port. |
| No input on Linux/macOS | On X11 focus the shell window; on Wayland/macOS focus the core window. Check the Activity log for an SDL3 backend error. |

## Audio

| Symptom | Fix |
| --- | --- |
| No sound | Backend not Null; Guest DSP on; output device works. |
| Crackling | Lower scale; close background work; try another backend. |
| Empty WAV | Guest produced no audio or DSP is off. |

## Media

| Symptom | Fix |
| --- | --- |
| `.zar` refused | Corrupt archive, a directory table past the file end, or a name XDVDFS cannot store; check Activity. |
| Disc or XBE reports a size larger than the file | Corrupt image metadata; XGrid rejects the entry before allocating the declared size. Replace or rebuild the image. |
| `.cci` refused | Open the first part of a split set. |
| Full Redump shows the video partition | The game partition was not detected; check the image. |
| `.xbe` won't launch | Wrap it in ISO/CHD/CCI/ZAR. |
| Game not listed | Check extension, folder and the 4,096-entry cap. |

## Save states

| Symptom | Fix |
| --- | --- |
| "Needs the core control channel." | Use a matching core build and check Activity for the channel error. |
| Save fails | Check HDD permissions and free space. |
| Load frozen | Check Activity; power-cycle and try another slot. |
| Resume did not run | Start from Power, not the Library; check Activity. |
| Input replay does not match | Load the save state that was current when recording started. |
| Input file rejected | The `.xgin` is damaged or from a newer format; check Activity. |

## Chihiro

See [Chihiro](Chihiro) for firmware and conversion errors, and
[Chihiro controls](Chihiro-Controls) for input, guns and cards.

## Reset

Close XGrid, back up and rename `<data>/settings.json`, restart. Do not delete the
HDD image; it holds the dashboard and save states.

## Report a bug

Include the version, platform, renderer, hosting mode, Activity lines and the
matching log excerpt. Use the
[issue tracker](https://github.com/purelogiccode/XGrid/issues). For
vulnerabilities, follow
[SECURITY.md](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

Full page: [Troubleshooting](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/troubleshooting.md).
