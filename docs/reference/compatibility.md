# Compatibility

XGrid is alpha software. Its core began as **xemu 0.8.139** but is now a custom
enhanced and patched core that evolves separately. Game compatibility starts
from that baseline, while XGrid adds real-time compressed media and its own
shell. The file-level starting delta is in
[xemu baseline differences](upstream-differences.md). This page describes the
supported surface, not a guarantee for every disc.

For core-level status, xemu's own compatibility database is a useful starting
point, but XGrid's patches and media drivers can change the result. The
[0.3.0 boot matrix](compatibility-matrix.md) records the tested titles, hosts
and renderers. A generated
<a href="../compatibility.html" target="_blank">render gallery</a> shows the
local CHD library with a screenshot and a render/not-render result for each
tested disc. It is a render smoke test, not a playability rating: a render can
be a publisher logo, title screen, menu or FMV, and the gallery separates
did-not-launch, black-frame and no-capture outcomes.

## Supported today

| Area | Status |
| --- | --- |
| Retail boot chain and dashboard from an HDD image | Supported |
| Core2 dashboard boot and in-process title relaunch | Supported when the Core2 manifest lists `dashboard` (patch 0038): `--dashboard none` boots `hdd/Partition2/xboxdash.xbe` with an empty tray, live disc control can insert a disc, guest relaunch launch data pages boot the next XBE in the same process while keeping cache drives and memory-unit working copies, and a title's return to firmware boots the dashboard again instead of closing Core2. Core2 reports in-process program changes with `TitleChanged`/`DashboardShown` events, and the shell follows the matching library title, play-history session, live-tunable per-title input and picture/pacing settings, and dashboard view while the console stays on |
| ISO/XISO disc images | Supported, optimized or full Redump (game partition mapped automatically) |
| Compressed CHD disc images | Supported (real-time decode, optimized or full Redump) |
| Compressed CCI disc images | Supported (single part or split set, real-time LZ4 decode) |
| ZArchive discs | Supported on both cores, entry form or synthesized file tree real-time decode (Core2 uses the shared XGrid reader, xbased patch 0029) |
| Xbox console trainers (`.etm`/`.xbtf`) | Supported on both cores through the Memory and cheats workbench: per-title files under `trainers/<TITLEID>/`, up to eight armed files with 100 options each; the primary core injects them before the XBE entry point through the in-memory disc overlay and Core2 passes `xcheat=<path>|<states>` to xbased's native loader (manifest feature `trainers`). |
| Xbox texture packs (PNG/DDS) | Supported on both cores through **Game info > Texture packs**: opt-in per-title pack folders under `texture-packs/<TITLEID>/` with `<16-hex-hash>.png` or `.dds` replacements (32-bit RGBA/BGRA or DXT1/3/5), optional `pack.json` metadata and `selected.json`; 2D swizzled color guest textures are substituted after canonical RGBA hashing, with full replacement resolution and generated mip chains. Primary OpenGL/Vulkan and Core2 xbased HLE paths share the loader; canonical PNG texture dumps can be written for authoring. Core2 advertises `texture-packs` and also accepts `--texture-packs FILE` / `--texture-dump-dir DIR`. Changes apply on the next launch; disc images are never modified. See [Texture packs](../guides/texture-packs.md). |
| Multi-disc `.m3u` playlists | Supported as one library entry; launch uses the first disc and later discs use live disc swap on both cores (Core2 via `disc-swap`, patch 0037), or a core restart on a manifest without live disc control that keeps the playlist position and play session |
| 64 MB, 128 MB and experimental 256 MB guest RAM | Supported; 256 MB is outside the default compatibility matrix |
| OpenGL renderer | Supported |
| Vulkan renderer | Only when the core build includes it; a device-initialization failure or device loss restarts the title with OpenGL. Settings → Graphics → Preferred Vulkan GPU selects a physical device by exact name |
| Startup and emulator options | Skip startup animation, hard FPU emulation, shader caching to disk and disc read-ahead are exposed in Settings → System. Core2 maps disc read-ahead levels 0-4 to xbased's disc cache (0 off, 1-4 an 8-32 MiB ahead window, default 2 = 16 MiB) when its manifest lists `media-readahead` (patch 0027) |
| NULL/headless renderer | Supported, no picture |
| CPU clock cap | Optional guest instruction-issue cap in Settings (Off/uncapped, Stock Xbox 733 MHz or 1.4 GHz modded), also available per title. Uses a 1.45-cycles-per-instruction timing model and leaves guest timers, the TSC and the reported CPU frequency unchanged; both cores implement it, Core2 when its manifest lists `cpu-clock` (patch 0026) |
| Keyboard input | Supported |
| Controllers, players 1-4 | Supported on Windows, Linux and macOS (SDL3, including DirectInput/HID PlayStation pads, with native XInput fallback on Windows) through shell mapping; a Chihiro launch reads cabinet controls in the core |
| Shell-mapped rumble | Supported on Windows, Linux and macOS (XID output reports); a Chihiro launch uses the core's cabinet path |
| Live host audio and WAV capture | Supported through the core, including optional six-channel 5.1 surround output (with a stereo fold on two-channel endpoints); WAV capture still receives and paces the APU mix when the host has no playback endpoint. Both cores apply output volume limit changes live through `AUDIO VOLUME` (Core2 requires feature `audio-volume`; xemu patch 0267); Core2 supports SDL output and WAV capture (stereo or six-channel extensible WAV, patch 0015), pause, the Voice workers setting (`--voice-workers N` to xbased's `workers=` option, patch 0016) and an optional SDL output device name (`--audio-device NAME`, patch 0017; missing devices fall back to the system default) |
| Audio backend and device selection | Supported; the list comes from the core. WASAPI endpoints and DirectSound devices are enumerated, a missing selection falls back to the default, a host with no render endpoint discards audio instead of failing the launch, and WASAPI reopens the endpoint after a removal or default change. Core2 rebuilds its SDL stream on the selected device through `AUDIO REOPEN` (patch 0039, manifest feature `audio-reopen`), switches the output device live from Settings (including clearing it back to the system default), reopens on SDL device add/remove events and switches a silently draining run to a stream when a device appears (patch 0040) |
| Null audio sink for headless runs | Supported (automatic) |
| Sega Chihiro netboot `.bin` images | Supported with the Chihiro machine; firmware and a FATX netboot image are required |
| Sega Chihiro GD-ROM sources | Supported through **File → Open Chihiro GD-ROM...**; the primary core mounts cue/bin, CHD, ZIP and XBOXOG ISO sources directly into the DIMM, and a GD-ROM needs its MAME key ZIP |
| Chihiro cabinet controls, cards and force feedback | Supported; see [Chihiro controls](../guides/chihiro-controls.md) |
| Four save-state slots | Supported through the core control channel |
| Xbox memory units (XMU) | Supported on both cores: 8 MB FATX images (Core2 also reads 16 KiB-cluster images and mirrors attached cards into `xemu/mu/slotN` while writing back on eject/clean exit), attach/eject through the control channel, browse, export and edit; Core2 advertises `memory-units` and receives saved cards as `--mu PLAYER:SLOT:PATH` (patch 0025) |
| Xbox Live Communicator (XBLC) headset | Supported on a controller expansion slot: host default microphone/earpiece, enable switches and gain/volume settings, title-selected 8-24 kHz mono sample rates, lazy host device open and silence padding |
| Memory-unit save management | Import, new folder, rename and delete (folders recursively) for one entry at a time; the card must be ejected while the image is rewritten |
| Automatic session save/resume | Supported through the control channel; a crash-safe rotating `xgrid-session`/`xgrid-session-backup` pair, written on exit, pause or a configured interval |
| Pause, frame step and speed | Supported through the control channel |
| Powered-off screen and stay-open mode | Supported |
| Power on when XGrid starts | Supported |
| Core filters (nearest, bilinear, scanlines, CRT, sharp bilinear, curved CRT, bicubic, Lanczos, Scale2x, CRT slot, CRT shadow, CAS, FSR 1.0) | Supported in the GPU core blit |
| Core2 presentation filters | All built-in filters are supported in Core2's Vulkan presenter: nearest, bilinear, scanlines, CRT, curved CRT, sharp bilinear, bicubic, Lanczos, Scale2x, CRT slot, CRT shadow, CAS and FSR 1.0, with xbased's beam, curvature/vignette and aperture-grille, slot or shadow-mask look (patches 0011 and 0014) |
| VSync and presentation modes | The shell's VSync switch and Auto/VSync mode map to the core presenter (`--vsync 0|1` on Core2); Mailbox, Immediate and VRR map to Vulkan present-mode selection with driver/surface fallback (Core2 patch 0022, manifest feature `present-mode-advanced`), and both cores apply a mode or Vertical sync change while a title runs live through `CONFIG SET present.mode` (primary xemu patch 0270) |
| Core2 HDR output | HDR10 (BT.2020 PQ) and scRGB (linear sRGB, 80-nit reference) with paper/peak white, clip or soft tone-map and scRGB -> HDR10 -> SDR fallback through `--hdr-mode`, `--paper-white`, `--peak-white` and `--tone-map` (patch 0024, manifest feature `hdr`); the existing window passes and overlays render into an SDR image and a final pass encodes the HDR swapchain, while screenshots, recording, frame hashes and headless captures read the SDR image unchanged; changing HDR output, format, white points or tone-map while a title runs applies live through `CONFIG SET present.hdr*` |
| Exclusive fullscreen | `--fullscreen-exclusive` switches the current display to its largest mode through SDL when the core game window enters fullscreen (startup, F11, Alt+Enter or `WINDOW FULLSCREEN`), falling back to borderless fullscreen if unavailable; both cores apply changes live for the next fullscreen entry through `WINDOW EXCLUSIVE` (Core2 requires manifest features `exclusive-fullscreen` and `exclusive-fullscreen-live`, xemu patch 0269) |
| Aspect and fit | Aspect ratio Auto/Native/4:3/16:9 and fit mode Scale/Center/Stretch map to the core presenter (`--aspect`, `--fit`; Core2 patch 0012 adds native aspect and centered 1:1-pixel fit); changes while a title runs apply live through `DISPLAY ASPECT` on both cores (Core2 requires `present-aspect-fit`, xemu patch 0268) |
| Core2 colour calibration | Brightness, contrast and saturation (-100..100) and gamma (50..300) use the primary core's exact formulas through xbased's calibration curve (patch 0013), live through `DISPLAY COLOR` |
| Core2 CRT beam simulator | The beam preset gets 2-8 display-refresh subframes through xbased's presenter when the vblank fits; fast-forward and other displays fall back to single-subframe with a warning |
| Core2 shader presets | The four bundled CRT/beam paths load as xbased tube presets; the four `signal/` names map to xbased's shipped NTSC/PAL signal presets and run in its video-signal slot; `XGRID_LIBRASHADER` selects an explicit runtime (patch 0020, manifest feature `shader-runtime`) |
| Game-window shortcuts and focus | Supported on both cores; Core2's `Console2` window forwards F6/F7/F9/P/F10 and Esc, handles F8/F11/Alt+Enter/Space locally, and emits focus/minimize events for auto-pause |
| Presentation extras (signed overscan, per-edge crop, FXAA, downsampling, host anisotropy) | Supported by both GPU renderers with live control-channel updates |
| Vulkan shader presets | Supported through the optional librashader 0.12.0 runtime on Vulkan; bundled CRT presets and parameter tuning. Windows packages ship `librashader.dll` beside each core executable and the presets; Linux and macOS load a runtime built from the pinned source when provided. Both cores load an explicit **Shader runtime** path (`XGRID_LIBRASHADER`) when it names an existing regular file; Core2 advertises this as `shader-runtime` |
| Core FPS, diagnostics and stats overlays | Supported; the core draws them over its own picture and the shell only selects them. Live statistics are also on the Activity page. |
| EEPROM console profile (region, language, video standard, video/audio flags, DVD region) | Supported on both cores; the primary core updates the configured EEPROM in place, and Core2 maps it to xbased core options (`console-profile`) per launch while preserving its own EEPROM identity |
| Core selection (primary xemu-lineage, secondary xbased Core2, explicit binary) | Supported in Settings; missing binaries and manifest mismatches report before launch. Core2 support is limited to its manifest features and launch validation. |
| Per-title override (core, memory, graphics delta, console video flags, input profile) | Supported; core is chosen under **Game settings...** or the Library **Core** context submenu. |
| Disc swap while running | Supported on both cores through the control channel (`disc-swap`); Core2 validates the new image, pauses at the guest CPU's pause point, drains disc reads, rebinds open disc files by path, replays mods file overlays, restarts its disc cache and advances the virtual tray change count (patch 0037). A core whose manifest lacks `disc-swap` restarts with the selected or next disc instead, while eject stays disabled. A playlist shows a **Next disc** prompt when the guest asks for another disc |
| Xbox System Link over the internet | Supported for two to four XGrid consoles with the same System Link title through the lobby; validated with a four-console Halo: Combat Evolved relay session on the production lobby and with Halo 2. Core2 joins System Link rooms through xbased's loopback UDP tunnel (patch 0023, manifest feature `network-system-link`) |
| Xbox Live via Insignia | Supported through the **Xbox Live (Insignia)** network profile on a normal launch: core NAT DHCP DNS override, Settings → Network connectivity test, Live badges for 216 supported titles and System Link warnings. Insignia is an external service; supported titles, dashboard `D:1.00.5960.01` and account setup come from insignia.live |
| LAN adapter, NAT port forwarding | Supported through Settings → Network on the primary core: a pcap adapter profile (Npcap on Windows, libpcap on Unix) and `host:guest:protocol` rules forwarded by the core NAT for the Default and Insignia profiles. Core2 offers the LAN profile over xbased's UDP broadcast backend (`network-lan-udp`, no adapter name), NAT port forwarding through libslirp's `slirp_add_hostfwd` (`network-port-forward`, patch 0021, up to 32 rules) and System Link rooms through xbased's loopback UDP tunnel (`network-system-link`, patch 0023) |
| Chihiro cabinet link over the internet | Supported for two cabinets with the same netboot image through the lobby's TCP relay |
| Console screenshots | Core-side on every host through the control channel; the shell captures its whole window only when no console is running |
| Video recording and input recording | Core-side H.264 MP4 (MJPEG AVI fallback) and `.xgin` input capture through the control channel; selectable recording encoder preference (Auto, Hardware, Software x264, NVENC, AMF, QSV, VideoToolbox or AV1); TAS studio timeline editing, rerecording, segment export, core-drawn input display overlay and deterministic replay verification; video recordings include the core's mixed audio. Core2 records MJPEG AVI with 48 kHz stereo PCM audio through the same `RECORD` commands and shell controls |
| Headless runs and CLI overrides | Windowed CLI overrides and headless, benchmark and scripted runs are supported on both cores; Core2 implements the counters-only `XGDS` display sink with a hidden window and its own screenshots, while a manifest without `headless` is rejected before launch with a clear message |
| Linux core from the tracked tree | Supported on x64 and ARM64 as a separate process; the core opens its own game window on X11 and Wayland |
| macOS core | Apple Silicon only; OpenGL/NULL by default. Vulkan through MoltenVK is experimental and opt-in; the Metal surface and VGA frame work, fan draws are converted to triangle lists, and texture component swizzles use the pixel shader when image-view remapping is unavailable. The still xgu 3D sample and Smashing Drive (USA) render through the Vulkan path on macOS 26/MoltenVK 1.4.2; select OpenGL for a title that fails on MoltenVK |

## Sega Chihiro

**FATX netboot `.bin` images** launch directly from the Library. Redump
cue/bin sets, MAME `.chd` files, ZIPs and `XBOXOG - Chihiro` ISOs launch through
**File → Open Chihiro GD-ROM...**; the primary core reads the original source
directly into the DIMM on each launch without writing a converted cache. A
GD-ROM needs its MAME key ZIP. A `.bin` in the firmware folder is firmware, not
a game.

| Status | Titles |
| --- | --- |
| **Boot-tested** | Ghost Squad, OutRun 2, The House of the Dead III, Virtua Cop 3, Crazy Taxi High Roller, Ollie King, Wangan Midnight Maximum Tune, Wangan Midnight Maximum Tune 2 |
| **Boot past firmware; need network server** | Sega Network Taisen Mahjong MJ2, MJ3 and MJ3 Evolution |
| **Implemented cabinet/profile support, not boot-tested** | OutRun 2 SP, Gundam Battle Operating Simulator |
| **No XGrid cabinet profile or boot test** | Quest of D, Sega Golf Club, Sangokushi Taisen |

Read [Sega Chihiro](../guides/chihiro.md) for the required firmware, archive
layout, conversion commands, cabinet settings and troubleshooting.

## Known limitations

| Limitation | Detail |
| --- | --- |
| **One core process on every host** | The separate core process is the product path on every host. The core always opens its own game window; shell-mapped pads and rumble work on Windows, Linux and macOS. A Chihiro launch leaves the shell sink empty and reads cabinet controls in the core. |
| **Control-channel features** | Pause/step, speed, save states, disc changes, screenshots, recording, input recording and guest memory work through the separate process's local control channel. |
| **Presentation settings** | Presentation filters, overlays, colour/geometry, crop, FXAA, downsampling, host anisotropy, shader preset/parameters and pacing apply live when the running core supports the command; the initial values also come from the generated configuration. |
| **QEMU state is single-use per core process** | Every product session starts a fresh core process. The shell never hosts a second machine. |
| **Synthesized XDVDFS names** | File-tree ZArchives and extracted game folders use XDVDFS rules: Latin-1, up to 42 characters, no separators; folder files are limited to 4 GiB and symlinks are skipped. Entry-form ZArchives have no such name limit. |
| **Custom soundtracks** | **Hard drive > Import music...** writes `ST.DB` and WMA songs to `E:\TDATA\FFFE0000\MUSIC` (up to 100 soundtracks, 500 songs each, names truncated to 31 UTF-16 characters). Non-WMA inputs need ffmpeg on `PATH`, beside XGrid or at `XGRID_FFMPEG`; readable WMA files can be copied without it. Console-created `MUSIC` is preserved as `MUSIC.console`. |
| **Network play scope** | Two to four XGrid consoles can share one Ethernet segment through the lobby for Xbox System Link, or carry a two-cabinet Chihiro link through the lobby's TCP relay. System Link is not Xbox Live and does not provide deterministic lockstep; for Xbox Live use the **Xbox Live (Insignia)** profile on a normal launch (mutually exclusive with System Link). Three- or four-cabinet Chihiro links remain LAN/direct only. |
| **Chihiro GD-ROM launch reads the source directly** | The ported machine boots FATX images in DIMM, not a GD-ROM drive. **File → Open Chihiro GD-ROM...** mounts a cue/bin set, CHD, ZIP or XBOXOG ISO directly in the primary core on each launch; no converted cache is written. A Redump/CHD source needs its MAME key ZIP; standalone conversion is still available in Settings or the CLI. |
| **Chihiro network titles need the network firmware** | Put `ver1305.bin` in the firmware folder. MJ2, MJ3, MJ3 Evolution and OutRun 2 SP check its version; the MJ titles then wait for their cabinet network. |
| **Texture packs cover 2D swizzled color textures** | PNG/DDS replacement packs hash and substitute 2D swizzled color textures (up to 4096x4096, 64 MiB per replacement file); linear textures, border textures, cubemaps, volumes, depth textures and YUV video textures are skipped. Changes apply on the next launch. See [Texture packs](../guides/texture-packs.md). |
| **Chihiro audio is incomplete** | Upstream xemu's Chihiro audio emulation can still miss some effects. The core bounds malformed voice lists and DSP realtime frames, runs the GP/EP DSP frame under its own lock so heavy Dolby Digital/surround microcode does not stall presentation, and WAV capture receives the APU mix even without a host playback device. |
| **Black gallery titles** | The current 1,350-CHD primary-core gallery has 1,329 renders and 21 not render (18 black, 2 dashboard and 1 no capture). The black outcomes include upstream xemu limitations, five newer demos/betas and Star Wars - The Clone Wars & Tetris Worlds (black after the boot logo); F1 2002 (Europe) renders with the optional Audio DSP JIT enabled. A 2026-12-31 revisit of all 21 failed titles on Core2 rendered 9 with real title/game frames (the primary core rendered only Pro Fishing Challenge, as vertical stripes; the later shell Magic 480p default also renders Magic on the primary path); its 12 failures were six malformed/damaged disc images, five guest crashes/relaunch failures and Metal Gear Solid 2 beta staying black. The 2027-01-01 follow-up added Core2's missing xbdm stubs and the NFL Fever volume-info and Magic 480p compatibility defaults, bringing Core2 to **12 of 21** rendering titles; the remaining nine are seven malformed disc/XBE images (including Monster Garage's malformed XDVDFS), Star Wars's missing dashboard/font HDD prerequisite, and the Metal Gear Solid 2 two-disc beta's Disc 1 image lacking the companion `DISC2_*` data set its startup loader opens (the retail single-disc Substance image with both sets renders on Core2). See the [failed-title Core2 revisit](compatibility-matrix.md#failed-title-core2-revisit-2026-12-31) and [crash follow-up](compatibility-matrix.md#core2-crash-follow-up-2027-01-01). |
| **NV2A watchlist edge cases** | The core answers the Xbox DVD security challenge/response flow, paces PAL50 modes at 50 Hz, implements PVIDEO overlay 1, the PVIDEO `SIZE_IN` derivation and overlay reset, and the vertex-shader exceptional-value rules, and includes the late NOP-trap, draw-array carryover, combiner clamp and PVIDEO edge-clamp fixes. Border-texture coordinate adjustment, legacy `CLAMP_OGL` edge blending, class `0x19` clip rectangles and fixed-function depth clipping match the hardware test images within 1-level filtering rounding on edge probes. |
| **No firmware or games** | Everything copyrighted must come from the user. |
| **Alpha shell** | UI and settings may change between releases. |

## Renderer notes

- The build writes `xgrid-core.json` with the renderers it compiled.
- A build without Vulkan hides Vulkan in Settings and coerces a saved Vulkan
  choice to OpenGL.
- OpenGL is the compatibility default; Vulkan is used when the core build includes it.
- The core includes the adopted xemu 0.8.141 NV2A fixes: OpenGL/Vulkan logic
  operations, YB16YA16 textures, degenerate-primitive suppression,
  vertex-shader context constants, and Vulkan occlusion-query,
  compute-workgroup and uniform-copy fixes. Vulkan logic operations require the
  device feature; a host without it keeps the previous blend path.
- The Xbox DVD security flow supports MODE SENSE/SELECT page `0x3e` challenge
  exchanges and a synthetic Sphinx challenge table in the READ DVD STRUCTURE
  security sector, so a retail disc image does not need an external SS.bin.
- PAL50 625-line modes pace the guest vblank at 50 Hz instead of 60 Hz.
- PVIDEO input edges clamp to the last row/column at the output edge.
- PVIDEO overlay 1 is composited by both renderers from its own register set;
  the color key register is shared with overlay 0.
- PVIDEO `SIZE_IN` `0xFFFFFFFF` derives the input size from `SIZE_OUT` and
  `DS_DX`/`DT_DY`; clearing the PVIDEO enable bit in `NV_PMC_ENABLE` resets the
  overlay and invalidates its scanlines.
- Programmable vertex shaders follow the hardware exceptional-value rules for
  MAC arithmetic, comparisons, ARL bounds, RCP/RCC/RSQ and the EXPP/LOGP/LIT
  approximation tables.
- The NULL renderer runs the machine with no picture; use it for diagnostics.

## Media notes

- A loose `.xbe` outside a game folder is not bootable. Use its folder when it
  is `default.xbe`, or wrap it in an ISO, CHD, CCI or ZAR.
- CHD, CCI and ZAR are read on demand; no extraction step is required.
- A qcow2 HDD holds save states inside the image. A raw or read-only HDD gets a
  dedicated `xbox_snapshots.qcow2` store; Chihiro launches create
  `chihiro_snapshots.qcow2` for their snapshots instead. Both cores store state
  payloads in the versioned XGrid snapshot container (zlib compression and a
  SHA-256 integrity hash on load); older raw states remain loadable.
- A split CCI set must be opened from its first part.

## Compatibility expectations

Use the following as a starting point:

1. Prefer a known-good Xbox BIOS/EEPROM/HDD combination.
2. Prefer ISO for the first boot of a title, then try CHD once it works.
3. Check the Activity log for the first failure, not the last.
4. If a title fails in the core, it is likely an emulation issue shared with
   xemu 0.8.139 rather than a shell issue.
5. Test the same image in upstream xemu 0.8.139 before reporting a core bug.

For practical checks, see [Troubleshooting](troubleshooting.md). For the media
drivers, see [Media formats](../guides/media.md).
