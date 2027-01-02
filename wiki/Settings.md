# Settings

The Settings page is a draft editor. Change values, then click **Save settings**
(or **Ctrl+S** while the page is open). Emulator settings apply on the next
power-on; session stop/close choices apply immediately. The FPS, diagnostics and
stats overlay toggles apply immediately, and presentation filters, colour,
geometry, crop, FXAA, downsampling, host anisotropy, shader preset/parameters,
frame-rate limit and frame-skip choice apply live through the core control
channel when the running core supports the command.

## System

**Firmware**

- **BIOS image** — required. Retail Xbox BIOS/flash ROM (256 KB or 512 KB).
- **MCPX boot ROM** — 512-byte `mcpx_1.0.bin`. Empty looks beside the core.
- **EEPROM image** — 256-byte `eeprom.bin`. Empty looks beside the core.

**Storage**

- **Hard-disk image** - raw or qcow2. Boots the dashboard with no disc and holds
  save states. The same image is opened offline by the [Hard drive](Hard-Drive)
  page for browsing and FATX edits.
- **Default disc image** - inserted when no game is selected.
- **Disc read-ahead** - background prefetch for compressed disc images. On the
  primary core, decoded blocks for CHD, CCI and ZArchive: 0 disables it, 1-4
  chooses the block count (default 2). On Core2, xbased's adaptive disc cache
  reads ahead up to 8, 16, 24 or 32 MiB for levels 1-4 (default 2 = 16 MiB);
  0 disables read-ahead while keeping reads cached, and Core2's ZArchive
  decoder uses the same level for its shared decoded-block cache. Core2 shows
  the setting when its manifest lists `media-readahead`.

**Console profile**

- **Region** - Auto reads the game's XBE certificate (North America, then
  Europe, then Japan); with no readable certificate the EEPROM keeps its current
  region. The other choices force a region.
- **Language** - Auto follows the XGrid UI language; the explicit choices map to
  the EEPROM language IDs.
- **Video standard** - Auto follows the region (NTSC-M, NTSC-J or PAL-I); with
  no resolved region it keeps the current value. PAL-M is explicit for Brazil.
- **Video flags** - Aspect (normal, widescreen or letterbox), 480p, 720p, 1080i
  and PAL-60. Auto (keep EEPROM) preserves the existing flag; On sets it and Off
  clears it.
- **Audio flags** - Output mode (stereo, mono or Dolby Surround), Dolby Digital
  (AC-3) and DTS. Auto (keep EEPROM) preserves the existing value.
- **DVD region** - Auto keeps the EEPROM value; Free or regions 1-8 override the
  DVD playback kit zone.
- The core patches the selected `eeprom.bin` in place and preserves its serial,
  MAC, HDD key and online key. The AV pack remains under Graphics.
- Core2 support: Core2 applies the same console profile to each launch through
  its own `eeprom.bin` under its data folder. Auto region/video standard keeps
  xbased's per-disc behavior and Auto flags keep the stored bits; Core2
  advertises `console-profile` when the mapping is available.

**Sega Chihiro**

- **Enable Chihiro** - boot the arcade machine. A `.bin` netboot image also
  selects it for that launch.
- **Chihiro firmware folder** — the five required firmware files. Empty uses the
  folder beside the Xbox BIOS.
- Chihiro runs use 128 MB and no Xbox HDD. See [Chihiro](Chihiro) and
  [Chihiro controls](Chihiro-Controls).

Saving the Settings page returns to the running game; with no game running it
returns to the Library.

**Session**

- **Power on when XGrid starts**.
- **Keep XGrid open after power off** — stays on the game library.
- **Save state before power off** - writes the automatic session snapshot. It
  rotates between `xgrid-session` and `xgrid-session-backup` so an interrupted
  save keeps the previous state. Works through the core control channel.
- **Resume the saved session** - restores the current generation from Power
  On / Off and deletes both generations after a successful resume; launching a
  game from the Library starts fresh.
- **Autosave when paused** - writes the automatic session snapshot when the
  console pauses.
- **Autosave interval** - writes the automatic session snapshot every 1 to 120
  minutes while the console runs; **Off** disables the timer.
- **Pause when minimized** - pause a running console when the shell or the game
  window is minimized; resume manually on return.
- **Pause when unfocused** - pause a running console when neither the shell nor
  the game window has focus, after a short grace period for the window hand-off.
- **Prevent display sleep** - keep the host display and computer awake while a
  console session runs. On by default; off lets the operating system sleep as
  usual.

Network play is configured in **Emulation > Network Play...** under **Lobby**
(lobby address and display name; the UDP transport choice applies to Xbox
titles). A Chihiro `.bin` uses the same dialog for the two-cabinet online link.
See [Network play](Network-Play).

**Emulator**

- **Core** - LLE (Low Level Emulation Core), HLE (High Level Emulation Core) or Explicit
  core binary. The diagnostic line below the selector shows the resolved binary
  and manifest version/build, or names a missing file.
- **Explicit core binary path** - used when the core selection is Explicit core
  binary.
- **Guest memory** - 64 MB retail, 128 MB debug kit, 256 MB experimental.
- **Skip startup animation** - skips the full Xbox boot animation sequence.
- **Hard FPU emulation** - hardware-accelerated floating-point emulation (on by
  default; applies on the next power-on).
- **CPU clock** - Off (uncapped host speed), Stock Xbox (733 MHz) or 1.4 GHz
  (modded). Caps guest instruction issue to the selected console CPU clock;
  guest timers, the TSC and the reported CPU frequency stay unchanged. Applies
  on the next launch. Core2 supports it when its manifest lists `cpu-clock`.
- **Cache shaders to disk** - caches compiled shaders so later launches stutter
  less (on by default). Core2 maps this to its shader prebuild setting; the
  shell's cache size, Clear cache and per-title cache actions cover both cores'
  cache folders.
- **Core process** - the core always runs in its own process. It can start a new
  machine every time, isolates a crash, and reaches pause/step, speed, save
  states, disc changes, screenshots, video/input recording and guest memory
  through the local control channel.
- **HLE capability gating** - with the HLE (High Level Emulation Core) selected, a
  notice appears at the top of System and controls for features Core2 does not
  list are hidden. Core2 supports memory cards (`memory-units`, passed as
  `--mu PLAYER:SLOT:PATH`; the card page stays disabled for a manifest without
  it)
  provide are hidden: xemu firmware and HDD files, save-state session switches,
  audio DSP switches, Chihiro, developer/gdbstub and LAN adapter (pcap)
  controls. Core2 supports **CPU clock** when its manifest lists `cpu-clock`,
  **Disc read-ahead** when it lists `media-readahead`, HDR output, format,
  paper/peak white and tone-map
  when its manifest lists `hdr`, the
  console profile when its manifest lists `console-profile`,
  **Preferred Vulkan GPU** when it lists `vulkan-device`, **Shader runtime**
  when it lists `shader-runtime`, NAT port forwarding when it lists
  `network-port-forward`, advanced **Presentation mode** choices when it lists
  `present-mode-advanced`, **Exclusive fullscreen** when it lists
  `exclusive-fullscreen` (and live updates when it lists
  `exclusive-fullscreen-live`), System Link rooms when it lists
  `network-system-link`, and video recording
  (MJPEG AVI with 48 kHz stereo PCM audio) when it lists `recording`.
  Core2 draws the diagnostics/stats overlays and honours overlay style when its
  manifest lists those features, and provides input recording, TAS studio and
  `FRAME HASH` when it lists `input-recording`, `tas` and `frame-hash`. Option
  lists follow the Core2 manifest (Auto/Vulkan renderer,
  SDL/Auto/Null/WAV capture audio, 64/128 MB RAM, the supported
  Core2 presentation filters, Auto/VSync presentation and Default/Insignia
  network profiles). Unsupported draft values are repaired when Core2 is
  selected; the Communicator slot list keeps only **Not attached** and
  **Player 1 - Slot A**, and the hidden gdbstub switches are turned off. Launch
  planning drops primary-only saved settings for Core2 without removing them
  from the primary configuration: memory-card images (when the manifest lacks
  `memory-units`) and a Communicator outside
  Player 1 Slot A are omitted for that launch, HDR (unless the manifest lists
  `hdr`) and the gdbstub are disabled, 256 MB RAM becomes 128 MB, unsupported
  audio backends fall back to **Auto**, and manifest-gated launch options (`hdr`,
  `memory-units`, `cpu-clock`, `media-readahead`, `audio-wav`,
  `audio-voice-workers`, `vulkan-device`, `controller-kinds`) are omitted when
  the manifest does not list them (disc read-ahead falls back to its default
  2). Per-title tuning uses the same gating. Running-core commands also
  follow the active manifest: recording, input recording/TAS, save states,
  guest memory, cheats and memory cards require their feature, and the Hard
  drive page switches to Core2's folder-backed HDD view. See
  [Architecture](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/configuration.md#core-capability-manifest).

## Graphics

- **Renderer** - OpenGL, Vulkan (if compiled),
  Null. Only what the core reports is offered.
- **Preferred Vulkan GPU** - exact Vulkan physical device name from the core
  log; empty selects the first compatible GPU.
- **Internal resolution scale** - 1, 2, 3, 4, 5, 6 or 8.
- **Texture filtering** - Linear or Nearest.
- **Anisotropic filtering** - Off (guest request) or 2x, 4x, 8x, 16x.
- **Presentation FXAA** - on/off.
- **Downsampling** - Off, 1x, 2x or 4x.
- **Shader preset** - Vulkan only `.slangp` path or bundled name; empty uses the
  built-in filter. Needs the optional librashader runtime (beside the core or
  named in **Shader runtime**).
- **Shader preset parameters** - semicolon-separated `name=value` tuning for the
  active preset; empty restores the preset defaults.
- **Shader runtime** - optional librashader library path for Vulkan presets;
  empty searches beside the core and the platform library path. Core2 supports
  this when its manifest lists `shader-runtime`.
- **Window startup size** - the core game window's startup size (`640x480` by
  default).
- **Vertical sync**, **Presentation mode**, **HDR output**,
  **HDR format**, **Tone-map**, **Start fullscreen**,
  **Exclusive fullscreen**. Core2 supports HDR output/format/paper/peak/tone-map
  when its manifest lists `hdr`; otherwise the HDR controls are hidden. Core2
  applies presentation mode, Vertical sync and HDR changes to the running core
  live through `CONFIG SET` (advanced modes need `present-mode-advanced`), and
  aspect ratio and fit changes live through `DISPLAY ASPECT` when the manifest
  lists `present-aspect-fit`, and exclusive-fullscreen changes live through
  `WINDOW EXCLUSIVE` when it lists `exclusive-fullscreen-live`. The primary
  core also applies presentation mode, Vertical sync, aspect ratio, fit and
  exclusive-fullscreen preference changes live (HDR remains launch-only).
- **Frame-rate overlay** - the core draws the presented frame rate and average
  present frame time over its picture. Applies live.
- **Diagnostics Overlay** — the core draws the full diagnostics panel. Applies
  live; the counters are also on the Activity page.
- **Stats Overlay** — the core draws the 5DO-style performance panel at the top
  left: rolling p50/p95/p99/max present-frame times, dropped frames, cadence,
  stage timing and a frame-time graph. Applies live.
- **Speed badge** — the core draws a one-line badge over its picture:
  **Fast-forward x4** (or **x8** for control-channel multipliers) while active,
  and **Normal speed (1x)** briefly when returning to real time. It is not
  affected by the overlay toggles and never appears in screenshots or recordings.
- **Overlay corner**, **overlay scale**, **overlay detail**, **overlay opacity**,
  **overlay update interval** and **overlay margin** - place and shape the
  core-drawn panel. Detail Compact prints headline counters, Standard adds the
  frame-time graph and Full adds the frame-rate graph. The one-line frame-rate
  overlay stays compact unless Detail is Full. All apply live.
- **Frame-rate limit** - Auto is the default for new settings; it follows the
  active display refresh and re-resolves on display or fullscreen changes
  (unknown refresh falls back to 60 fps), or pick Unlimited or 30/60/90/120/144/240 fps. Unchanged frames are not re-presented, so an idle screen waits for a new guest frame or surface update; the counters-only headless benchmark keeps the continuous path. Presentation only;
  at normal speed the guest clock is unchanged, and fast-forward scales both the
  guest virtual clock and the limit. The core also draws the speed badge.
- **Skip missed frames** - on by default; drop late presentations when an effective limit is set.
- **Brightness**, **contrast**, **saturation** - -100 to 100%; 0 is neutral.
- **Gamma** - 50 to 300%; 100 is neutral.
- **Integer scaling** - whole-multiple picture scaling with black borders;
  overrides stretch fit.
- **Overscan** - -20% to 20%; positive crops every edge, negative adds a border.
- **Crop left/right** - 0 to 96 console pixels per side.
- **Crop top/bottom** - 0 to 72 console pixels per side.
- **Aspect ratio** - Auto, Native, 4:3, 16:9; applies live on both cores, with
  Core2 requiring `present-aspect-fit` in its manifest.
- **Fit mode** - Scale, Center, Stretch; applies live on both cores, with Core2
  requiring `present-aspect-fit` in its manifest.
- **AV pack** - HDTV, Composite, S-Video, SCART, VGA, RFU, None.
- **Presentation filter** - Nearest, Bilinear, Scanlines, CRT mask, Sharp bilinear, CRT curved, Bicubic, Lanczos, Scale2x, CRT slot mask, CRT shadow mask, CAS, FSR 1.0; applied by
  the core.
- **Video recording** - recording frame rate (1-120), video quality (1-100) and
  encoder preference (Automatic, Hardware, Software x264, NVENC, AMF, QSV,
  VideoToolbox or AV1). The core encodes the picture; Core2 records MJPEG AVI
  with 48 kHz stereo PCM audio and a single **MJPEG AVI (HLE)** encoder
  option. See [Video recording](Recording).

## Audio

- **Host audio backend** — Auto, DirectSound (Windows), Core Audio (macOS),
  native Linux/BSD backends, **Null (no output)** and **WAV capture**.
- **Output device** - DirectSound and WASAPI list host devices; PulseAudio,
  PipeWire, ALSA, OSS, sndio and JACK accept an optional device/server name.
  Changing the host audio backend resets the output device to the system
  default. Core2 accepts an optional SDL device name when its manifest lists
  `audio-device`; with `audio-reopen`, changing it while a title runs switches
  the stream live, including clearing it back to the system default.
- **Shared-mode latency** - WASAPI only: 10 ms or 20 ms use the Windows
  low-latency engine when supported; 50 ms keeps the stable default buffer.
- **Guest DSP**, **DSP JIT**, **HRTF**, **Volume limit** (applies live on both
  cores; Core2 requires `audio-volume`), **Voice workers**.
- **Xbox Live Communicator (headset)** - controller expansion slot, microphone
  and earpiece enable switches, and 0 to 200% microphone gain and earpiece
  volume. A slot holds either the headset or a memory card; applies on the next
  launch.

## Input

Keyboard and gamepad bindings for players 1-4. Click a key button and press a
key; **Esc** cancels. Configure stick dead zones, trigger threshold, Y inversion
and stick swap. **Reset input defaults** restores the shipped map.

**Input test** shows the live buttons, stick axes, trigger travel, rumble,
backend and active slot for one player. Choose a player and use **Test rumble**
to pulse the motors. The panel explains when the core window owns input instead
of opening the device twice.

Input recording and replay are commands in the **Emulation** menu rather than
settings. See [Input recording and replay](Input-Recording).

## Network

- **Network profile** - **Default (core NAT, no DNS override)**, **Xbox Live
  (Insignia)** or **LAN adapter (pcap)**. Insignia uses the core NAT with a
  guest DNS override. The LAN profile bridges the console NIC through a host
  pcap adapter (Npcap on Windows, libpcap on Unix) and needs its device name;
  on Core2 it appears as **LAN (UDP broadcast)** and uses xbased's UDP LAN
  backend without an adapter field.
- **Primary DNS resolver** - default `46.101.64.175` (Insignia resolver).
- **Secondary DNS resolver** - default `8.8.8.8` (public fallback for manual
  dashboard setup).
- **Open Insignia account page** - opens <https://insignia.live/connect/xbox>.
- **Test Insignia connection** - reports guest DHCP profile, a real DNS query
  for `as.xboxlive.com`, and TCP reachability to the resolved address on ports
  80, 443 or 3074.
- **NAT port forwarding** - semicolon-separated `host:guest:protocol` rules
  (for example `3074:3074:udp; 80:80:tcp`) forwarded through the core NAT by the
  Default and Insignia profiles. Core2 supports up to 32 rules when its manifest
  lists `network-port-forward`.

System Link and Insignia are mutually exclusive per launch; System Link rooms
ignore the Insignia profile and warn for Live-enabled titles. XGrid stores no
Xbox Live credentials. See [Insignia mode](Insignia).

## Shortcuts

The **Shortcuts** tab maps nine shell actions to one key each: power, pause,
step, quick save, quick load, screenshot, recording, fullscreen and the
fast-forward 4×/8×/normal cycle. Click a row, press the new key (Esc cancels)
and save. Duplicate
keys are refused with the conflicting action named; the refresh button resets
one row and **Reset all shortcuts** restores the defaults. See
[Keyboard shortcuts](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/shortcuts.md).

## Integrations

- **Tray icon** - optional **Show a tray icon** with Show, Pause/Resume, Power
  off and Quit. **Minimize to tray** and **Close to tray** hide the shell; use
  **Quit** in the tray menu to exit and stop the console.
- **Discord Rich Presence** - opt-in and off by default. Requires
  `XGRID_DISCORD_CLIENT_ID` set to the numeric Discord application id; publishes
  the running title, title ID, elapsed time and pause state to the local Discord
  client; no paths, settings or guest data are sent and no native dependency is
  added.
- **GameMode (Linux)** - opt-in and off by default. While a console session runs
  XGrid requests Feral GameMode through `libgamemode`; it is inactive without
  the GameMode library and daemon and is not shown on Windows or macOS.
- **Steam shortcuts** - **Create Steam shortcut** in the Library context menu
  backs up `shortcuts.vdf`, refuses while Steam is running, preserves existing
  shortcuts and offers a copy-ready manual launch command when it cannot write.

## Memory cards

Memory units are managed on the **Memory cards** page rather than in Settings.
See [Memory cards and save data](Memory-Cards).

## Titles

Per-title overrides for guest memory (64/128/256 experimental/inherit), renderer,
texture filtering, presentation filter, shader preset and shader preset
parameters. Keyed by title ID when readable, otherwise by image path. Unset
values inherit the global configuration. The shader preset row can explicitly
choose **Off** and the parameters row **Defaults** to override a global preset
with no preset or with the preset's default parameters.

The gear button opens **Per-title settings**, where the **Core** row can force
LLE (Low Level Emulation Core) or HLE (High Level Emulation Core) for the title or inherit the
global choice, and every graphics field and the console video flags (aspect,
480p, 720p, 1080i and PAL-60) can be inherited, overridden or reset
individually. The renderer list follows the core the title will launch with and
refreshes when Core changes. The same dialog opens from **Game settings...** in
the Library game menu; the **Core** submenu there saves the choice immediately.
A per-title video flag overrides the global console profile for that launch and
leaves the other flags inherited. The **Effective** tab explains the
configuration the core receives and can compare it with the global one. An
optional **Input profile** replaces the bindings, player assignment, dead zones,
trigger threshold, inversion and stick swap for that title. Curated best-core
suggestions appear as notes with **Use recommended core** to select that Core
value in the draft; the suggestion never overrides an explicit choice until you
apply it. An
override the selected core cannot honour falls back to inherit. When Core2
changes the running program in place (a dashboard launch or guest relaunch),
the shell applies the matching title's live-tunable input profile and
picture/pacing settings (including aspect ratio, fit, exclusive fullscreen,
presentation mode, Vertical sync and HDR when listed) and restores the global
ones on dashboard return; launch-only fields still need a direct launch. Editing a per-title override while that title runs applies its
live-tunable fields immediately, and saving global settings keeps the running
title's override in effect.

Per-title patches: **Apply patches** enables user-supplied JSON files from the
`patches` folder, matched by XBE title ID and optional certificate version. An
optional signed catalog in `patches/catalog/` adds verified patches and
recommended settings on the game information panel; enabling there merges the
recommended override and records undo state in `xemu/xgrid-patch-catalog.json`.
See [Per-title patches](Patches). Guest memory is reached through the core
control channel.

Community mods: the **Mods folder** button opens `<data>/mods/`, which holds
user-supplied `.ips`/`.JMP` patches and `mod.txt` + `files/` disc overlays
applied by the core in memory when a title boots. There are no bundled mods or
per-mod toggles yet. See [Community mods](Community-Mods). Console trainers
(`.etm`/`.xbtf`) are managed in **Memory and cheats** under
`trainers/<TITLEID>/`; see [Memory and cheats](Memory-Cheats). PNG/DDS
replacement texture packs and texture dumping are managed per title in **Game
info > Texture packs** under `texture-packs/<TITLEID>/`; see
[Texture packs](Texture-Packs).

## Library

**Folders** are scanned by the Library. See [Game library](Game-Library).

**Cover art** controls the local covers folder, the Chihiro covers folder, online
catalog, automatic downloads, catalog URL, fuzzy matching, annotation stripping
and the fuzzy threshold (0.70-0.95, default 0.85). An empty Chihiro folder
auto-detects `Sega Chiriro` or `Sega Chihiro` beside the local folder. Local
covers keep working offline. The cache lives in `<data>/covers-cache/`.

## Appearance

Choose the interface language: system default, German, English, Spanish, French,
Italian, Japanese, Korean, Brazilian Portuguese or Simplified Chinese. Saving
updates menus, labels and tooltips immediately; game titles and paths stay as
written. Newer untranslated labels fall back to English, and new languages are
added only with a reviewed, maintained catalog.

Choose **Dark**, **Light** or **System** for the theme (previews immediately and
persists on save), a **UI scale** from 75% to 150% for the main shell window
(effective after save), and Blue, Emerald, Aqua, Violet, Amber or Crimson for
the accent. Focus rings use the active accent and both palettes keep text above
the 4.5:1 contrast target.

**Couch layout** (also in **View › Couch layout**) switches the Library to large
cover cards with a short action menu; it is saved as `CouchLayout`. **Apply
handheld preset** fills the draft with fullscreen game starts, the 2x internal
resolution scale, a 1280x800 core window, the standard Xbox gamepad map and
stick defaults and the couch layout; save the page to keep it. Keyboard
bindings and unrelated firmware, audio, network and library settings are
preserved. See [Input](Input) for the controller map.

## Files

`settings.json` lives in the per-user data folder. The core configuration is
generated fresh for every launch as `xemu/xemu.toml`. A corrupt file is kept as
`settings.json.bak`; a file from a newer schema is kept as
`settings.json.newer` and is not loaded.

Full guide: [Settings](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/settings.md).
