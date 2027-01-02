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
The core also writes `<data>/xemu/xgrid.log`.

## Power-on

| Message | Fix |
| --- | --- |
| "Choose a BIOS image first." | Set **Settings → System → BIOS image**. |
| "The MCPX boot ROM path is not set." or the EEPROM/hard-disk equivalent | Set the missing path in **Settings → System**; the launch is refused and Settings opens. |
| "The hard-disk image could not be opened. Close any other emulator or program using it and try again." | Close the other emulator or program holding the image, then power on again. |
| "The emulator binary was not found." | Set **Core** to **LLE (Low Level Emulation Core)** or **Explicit core binary path**, set `XGRID_CORE`, or build `core/dist`. |
| "The HLE (High Level Emulation Core) binary (XGridCore2) was not found." | Build Core2, set `XGRID_CORE2`, or select another core in **Settings > Emulator**. |
| "The configured core binary was not found." | Choose an existing binary under **Settings > Emulator > Explicit core binary path**. |
| The core opens its own window | The core always owns a top-level game window. |
| Save-state entries disabled | The core control channel did not start; use a matching core build and check Activity. |
| A core crash closes the whole app | The core runs in its own process; a core crash is isolated. |

## Repeated core exits

`xemu/xgrid-crash.json` is written before a launch and cleared on a clean stop.
After two consecutive unexpected exits, the next start offers **Start in safe
mode** (OpenGL renderer and null audio) or **Start normally** to clear the
marker. A clean stop resets the count.

The core writes its own report before it dies: a minidump and summary under
`xemu/dumps/` on Windows, a backtrace summary there on Linux and macOS. The
shell logs the newest report after a fault or on the next start. A faulted bug
report includes the report's summary and backtrace text but never the binary
dump; the dump stays local.

## Insignia and networking

| Symptom | Fix |
| --- | --- |
| Xbox Live game cannot connect | Select **Xbox Live (Insignia)** under **Settings → Network**, run the connectivity test, set dashboard DNS to Automatic and check the Insignia supported-games list. |
| DNS test unreachable | Check primary/secondary IPv4 values and ISP DNS hijacking; use local `insigniaDNS` as primary if reported. |
| TCP test fails after DNS works | Allow ports 80/443/3074 or try another network. |
| System Link warning | System Link rooms ignore the Insignia profile; stop the game and launch normally with Insignia. |
| Dashboard asks for a subscription code | Use the Insignia account page from Settings → Network. |

## Comfort and integrations

| Symptom | Fix |
| --- | --- |
| Game pauses when switching windows | Turn off **Pause when unfocused** or **Pause when minimized** under **Settings → System → Session**, or resume. |
| XGrid disappeared on close | **Close to tray** is enabled; use **Show XGrid** in the tray or **Quit** to exit and stop the console. |
| Shortcut does nothing or conflicts | Check **Settings → Shortcuts**; duplicate keys are refused. Game-window forwarding covers F6, F7, F9, P and F10. |
| Discord Rich Presence missing | Enable it under **Settings → Integrations**; start Discord; set `XGRID_DISCORD_CLIENT_ID` to the numeric Discord application id. |
| Steam shortcut refused | Close Steam or use the manual launch command from the fallback dialog; `shortcuts.vdf.bak` keeps the previous file. |
| Theme or UI scale wrong | Change Dark/Light/System theme or 75%-150% UI scale under **Settings → Appearance** and save. |

## Display

| Symptom | Fix |
| --- | --- |
| Black display | Wait for the core; check Activity; try OpenGL and scale 1; set **AV pack** to **HDTV**. |
| Colored/stale bottom band after resize | Update the core; resizes avoid copied client bits, reconcile the target size, clear the full target, clamp edge sampling and render out-of-range rows as black. |
| No filters | Relaunch the core; live changes use the control channel. |
| Shader preset falls back to the built-in filter | Use the Vulkan renderer, place the librashader runtime beside the selected core (`XGridCore` or `XGridCore2`), choose it in **Settings → Graphics → Shader runtime** or set `XGRID_LIBRASHADER`, and check the `.slangp` path and Activity log. |
| Low FPS | Scale 1, OpenGL, close background work; try a 60 fps limit with **Skip missed frames**. |
| Vulkan missing | Build has no Vulkan; use OpenGL. |
| Headless no frames | Use the XGrid core; try `--renderer OPENGL`. |

## Input

| Symptom | Fix |
| --- | --- |
| Keyboard ignored | Focus the window; leave text fields; power on. |
| Controller not found | Connect it; check the Activity log and the OS device list (Xbox pads in Game Controllers, PlayStation pads in DirectInput/HID game controller properties, or the host SDL3 list). |
| Wrong button | Remap in Settings → Input. |
| Drift | Raise the dead zone. |
| Player 2-4 does nothing | Assign a controller slot to that port. |
| No input on Linux/macOS | Check the Activity log for an SDL3 backend error and assign the pad slot under **Settings > Input > Players**. Keyboard mappings need the shell window focused; assigned gamepads keep publishing while the game window has focus. |
| No input on Windows | Check the Activity log for an SDL3 or XInput backend error and assign the pad slot under **Settings > Input > Players**. Keyboard mappings need the shell window focused; assigned gamepads keep publishing while the game window has focus. |

## Audio

| Symptom | Fix |
| --- | --- |
| No sound | Backend not Null; Guest DSP on; output device works. |
| Crackling | Lower scale; close background work; try another backend. |
| Empty WAV | Guest produced no audio or DSP is off. |
| Custom soundtrack not listed in a game | Import it with **Hard drive > Import music...**; non-WMA files need ffmpeg. Check the toast or Activity log. |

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
| Replay refused | The version 2 recording was written by another core build, belongs to another title, or the loaded state's RAM hash does not match. | Use the matching core, title and bound save state; TAS studio loads it automatically. |

## Chihiro

See [Chihiro](Chihiro) for firmware and conversion errors, and
[Chihiro controls](Chihiro-Controls) for input, guns and cards.

## Reset

Close XGrid, back up and rename `<data>/settings.json`, restart. Do not delete the
HDD image; it holds the dashboard and save states.

## Report a bug

Include the version, platform, renderer, core build, Activity lines and the
matching log excerpt. Use the
[issue tracker](https://github.com/purelogiccode/XGrid/issues). For
vulnerabilities, follow
[SECURITY.md](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

Full page: [Troubleshooting](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/troubleshooting.md).
