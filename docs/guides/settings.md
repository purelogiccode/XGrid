# Settings

The Settings page is a draft editor: change values, then click **Save settings**
(or press `Ctrl+S` while the page is open). Emulator settings take effect on the
next power-on; session choices that act on power-off or window close apply
immediately.

Every control has a tooltip. Hover a button, path box, slider or tab header to
read what it does before changing it.

## System

### Firmware

| Setting | Meaning |
| --- | --- |
| **BIOS image** | Retail Xbox BIOS/flash ROM. Required to power on. 256 KB or 512 KB. |
| **MCPX boot ROM** | 512-byte `mcpx_1.0.bin`. Empty looks beside the core. |
| **EEPROM image** | 256-byte `eeprom.bin`. Empty looks beside the core. |

XGrid ships no firmware. Configure these from files you own. A missing required
file is reported when you try to power on: the launch is refused, the missing
file is named, and XGrid opens Settings instead of starting the core.

### Storage

| Setting | Meaning |
| --- | --- |
| **Hard-disk image** | Xbox HDD image, raw or qcow2. Boots the dashboard when no disc is inserted and stores save states. |
| **Default disc image** | Inserted when the console powers on without a selected game. ISO/XISO, CHD, CCI or ZAR. |
| **Disc read-ahead** | Background prefetch for compressed disc images. On the primary core, decoded blocks for CHD, CCI and ZArchive: 0 disables it; 1-4 chooses how many blocks to prefetch (default 2). On Core2, xbased's adaptive disc cache reads ahead up to 8, 16, 24 or 32 MiB for levels 1-4 (default 2 = 16 MiB); 0 disables read-ahead while keeping reads cached, and Core2's ZArchive decoder uses the same level for its shared decoded-block cache. Core2 shows the setting when its manifest lists `media-readahead`. |

### Console profile

| Setting | Meaning |
| --- | --- |
| **Region** | **Auto** reads the game's XBE certificate and prefers North America, then Europe, then Japan; with no readable disc certificate the EEPROM's existing region is kept. North America, Japan and Europe force a region. |
| **Language** | **Auto** follows the XGrid UI language. The explicit choices map to the nine EEPROM language IDs. |
| **Video standard** | **Auto** follows the region: NTSC-M for North America, NTSC-J for Japan and PAL-I for Europe. NTSC-M, NTSC-J, PAL-I and PAL-M are explicit choices. |
| **Video aspect** | **Auto (keep EEPROM)** preserves the game-facing aspect bits. **Normal (4:3)**, **Widescreen (16:9)** and **Letterbox** override them. |
| **480p / 720p / 1080i / PAL-60** | Game-facing EEPROM video flags. **Auto (keep EEPROM)** leaves each flag as it is; **On** sets it and **Off** clears it. PAL-60 is the 60 Hz output flag for a PAL console. |
| **Audio output** | **Auto (keep EEPROM)** preserves the audio mode; **Stereo**, **Mono** and **Dolby Surround** override it. |
| **Dolby Digital (AC-3) / DTS** | **Auto (keep EEPROM)** preserves each audio-capability flag; **On** and **Off** set or clear it. |
| **DVD region** | **Auto (keep EEPROM)** preserves the DVD playback kit zone; **Free** or regions 1-8 override it. |

The core applies this profile to the EEPROM file selected in System, updating
region, language, video standard, video flags, audio flags and DVD region in
place. To play six-channel surround, also turn on **5.1 surround (Dolby Digital)**
under **Audio**; the game usually needs the EEPROM's Dolby Digital (AC-3) flag
and Dolby Surround mode to mix all six speakers. It preserves the file's serial
number, MAC address, HDD key and online key. A EEPROM encrypted with an unknown
key version is left unchanged and the core logs that the profile was skipped.
The **Auto (keep EEPROM)** choices for the new fields touch only the selected
bits, so changing one video flag keeps the others in the file.

Core2 maps the same profile onto xbased core options. It applies the profile to
each launch, keeps its own `<data>/xemu/hdd/eeprom.bin` identity, and seeds a
new EEPROM with the explicit values; Auto region and video standard keep
xbased's per-disc and multi-region language behavior, while Auto video and audio
flags preserve the stored EEPROM bits. Core2 advertises the `console-profile`
feature in its manifest and the profile hint reflects that per-launch behavior.

The **AV pack** remains under **Graphics**; it is the SMC's reported cable, not
an EEPROM field. See [Configuration](../reference/configuration.md#eeprom-profile).

### Sega Chihiro

| Setting | Meaning |
| --- | --- |
| **Enable Chihiro** | Boot the Chihiro machine instead of the Xbox. A `.bin` netboot image also selects it for that launch. |
| **Chihiro firmware folder** | Folder with the Chihiro BIOS, media-board flash and EEPROM files. Empty uses the folder beside the Xbox BIOS. |
| **Cabinet** | Free play, region, DIMM size, media-board type and force feedback. |
| **Cabinet keys and gamepad** | Keyboard and mouse bindings, pad selection, stick dead zone, trigger threshold and the cabinet button map. |
| **Separate gun pointers** | Read each light gun or mouse independently. |
| **Card files** | Card image per reader; empty creates a blank card on first insert. |
| **Convert ISO / Convert GD-ROM** | Build a netboot `.bin` from a supported source. |
| **Linked cabinets** | Relay the Chihiro network board between instances. |

See [Sega Chihiro](chihiro.md) and [Chihiro controls](chihiro-controls.md).

Saving this page writes `settings.json` and applies the changes. If a game is
running, XGrid returns to the game view after a successful save; otherwise it
returns to the Library. **Return to game** in the save bar does the same without
saving.

### Session

| Setting | Meaning |
| --- | --- |
| **Power on when XGrid starts** | Boot the configured disc or dashboard as soon as the window opens. A first run still asks for firmware first; a command-line autostart wins. |
| **Keep XGrid open after power off** | Leave the shell on the game library after a normal shutdown. Turn off to close XGrid after power off. A faulted core stays open so the error is visible. |
| **Save state before power off** | Write the automatic session snapshot before Power off, Stop or window close. The snapshot rotates between two generations so an interrupted save keeps the previous state. Works through the core control channel. |
| **Resume the saved session** | Restore the current session generation when Power On / Off starts the dashboard. A successful resume deletes both generations so they are not restored twice. Launching a game from the Library starts it fresh. |
| **Autosave when paused** | Write the automatic session snapshot when the console pauses, so an unexpected exit does not lose the current play session. |
| **Autosave interval** | Write the automatic session snapshot every 1 to 120 minutes while the console runs. **Off** disables the timer. A pause save restarts the interval. |
| **Pause when minimized** | Pause a running console when the shell or the game window is minimized. Resume manually when you return. |
| **Pause when unfocused** | Pause a running console when neither the shell nor the game window has focus. A short grace period avoids pausing during the hand-off between the two windows. |
| **Prevent display sleep** | Keep the host display and computer awake while a console session runs. On by default; off lets the operating system sleep as usual. Uses a power request on Windows, an IOKit assertion on macOS and the screen-saver D-Bus service on Linux. |

> Network play has its own **Lobby and transport** section in
> **Emulation > Network Play...**. The lobby address, display name and
> direct/relay choice are saved there. A Chihiro `.bin` uses the same dialog for
> the two-cabinet online link. See [Network play](network-play.md).

### Emulator

| Setting | Meaning |
| --- | --- |
| **Core** | **LLE (Low Level Emulation Core)** (`xgrid`), **HLE (High Level Emulation Core)** (Core2, `xbased`) or **Explicit core binary**. The line below shows the resolved binary and manifest version/build, or a clear missing-file diagnostic. |
| **Explicit core binary path** | Used when **Core** is **Explicit core binary**. Empty or missing paths report an error before launch. |
| **Guest memory** | 64 MB (retail), 128 MB (debug kit) or 256 MB (experimental). A Chihiro launch is forced to 128 MB. |
| **Skip startup animation** | Skips the full Xbox boot animation sequence. |
| **Hard FPU emulation** | Uses hardware-accelerated floating-point emulation. On by default; applies on the next power-on. |
| **CPU clock** | Off (uncapped host speed), Stock Xbox (733 MHz) or 1.4 GHz (modded). Caps guest instruction issue to the selected console CPU clock using a fixed 1.45-cycles-per-instruction timing model; guest timers, the TSC and the reported CPU frequency stay unchanged. Applies on the next launch. Core2 supports it when its manifest lists `cpu-clock`. |
| **Cache shaders to disk** | Caches compiled shaders so later launches stutter less. On by default. Core2 maps this to its shader prebuild setting; the shell's cache size, Clear cache and per-title cache actions cover both cores' cache folders. |

> Presentation filters, overlays, colour, geometry, crop, FXAA, downsampling,
> host anisotropy, shader preset/parameters and pacing apply live through the
> control channel. The core runs as a separate process on every host, with its
> own game window.

When the **HLE (High Level Emulation Core)** is selected, a notice appears at the
top of the System tab and controls for features HLE does not provide are hidden
instead of being offered. This includes xemu BIOS/MCPX/EEPROM and HDD files,
save-state session switches, the audio DSP switches, Chihiro
settings, the developer/gdbstub tab, LAN adapter (pcap) network controls and
LLE-only display controls HLE does not list. HLE supports **CPU clock** when its manifest lists `cpu-clock`, **Disc read-ahead** when it lists `media-readahead`, **HDR output**
(format, paper/peak white and tone-map) when its manifest lists `hdr`,
**Preferred Vulkan GPU** when its manifest lists `vulkan-device`,
**Shader runtime** when it lists `shader-runtime`, NAT port forwarding when it
lists `network-port-forward`, advanced **Presentation mode** choices (Mailbox,
Immediate and VRR) when it lists `present-mode-advanced`, **Exclusive
fullscreen** when it lists `exclusive-fullscreen`, System Link rooms when it
lists `network-system-link`, and video recording
(MJPEG AVI with 48 kHz stereo PCM audio) when it lists `recording`. Core2 draws
the diagnostics and stats
overlays and honours the overlay style options when its manifest lists the
`overlay-diagnostics`, `overlay-stats`, `overlay-input` and `overlay-style`
features, input recording, TAS studio and `FRAME HASH` verification when it
lists `input-recording`, `tas` and `frame-hash`, and the full console profile
(region, video standard, video/audio flags and DVD region) when it lists
`console-profile`.
Option lists also follow the Core2
manifest: renderer (Auto/Vulkan), audio (SDL/Auto/Null/WAV capture), guest
memory (64/128 MB), supported presentation filters, Auto/VSync presentation and
the Default/Insignia network profiles. Unsupported draft values are repaired
when Core2 is selected so saving does not leave a launch that validation would
reject; the Communicator slot list offers only **Not attached** and **Player 1 -
Slot A**, and the hidden gdbstub switches are turned off. Launch planning also
drops saved settings Core2 cannot use without losing them for the primary
core: memory-card images are omitted when the manifest lacks `memory-units`
(the Memory cards page stays enabled when it lists the feature), a Communicator
outside Player 1 Slot A is omitted for that launch, HDR (unless the manifest
lists `hdr`) and the gdbstub are disabled, 256 MB guest memory is clamped to
128 MB, unsupported audio backends fall back to **Auto**, and manifest-gated
launch options (`hdr`, `memory-units`, `cpu-clock`, `media-readahead`,
`audio-wav`, `audio-voice-workers`, `vulkan-device`, `controller-kinds`) are
omitted when the manifest does not list them (disc read-ahead falls back to
its default 2). Per-title tuning applies the same Core2 gating, including when the Core
row is changed inside the dialog. Running-core commands also follow the active
manifest: recording, input recording/TAS, save states, guest memory, cheats and
memory cards are unavailable when the manifest omits their feature, and the
Hard drive page switches to Core2's folder-backed HDD view instead of the
primary image editor.

## Graphics

### Core rendering

| Setting | Options | Meaning |
| --- | --- | --- |
| **Renderer** | Auto, OpenGL, Vulkan (when compiled), Null | The core renderer. Auto uses Vulkan when the selected core reports it and otherwise OpenGL. Unsupported backends are not offered; a saved choice the build cannot start falls back to OpenGL. |
| **Preferred Vulkan GPU** | Exact GPU name, or empty | Vulkan only. Picks the matching physical device from the core log; empty selects the first compatible GPU. |
| **Internal resolution scale** | 1, 2, 3, 4, 5, 6, 8 | Renders the guest at a multiple of its native resolution. Higher values cost GPU time and memory. |
| **Texture filtering** | Linear, Nearest | Applied by the core to guest textures. |
| **Anisotropic filtering** | Off (guest request), 2x, 4x, 8x, 16x | Host override for mipmapped linear guest textures, capped by the GPU. |
| **Presentation FXAA** | on/off | Core edge anti-aliasing in the final presentation shader. |
| **Downsampling** | Off, 1x, 2x, 4x | Averages the internal frame down to the chosen multiple of the console resolution before scaling. Needs a higher internal scale. |
| **Shader preset** | Text | Vulkan only. Absolute or relative `.slangp` preset path, or a bundled name such as `crt/crt-lottes.slangp`. Empty uses the built-in presentation filter. Needs the optional librashader runtime. |
| **Shader preset parameters** | Text | Semicolon-separated `name=value` pairs for the selected preset's declared parameters, such as `shadowMask=1.5;maskstr=0.5`. Empty restores the preset defaults. |
| **Shader runtime** | Path, or empty | Optional librashader library path for Vulkan shader presets. Empty looks beside the core and then on the platform library path. Core2 supports this when its manifest lists `shader-runtime`. |
| **Window startup size** | Various; `640x480` is the default. Used when the core opens its game window. |
| **Vertical sync** | on/off | Waits for display refresh. Off is the low-latency default. Both cores apply the toggle to the running core live through presentation mode when **Presentation mode** is Auto. |
| **Presentation mode** | auto/vsync/mailbox/immediate/vrr | Vulkan only. Auto follows Vertical sync; Mailbox, Immediate and VRR are explicit modes (VRR is driver-paced with immediate presentation). Both cores apply a mode change to the running core live; Core2 supports all five when its manifest lists `present-mode-advanced` and falls back through the surface's available modes. |
| **HDR output** | on/off | Vulkan only; needs an HDR display and Windows HDR on. Paper/peak white control the mapping. Core2 supports it when its manifest lists `hdr` and applies changes to the running core live. |
| **HDR format** | hdr10/scrg | HDR10 is 10-bit BT.2020 PQ; scRGB is 16-bit linear with an 80-nit reference. |
| **Tone-map** | clip/soft | Clip cuts highlights at peak white; soft rolls them off smoothly below it. |
| **Frame-rate overlay** | on/off | The core draws the presented frame rate and average present frame time over its picture. Applies live. |
| **Diagnostics Overlay** | on/off | The core draws the full diagnostics panel over its picture. Applies live; Activity shows the same counters as text. |
| **Stats Overlay** | on/off | The core draws the 5DO-style performance panel at the top left: rolling p50/p95/p99/max frame times, dropped frames, cadence, stage timing and a frame-time graph. Applies live. |
| **Speed badge** | always core-drawn | The core shows `Fast-forward x4` (or `x8` for control-channel multipliers) while active and `Normal speed (1x)` briefly on return. Not affected by overlay toggles and never in screenshots or recordings. |
| **Frame-rate limit** | Auto, Unlimited, 30, 60, 90, 120, 144, 240 fps | Caps presented frames without changing the guest clock. Auto is the default for new settings; it follows the active display refresh and re-resolves on display or fullscreen changes (unknown refresh falls back to 60 fps). Unlimited presents new guest frames as fast as the host allows, waiting instead of re-presenting an unchanged screen; the counters-only headless benchmark keeps the continuous presentation path. 60 is a fixed real-time target. Fast-forward scales the chosen limit. |
| **Skip missed frames** | on/off; on by default | Drops late presentations instead of showing a catch-up burst. Applies only with an effective frame-rate limit. |
| **Brightness**, **contrast**, **saturation** | -100 to 100% | Final-blit colour adjustments. 0 is neutral; -100 saturation is greyscale. |
| **Gamma** | 50 to 300% | Final-blit display gamma. 100 is neutral; higher values brighten midtones. |
| **Integer scaling** | on/off | Whole-multiple scaling of the aspect-corrected picture, centred with black borders. Overrides stretch fit. |
| **Overscan** | -20% to 20% | Positive values crop from every picture edge; negative values add an underscan border. |
| **Crop left/right** | 0 to 96 px | Console pixels cut from each horizontal edge; the remaining picture fills its place without stretching. |
| **Crop top/bottom** | 0 to 72 px | Console pixels cut from each vertical edge. |
| **Start fullscreen** | on/off | The core's game window starts in its own fullscreen mode. |
| **Exclusive fullscreen** | on/off | Uses a display-mode switch whenever the core enters fullscreen (startup, F11, Alt+Enter or the fullscreen command), falling back to borderless fullscreen if unavailable. Applies live on both cores for the next fullscreen entry; Core2 requires `exclusive-fullscreen` and `exclusive-fullscreen-live` in its manifest. |
| **Aspect ratio** | Auto, Native, 4:3, 16:9 | How the core fits the picture inside its window. Applies live on both cores; Core2 requires `present-aspect-fit` in its manifest. |
| **Fit mode** | Scale, Center, Stretch | Scale preserves aspect; center uses a centered 1:1-pixel fit; stretch fills the window. Applies live on both cores; Core2 requires `present-aspect-fit` in its manifest. |
| **AV pack** | HDTV, Composite, S-Video, SCART, VGA, RFU, None | The video output the console reports to the guest. HDTV is the default and recommended setting; some titles do not produce a picture with VGA. |

### Presentation filter

| Setting | Options | Meaning |
| --- | --- | --- |
| **Presentation filter** | Nearest, Bilinear, Scanlines, CRT mask, Sharp bilinear, CRT curved, Bicubic, Lanczos, Scale2x, CRT slot mask, CRT shadow mask, CAS, FSR 1.0 | Applied by the core's GPU final blit shader. |
| **Video recording** | Frame rate 1-120; video quality 1-100; encoder preference Auto, Hardware, Software (x264), NVENC, AMF, QSV, VideoToolbox or AV1 | The core encodes its composed picture to H.264 MP4 (MJPEG AVI without x264). Hardware falls back to software when unavailable. Core2 records MJPEG AVI with 48 kHz stereo PCM audio and offers a single **MJPEG AVI (Core2)** encoder option. See [Video recording](recording.md). |

The presentation filter is independent of the core's texture filtering and is
implemented in the core. See [Display and filters](display.md).

## Audio

| Setting | Meaning |
| --- | --- |
| **Host audio backend** | The list is read from the core and includes **Auto (recommended)**, platform backends such as **DirectSound**, **Core Audio**, **PulseAudio**, **ALSA**, **JACK**, **PipeWire**, **OSS**, **sndio** and **SDL**, plus **Null (no output)** and **WAV capture**. |
| **Output device** | DirectSound and WASAPI show host playback devices with **Refresh**. PulseAudio, PipeWire, ALSA, OSS, sndio and JACK accept an optional device or server name. Other backends use the system default. Changing the host audio backend resets the output device to the system default. Core2 accepts an optional SDL playback device name when its manifest lists `audio-device`; with `audio-reopen`, a device change while a title runs switches the SDL stream live, including clearing the field back to the system default. |
| **Shared-mode latency** | WASAPI only: 10 ms and 20 ms use the Windows low-latency engine when the endpoint supports it; 50 ms keeps the stable default buffer. |
| **Guest DSP** | Runs the APU's GP/EP microcode. Required for game audio. |
| **DSP JIT** | Native code generation for the DSP. Off keeps the interpreter. |
| **HRTF** | Head-related filtering for 3D voices. |
| **5.1 surround (Dolby Digital)** | Send the APU's six speaker channels to a 5.1 host output. Stereo devices receive the console's downmix; games also need Dolby Digital enabled in the EEPROM profile. |
| **Volume limit** | Caps the mixed output; 100% is the core default. Applies live on both cores; Core2 requires `audio-volume` in its manifest. |
| **Voice workers** | Voice-processor worker count; 0 = auto, up to 16. |
| **Xbox Live Communicator (headset)** | Attach the voice headset to a controller expansion slot, enable or disable its microphone and earpiece, and set each gain from 0 to 200%. A slot holds either the headset or a memory card. Applies on the next launch. |

The WAV backend writes `audio.wav` in the core working directory
(`<data>/xemu/`). Null discards host audio and is used automatically by headless
runs. See [Audio](audio.md).

## Input

Player-1 keyboard and controller bindings for players 1–4.

- Click a key button, then press the new key. **Esc** cancels capture.
- Keyboard rows accept one or more comma-separated key names. `Space` is
  reserved for fast-forward, so it is never stored as a pad binding.
- Gamepad rows select a physical source (A, B, X, Y, D-pad, triggers, sticks,
  etc.).
- **Players** assigns one controller slot and one emulated controller type per
  Xbox port. The slot is an SDL gamepad index, or an XInput user index when
  Windows falls back to XInput; **No gamepad** leaves a port empty. The type is
  Xbox Controller, Xbox Controller S, steering wheel, light gun or Steel
  Battalion controller; see [Controllers and input](input.md#controller-types).
- **Dead zones** are radial percentages applied before the report is published.
- **Trigger threshold** is the value below which a trigger reports released.
- **Invert left/right stick Y** and **Swap left and right sticks** adjust the
  report.
- **Reset input defaults** restores the shipped map; save the settings to apply
  it.
- **Input test** shows the live buttons, stick axes, trigger travel, rumble
  strengths, active host slot and backend for one player. Choose the player in
  the list and use **Test rumble** to pulse both motors. A Chihiro launch reads
  its cabinet controls in the core, so the panel explains that the preview is
  unavailable instead of opening the device twice.

Input recording and replay are commands in the **Emulation** menu rather than
settings. See [Input recording and replay](input-recording.md).

See [Controllers and input](input.md).

## Network

Choose the per-launch network profile and Insignia resolvers:

| Setting | Meaning |
| --- | --- |
| **Network profile** | **Default (core NAT, no DNS override)**, **Xbox Live (Insignia)** or **LAN adapter (pcap)**. Insignia writes the core NAT with a guest DNS override. The LAN profile bridges the console NIC through a host adapter without the core NAT. Core2 offers the profile as **LAN (UDP broadcast)** over xbased's UDP LAN backend, with no adapter field. |
| **Network interface** | Primary LAN adapter profile only: the pcap adapter device name, such as `\Device\NPF_{...}` on Windows. Needs Npcap on Windows or libpcap on Unix. |
| **Primary DNS resolver** | Insignia resolver handed to the guest by the core NAT DHCP (default `46.101.64.175`). |
| **Secondary DNS resolver** | Public fallback for manual dashboard setup (default `8.8.8.8`). |
| **Open Insignia account page** | Opens <https://insignia.live/connect/xbox> in the browser. |
| **Test Insignia connection** | Reports guest DHCP profile, a real DNS query for `as.xboxlive.com` through the configured resolver, and TCP reachability to the resolved address on ports 80, 443 or 3074. |
| **NAT port forwarding** | Semicolon-separated `host:guest:protocol` rules, such as `3074:3074:udp; 80:80:tcp`, forwarded by the core NAT. Used by the Default and Insignia profiles. Core2 supports up to 32 rules when its manifest lists `network-port-forward`. |

System Link and Insignia are mutually exclusive per launch: a System Link room
uses the local LAN bridge and ignores the Insignia profile, and the dialog and
game view warn when a Live-enabled title runs under System Link. XGrid stores no
Xbox Live account credentials. See [Insignia mode](insignia.md).

## Shortcuts

The **Shortcuts** tab maps nine shell actions to one key each: power, pause,
step, quick save, quick load, screenshot, recording, fullscreen and the
fast-forward 4x/8x/normal cycle. Click a row, press the new key (or **Esc** to
cancel) and save.
A key can belong to only one action; a captured key already in use is refused
with the conflicting action named. The refresh button resets one row and
**Reset all shortcuts** restores the shipped defaults. The menus show the
configured gestures.

See [Keyboard shortcuts](../reference/shortcuts.md) for the defaults and the
keys the core handles in its own game window.

## Integrations

### Tray icon

**Show a tray icon** keeps XGrid available from the system tray with **Show
XGrid**, **Pause/Resume**, **Power off** and **Quit**. **Minimize to tray** hides
the shell instead of keeping it on the taskbar; **Close to tray** hides it when
the close button is used, so use **Quit** in the tray menu to exit and stop the
console. The tray icon is off by default.

### Discord Rich Presence

**Enable Discord Rich Presence** is opt-in and off by default. While a game runs
XGrid publishes the title, title ID, elapsed time and pause state to the local
Discord client through its local IPC endpoint; it never sends file paths,
settings or guest data and adds no native dependency. Discord must be running,
and `XGRID_DISCORD_CLIENT_ID` must be set to the numeric Discord application id
created in the Discord Developer Portal. Without that value the option stays
inactive and XGrid logs a warning.

### GameMode (Linux)

**Enable GameMode** is Linux-only and off by default. While a console session
runs, XGrid loads `libgamemode.so.0` and calls `gamemode_request_start`; when
the session ends it calls `gamemode_request_end`. The option needs the Feral
GameMode library and daemon installed and otherwise stays inactive without
affecting the game. Windows and macOS do not show the row.

### Steam shortcuts

Create a non-Steam shortcut for the selected game from the Library context menu
(**Create Steam shortcut**). XGrid finds the Steam userdata folder, backs up
`shortcuts.vdf` beside the file, refuses while Steam is running, preserves
existing shortcuts and writes the new entry atomically. When Steam is running
or the file cannot be written, XGrid offers the copy-ready launch command for a
manual Steam **Add a Non-Steam Game** setup. The game image is only referenced,
never modified.

## Memory cards

Memory units are managed on the **Memory cards** page rather than in Settings.
See [Memory cards and save data](memory-cards.md).

## Titles

Per-title overrides:

- Click **Add override** and choose a disc or XBE image.
- XGrid keys the override by the XBE certificate title ID when possible,
  otherwise by the image path.
- The row's quick selectors set guest memory (64, 128, 256 experimental or
  inherit), renderer, texture filtering, the presentation filter, shader preset
  and shader preset parameters; the **CPU clock** cap is available in
  **Per-title settings**. For a shader preset or its parameters, leaving
  the text empty inherits the global value; choosing the row's **Off**
  (preset disabled) or **Defaults** (preset parameter defaults) checkbox
  overrides the global value with that explicit empty setting for the title.
- The gear button opens **Per-title settings**, a full tuning surface for the
  title. Every field defaults to **Inherit**, so only the values you change are
  stored. Use a field's reset button to inherit it again, or **Reset all
  overrides** to return the whole title to the global configuration.
- The **Core** row chooses **Inherit**, **LLE (Low Level Emulation Core)** or
  **HLE (High Level Emulation Core)** for this title without changing the global
  selection. The same choice is available directly from the Library context
  menu's **Core** submenu, which saves immediately.
- The tuning surface covers the CPU clock cap (Off, Stock Xbox 733 MHz or
  1.4 GHz modded), renderer, present mode, VSync, frame-rate limit
  and frame skip, fullscreen, startup size, surface scale, texture filtering,
  anisotropic filtering, FXAA, downsampling, shader preset and parameters,
  aspect ratio, fit, overscan, per-edge crop, integer scale, colour adjustments,
  gamma, HDR, AV pack, the console video flags (aspect, 480p, 720p, 1080i and
  PAL-60) and the presentation filter. A per-title video flag overrides the
  global console profile for that launch and leaves the other flags inherited.
- The renderer list follows the core the title will launch with and refreshes
  when the Core row changes. A saved renderer the selected core does not offer
  falls back to inherit instead of being applied.
- When the built-in curated best-core list has a suggestion for the title, the
  dialog shows its core and reason with **Use recommended core** to select that
  Core value in the draft. The suggestion never replaces an explicit Core choice
  or the global selection until you apply it.
- **Effective** explains the configuration the core receives for the title.
  Turn on **Compare with global** to see only the changed values, and copy the
  text with **Copy effective settings**.
- **Input profile** optionally replaces the global keyboard bindings, gamepad
  bindings, player-to-port assignment, dead zones, trigger threshold, Y
  inversion and stick swap for this launch. **Copy global input** starts from
  the global profile; turning the switch off inherits it again.
- Remove a row with its remove button.

Overrides apply when the title is launched from the Library or **Open Disc**.
When Core2 changes the running program in place (a disc launched from the guest
dashboard or a guest relaunch), the shell also applies the matching title's
live-tunable input profile and picture/pacing settings (including aspect ratio,
fit, exclusive fullscreen, presentation mode, Vertical sync and HDR when the
manifest lists them) and restores the global ones on dashboard return;
launch-only fields still need a direct launch. Editing a
title's override while that title runs applies its live-tunable fields
immediately, and saving global settings keeps the running title's override in
effect.
The full value set is nullable and additive, so a `settings.json` written by an
older build continues to load: the original `Renderer` and `Filtering` fields
are folded into the expanded graphics delta on load.

Per-title patches:

- The **Apply patches at launch** switch enables automatic application of
  enabled, conflict-free user-supplied JSON patch files from the `patches`
  folder.
- **Patch manager** opens the page that lists files by title, shows conflicts
  and stores per-file toggles. **Patches folder** opens the source files.
- Files match by XBE title ID and an optional certificate version; see
  [Per-title patches](patches.md).
- Per-file toggles live in `xemu/xgrid-patches.json`; **Apply now** on the
  Patches page still runs enabled files when the launch switch is off.
- Patches work through the control channel.
- An optional signed patch catalog in `patches/catalog/` adds verified catalog
  patches and recommended settings to the game information panel; enabling or
  disabling an entry there saves or restores that title's override and records
  the change in `xemu/xgrid-patch-catalog.json`.
- **Community mods** reads user-supplied `.ips`/`.JMP` patches and `mod.txt` +
  `files/` overlays from `<data>/mods/` in the core when a disc opens.
  **Mods folder** opens the folder; see [Community mods](community-mods.md).
- **Console trainers** (`.etm`/`.xbtf`) are managed in **Memory and cheats**,
  not here: put files under `trainers/<TITLEID>/` and enable their options in
  the workbench. Both cores run armed trainers before the title's entry point;
  see [Memory and cheats](memory-cheats.md#xbox-console-trainer-files).
- **Texture packs** (PNG/DDS) are managed per title in **Game info > Texture
  packs**, not here: pack folders live under `texture-packs/<TITLEID>/` and can
  also dump canonical textures for authoring. Both cores load enabled packs on
  the next launch; see [Texture packs](texture-packs.md).

## Library

### Folders

Manage the folders scanned by the Library. See
[Game library](library.md).

### Cover art

| Setting | Meaning |
| --- | --- |
| **Local covers folder** | Folder containing PNG, JPEG, WebP or BMP covers. Empty uses `<data>/covers`. |
| **Chihiro covers folder** | Covers for Chihiro `.bin` entries. Empty auto-detects a `Sega Chiriro` or `Sega Chihiro` folder beside the local covers folder, then reuses that folder. |
| **Use the online cover catalog** | Resolve covers from the XGrid catalog. Local covers keep working offline. |
| **Download missing covers automatically** | Fetch only covers matched to games in the library after a scan. |
| **Catalog URL** | Full `catalog.json` URL or a base URL. The default is the XGrid catalog. |
| **Fuzzy title matching** | Use Jaro-Winkler scoring after the exact and annotation-stripped passes. |
| **Ignore region, language and revision annotations** | Strip `(USA)`, `(Europe)`, `(En,Fr,De)`, `Rev 1` and similar groups before matching. |
| **Fuzzy threshold** | 0.70–0.95. The default **0.85** prefers a missing cover over a wrong one. |
| **Refresh** | Fetch the catalog now and rescan covers. |
| **Clear cache** | Delete the cached catalog and downloaded images. |

Matching order is title ID, exact name, annotation-stripped exact name,
token/no-space forms, a catalog title-ID/exact match, local fuzzy, and catalog
fuzzy. The cover source and match confidence appear in the card tooltip.

## Appearance

### Interface language

Choose the UI language under **Interface language**:

- System default
- Deutsch
- English
- Español
- Français
- Italiano
- 日本語
- 한국어
- Português (Brasil)
- 简体中文

Saving the settings retranslates menus, labels, hints and tooltips immediately.
Game titles, file names, paths and emulator log lines stay as written. Untranslated
newer labels fall back to English; the nine shipped catalogs are maintained in
place, and new interface languages are added only with a reviewed, maintained
catalog. Use `--locale <code>` for a one-run override.

### Theme, UI scale and accent

- **Theme** chooses **Dark**, **Light** or **System** (follow the host theme).
  The theme previews immediately and persists on **Save settings**. Both
  palettes keep body, secondary and muted text above a 4.5:1 contrast ratio.
- **UI scale** scales the main shell window from 75% to 150% (default 100%).
  It applies after saving; the console picture is drawn by the core and is
  never scaled by the shell.
- **Accent** chooses **Blue**, **Emerald**, **Aqua**, **Violet**, **Amber** or
  **Crimson**. Focus rings use the active accent for buttons, lists, check boxes
  and toggles.

### Couch and handheld

- **Couch layout** switches the Library to large cover-art cards with a short
  action menu. It can also be toggled from **View › Couch layout** without
  opening Settings; the choice is saved in `settings.json` as `CouchLayout`.
- **Apply handheld preset** fills the draft with fullscreen game starts
  (exclusive fullscreen off), the 2x internal resolution scale, a `1280x800`
  core window, the standard Xbox gamepad map and stick defaults for players
  1-4, and the couch layout. Keyboard bindings and unrelated firmware, audio,
  network and library settings are kept. Choose **Save settings** to persist
  the preset; the button itself does not save.

## Developer

The **Developer** tab is off by default. It opens QEMU's gdbstub for homebrew
XBEs and running titles:

| Control | Effect |
| --- | --- |
| **Enable the QEMU gdbstub** | Passes `-gdb tcp:<host>:<port>` to the next power-on. |
| **Port** | gdbstub TCP port; default `1234`. |
| **Start the guest paused and wait for a debugger** | Passes `-S`; the guest waits at reset until gdb continues it. |
| **Allow remote debuggers** | Binds `0.0.0.0` instead of loopback `127.0.0.1`. |

The page shows the stub endpoint, whether the port is listening and whether a
debugger is attached, and a copyable gdb command. **XBE symbols** reads a
homebrew XBE's section table and generates the `add-symbol-file` command at the
executable section's absolute runtime address. See
[Developer mode and the QEMU gdbstub](developer-mode.md) for the complete gdb,
Ghidra and IDA workflow.

## Saving and repairing settings

- **Save settings** writes `settings.json` in the data folder.
- `Ctrl+S` saves while the Settings page is open.
- Failed writes are reported in the Activity log.
- Settings apply on the next power-on; a running core keeps its generated
  configuration. The presentation filter, overlays, colour/geometry, crop, FXAA,
  downsampling, host anisotropy, shader preset/parameters, frame-rate limit and
  frame-skip choice are the exceptions: the control channel applies them live
  when the running core supports the command.
- Invalid values are repaired on load: RAM is 64, 128 or 256, scale is clamped to
  1–8, unknown renderers fall back to OpenGL, unknown filters fall back to
  nearest, and empty override rows are dropped.
- A corrupt settings file is moved to `settings.json.bak` and defaults are used.
- A file written by a newer XGrid schema is moved to `settings.json.newer` and
  is not loaded, so unknown fields are never silently discarded.

See [Configuration](../reference/configuration.md) for file locations and the
generated core configuration.
