# Troubleshooting

Start with the **Activity** page. It records the launch plan, renderer, RAM size,
disc, audio backend and every failure the shell sees. Use the rolling log for the
full exception and stack trace.

## First checks

1. Is the console powered on and the status bar showing **Running**?
2. Is a BIOS image configured and found on disk?
3. Are the MCPX, EEPROM and HDD images present?
4. Is the core executable present under `core/xgrid/` (or at the configured path)?
5. On Linux/macOS, is the core's own window visible?
6. What is the first error in **Activity**, not the last?

Use **File → Open Config Folder** to reach `settings.json` and the generated
`xemu.toml`. `xemu/xgrid.log` has the core's own log.

The shell's rolling log lives under `%LOCALAPPDATA%\XGrid\logs` on Windows (the
per-user local application-data folder elsewhere). See
[Logs and diagnostics](../guides/diagnostics.md).

## Power-on failures

| Message | Cause | Fix |
| --- | --- | --- |
| “Choose a BIOS image first.” | No BIOS path, or the file is missing. | Set **Settings → System → BIOS image**. |
| “The MCPX boot ROM path is not set.” or the EEPROM/hard-disk equivalent | A required firmware or storage image was not chosen and is not beside the core. | Set the missing path in **Settings → System**; the launch is refused and Settings opens. |
| “The hard-disk image could not be opened. Close any other emulator or program using it and try again.” | Another emulator or process holds the hard-disk image open, or it is locked/read-only. | Close the other program and power on again; check the image's host permissions and read-only attribute. |
| "The emulator binary was not found." | The packaged core is missing and no path is set. | Set **Core** to Primary or **Explicit core binary path**, set `XGRID_CORE`, or build `core/dist`. |
| "The HLE (High Level Emulation Core) binary (XGridCore2) was not found." | HLE is selected but no Core2 build was found. | Build Core2, set `XGRID_CORE2`, or select another core in **Settings > Emulator**. |
| "The configured core binary was not found." | The explicit core path is empty or missing. | Choose an existing binary under **Settings > Emulator > Explicit core binary path**. |
| “Power-on failed: …” | Validation or process-start error. | Read the full message and the Activity log. |
| The core opens its own window | The core always owns a top-level game window. | Use the game window; headless runs use the shared-memory sink instead. |
| Save-state entries disabled | The core control channel did not start (older core or blocked loopback port). | Use a matching core build; check Activity for the control-channel error. |
| A core crash closes the whole app | The core runs in its own process. | A shell crash can still close the game; a core crash is isolated. |
| The first-run wizard keeps returning | The data folder is not writable, or settings were not saved. | Check folder permissions and the Activity log. |

## Repeated core exits

XGrid writes `xemu/xgrid-crash.json` before a launch and clears it on a clean
stop. If the shell or core does not stop cleanly, the next start counts one
crash. After two consecutive crashes, XGrid offers two choices:

- **Start in safe mode** uses the OpenGL renderer and null audio, so a graphics
  or audio driver cannot prevent the console from starting.
- **Start normally** clears the crash marker and uses the configured renderer
  and audio backend.

A clean stop resets the count. The same dialog appears if the marker cannot be
read, so a damaged state file never blocks the console.

When the native core dies unexpectedly it writes its own report first, because
only the crashing process can describe its exit:

- **Windows** writes `xemu/dumps/xgrid-crash-<time>-<pid>.dmp` (a minidump),
  the matching `.txt` summary with the exception code and address, and a
  `.json` event (`type: 3`, `level: 2`, `code: 8`) for tools and the shell.
- **Linux and macOS** write `xemu/dumps/xgrid-crash-<time>-<pid>.txt` with a
  backtrace, then re-raise the signal so the host's core-dump policy still
  applies.

The shell names the folder and logs the newest report after a fault or on the
next start. A faulted-session bug report includes the newest report's exception
code, address, summary and native backtrace text, but never the minidump or
other binary dump contents. The dump stays local; attach it manually only after
checking that it does not contain guest memory you want to keep private.
`pwsh -File scripts/crash-report-check.ps1` proves the path works on a build.

## Insignia and networking problems

| Symptom | Cause | Action |
| --- | --- | --- |
| Xbox Live game says it cannot connect | The Insignia profile is off, the dashboard DNS is manual, or the title/service is unavailable. | Select **Settings → Network → Network profile: Xbox Live (Insignia)**, press **Test Insignia connection**, use dashboard DNS **Automatic** and check the Insignia supported-games list. |
| Test reports DNS unreachable | Resolver address or internet path is wrong, or the ISP hijacks DNS. | Check the primary/secondary IPv4 values; if Insignia Setup Assistant reports DNS hijacking, use the local `insigniaDNS` resolver as the primary. |
| Test reports TCP failure after DNS works | Firewall or network blocks the resolved address. | Allow ports 80, 443 and 3074 or try another network. |
| Warning says System Link is active | System Link and Insignia are mutually exclusive per launch. | Stop the game, leave the System Link room and launch the title normally with the Insignia profile. |
| Dashboard asks for a subscription code | Insignia signup uses an emailed code. | Open the Insignia account page from **Settings → Network** and follow the account flow. |
| Invalid resolver message | DNS fields must be IPv4 literals. | Use `46.101.64.175` and a public fallback such as `8.8.8.8` or `1.1.1.1`. |

## Comfort and integration problems

| Symptom | Cause | Action |
| --- | --- | --- |
| The game pauses when I switch windows | **Pause when unfocused** or **Pause when minimized** is enabled under **Settings → System → Session**. | Turn the option off or resume from the shell, game window or tray. |
| XGrid disappeared when I clicked close | **Close to tray** is enabled with the tray icon. | Restore from the tray icon (**Show XGrid**) or disable the tray options under **Settings → Integrations**. |
| A shortcut does nothing or triggers the wrong action | The shortcut map was changed or the game window has focus. | Check **Settings → Shortcuts**, resolve any highlighted conflict and reset the row. The game window forwards F6, F7, F9, P and F10 to the shell; F8, F11, Space, Alt+Enter and Esc stay core-side. |
| Discord shows no XGrid activity | Discord Rich Presence is off, `XGRID_DISCORD_CLIENT_ID` is missing or not numeric, Discord is not running, or the local IPC endpoint is unavailable. | Enable **Settings → Integrations → Enable Discord Rich Presence**, start Discord, and set `XGRID_DISCORD_CLIENT_ID` to the numeric Discord application id. |
| **Create Steam shortcut** refuses | Steam is running, or its `shortcuts.vdf` folder was not found or is unreadable. | Close Steam, or use the copy-ready launch command shown in the fallback dialog with Steam's **Add a Non-Steam Game** setup. A backup is kept as `shortcuts.vdf.bak`. |
| Shell text is too small or the light theme is hard to read | Theme and UI scale are under **Settings → Appearance**. | Choose Dark, Light or System, pick 75%-150% UI scale and save; the console picture is unchanged. |

## Display problems

| Symptom | Likely cause | Action |
| --- | --- | --- |
| Black display | Renderer, core start or AV-pack setting. | Wait a few seconds, check Activity, try OpenGL and a scale of 1, and set **AV pack** to **HDTV**. |
| White game view that recovers after Stop and Start | The core was slow to create or attach its display; the shell now keeps polling without freezing. | Wait a few seconds. If the picture stays white, stop the console and start the game again. The separate core process isolates a stalled core. |
| Black display only in a game | The title may not render yet, or it may not support the selected AV pack. | Try a known-good title, check the core log, and set **AV pack** to **HDTV**. |
| Frozen picture | Core stopped or UI stalled. | Check status; stop and power on again. |
| No filters | The filter is not compiled in, or the core is not running. | Check the renderer manifest and the Activity log. |
| Vulkan missing | The core build has no Vulkan. | Use OpenGL; the Settings hint explains why. |
| Shader preset falls back to the built-in filter | The renderer is not Vulkan, librashader is missing, the preset path was not found or the preset failed to build. | Keep the renderer on Vulkan, place `librashader.dll`/`.so`/`.dylib` beside the core (`XGridCore.exe` or `XGridCore2.exe`), choose it in **Settings → Graphics → Shader runtime** or set `XGRID_LIBRASHADER`, and check the preset path/name and the Activity log. |

| Colored or stale band at the bottom after a resize | The window or presentation target kept a copied edge, or the display shader stretched the last surface row beyond the guest picture. | Update the core; resizes now avoid copied client bits, reconcile the target size, reset the clear state and render out-of-range rows as black. |
| Low frame rate | High internal resolution, heavy title, CPU/GPU load. | Set scale to 1, try OpenGL, close background work. Set a 60 fps limit with **Skip missed frames** to keep presentation even. |
| Headless run publishes no frames | The binary is not the XGrid core, or the renderer cannot render. | Point `--core` at the XGrid build; try `--renderer OPENGL`. |

## Input problems

| Symptom | Cause | Action |
| --- | --- | --- |
| Keyboard does nothing | Window not focused, console off, or typing in a text field. | Click the display, power on, leave text fields. |
| Controller not detected | Driver or host backend issue. | Connect it, check the Activity log, and verify the OS sees it (Windows Game Controllers for Xbox pads or DirectInput/HID game controller properties for PlayStation pads, or the host SDL3 list). |
| Wrong button | Binding mismatch. | Remap in **Settings → Input**. |
| Sticks drift | Dead zone too low. | Raise the radial dead zone. |
| Player 2–4 does nothing | No controller slot assigned to that port. | Assign a slot in **Settings → Input → Players**. |
| No input on Linux or macOS | SDL3 could not load or the pad is unassigned. | Check the Activity log for a pad backend error and assign the controller slot under **Settings → Input → Players**. Keyboard mappings need the shell window focused. |
| No input on Windows | SDL3 and the XInput fallback both failed or the pad is unassigned. | Check the Activity log for a pad backend error and assign the controller slot under **Settings → Input → Players**. Keyboard mappings need the shell window focused. |
| Space does not fast-forward | A text field has focus, the game is paused, or the game window is not focused. Fast-forward is also bounded by host CPU: a title that already saturates CPU emulation cannot reach the requested multiplier. | Focus the game window and resume the game; the core handles Space there. |

## Audio problems

| Symptom | Cause | Action |
| --- | --- | --- |
| No sound | Backend **Null**, DSP off, or host device issue. | Select Auto/DirectSound, turn **Guest DSP** on. |
| Crackling | Host CPU load or backend issue. | Lower scale, close background work, try another backend. |
| WAV empty | No guest audio yet or DSP not running. | Check Activity and the core log; confirm DSP on. |
| Device disappeared | DirectSound device unplugged. | Refresh the device list or use **System default**. |
| Custom soundtrack not listed in a game | No valid `ST.DB`/WMA files on `E:`, or the import skipped the songs. | Use **Hard drive > Import music...**, check the toast or Activity log, and install ffmpeg for non-WMA files. |

## Media problems

| Symptom | Cause | Action |
| --- | --- | --- |
| `.zar` refused | The archive is corrupt, a directory table extends past the file, or it stores a file name XDVDFS cannot represent. | Check Activity for the entry; rebuild the archive. |
| Disc or XBE reports a size larger than the file | Corrupt image metadata, such as a FATX/XDVDFS entry or XBE section total that cannot fit in the container. | Replace or rebuild the image; XGrid rejects it before allocating the declared size. |
| `.cci` refused | A later part of a split set was opened. | Open the first part (`game.1.cci`). |
| Full Redump ISO shows the video partition | The game partition was not detected. | Check that the image is complete and not truncated. |
| CHD will not boot | Corrupt or unsupported CHD. | Verify with another tool; try the ISO. |
| `.xbe` will not launch | A loose XBE is not a disc. | If it is `default.xbe`, use its game folder; otherwise wrap it in ISO/CHD/CCI/ZAR. |
| Folder game refused | Missing root `default.xbe`, an unrepresentable/overlong name, a duplicate case-insensitive name, or a file over 4 GiB. | Check Activity for the `xgridfolder` error and fix the folder. |
| Game not in Library | Unsupported extension, missing folder, or cap reached. | Check the extension, folder and 4,096-entry cap. |
| Disc not inserted | No default disc and no selected game. | Select a game or set **Default disc image**. |

## Save-state problems

| Symptom | Cause | Action |
| --- | --- | --- |
| “Save states need the core control channel.” | The separate core did not open its loopback channel. | Use a matching core build and check Activity for the channel error. |
| Save fails | HDD image not writable or full. | Check permissions and free space. |
| Load leaves the guest frozen | The core resumed after a failed load; the state may not match. | Check Activity; power-cycle and try another slot. |
| Automatic resume did not happen | Snapshot missing, unreadable, or the game was launched from the Library. | Start from Power On / Off (`F5`); check Activity. |
| Chihiro load rejected | A different netboot image or cabinet link is active. | Use the same `.bin`; disable the link. |
| Input replay does not match the recording | The save state was not the one current at record start. | Load the matching state, then start the replay; version 2 playback refuses a mismatched state hash. |
| "written by another core build" or a title mismatch | The `.xgin` version 2 recording is bound to a different core build, title or state. | Use the matching core build/title and the bound save state shown in TAS studio. |
| "Not an input recording this build can read." | Damaged, truncated or newer `.xgin` file. | Use a file written by this build; check Activity. |
| TAS studio cannot replay a segment | A segment exported from a frame after zero has no bound save state. | Export from frame zero to keep the bound state, or record a state at the segment start. |

## Chihiro problems

See [Sega Chihiro](../guides/chihiro.md#troubleshooting) for firmware file
errors, SEGABOOT hangs, Error 05/14, linked cabinets and audio. For controls and
gun pointers, see [Chihiro controls](../guides/chihiro-controls.md).

## Network-play problems

| Symptom | Cause | Action |
| --- | --- | --- |
| "Select a game in the Library first." | The Netplay command needs a selected title. | Select the game, then open **Emulation > Network Play...**. |
| "That room is for ..." | The consoles selected different games. | Use the same title; the content id is the XBE title id or the file name. |
| "Waiting for other consoles" | No other console has joined, or the lobby address is wrong. | Share the code and check **Lobby address** in the dialog. |
| "Consoles joined, waiting for game traffic" | A console is connected but the game has not used the network. | Open the title's System Link/LAN screen. |
| "Room status is unavailable" | The lobby signaling socket failed; direct or relayed traffic can still work. | Check the lobby address and `/healthz`; start the game if the room was created. |
| The console never gets an address | The Xbox dashboard has a manual IP from an earlier setup. | Set the dashboard network to **Automatic**, then reboot the game; the bridge should log `guest 10.77.0.10x configured`. |
| Direct never connects | NAT or firewall blocks the punched path. | Leave **Transport** on **Auto** or choose **Relay only**. |
| "Too many requests" | The lobby rate-limits room creation. | Wait a minute and retry. |
| The room disappears when the game stops | Expected: stopping ends the room. | Host a new room for the next session. |

## Performance problems

- Set **Internal resolution scale** to 1.
- Use **OpenGL**.
- Leave **Vertical sync** off.
- Close other GPU/CPU-heavy applications.
- Use an ISO instead of a heavily compressed image for the first test.
- On a laptop, ensure the discrete GPU is used.
- Keep the HDD image on local storage.

## Reset to defaults

1. Close XGrid.
2. Back up `<data>/settings.json`.
3. Rename or delete `settings.json`.
4. Start XGrid and configure firmware again.

Do not delete your HDD image; it contains the dashboard, saves and save states.

## Reporting a bug

Include:

- XGrid version and platform;
- renderer and core build;
- the Activity log lines and the matching `xgrid-YYYYMMDD.log` file around the
  failure;
- the image format (ISO/CHD/CCI/ZAR);
- whether the same title works in upstream xemu 0.8.139.

Use the [issue tracker](https://github.com/purelogiccode/XGrid/issues) for
emulation and UI bugs. Report vulnerabilities privately through
[GitHub Security Advisories](https://github.com/purelogiccode/XGrid/security/advisories)
or [`SECURITY.md`](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).
