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
and renderers.

## Supported today

| Area | Status |
| --- | --- |
| Retail boot chain and dashboard from an HDD image | Supported |
| ISO/XISO disc images | Supported, optimized or full Redump (game partition mapped automatically) |
| Compressed CHD disc images | Supported (real-time decode, optimized or full Redump) |
| Compressed CCI disc images | Supported (single part or split set, real-time LZ4 decode) |
| ZArchive discs | Supported, entry form or synthesized file tree |
| Multi-disc `.m3u` playlists | Supported as one library entry; launch uses the first disc and later discs use the existing disc swap |
| 64 MB, 128 MB and experimental 256 MB guest RAM | Supported; 256 MB is outside the default compatibility matrix |
| OpenGL renderer | Supported |
| Vulkan renderer | Only when the core build includes it |
| Direct3D 11 renderer | Not enabled in 0.4.0; development-only source |
| NULL/headless renderer | Supported, no picture |
| Keyboard input | Supported |
| Controllers, players 1-4 | Supported on Windows (XInput) and Linux X11 (SDL3) through shell mapping; Wayland and macOS use the core's SDL input |
| Shell-mapped rumble | Supported on Windows and Linux X11 (XID output reports); Wayland and macOS use the core's SDL rumble |
| Live host audio and WAV capture | Supported through the core |
| Audio backend and device selection | Supported; the list comes from the core. WASAPI endpoints and DirectSound devices are enumerated, a missing selection falls back to the default, a host with no render endpoint discards audio instead of failing the launch, and WASAPI reopens the endpoint after a removal or default change |
| Null audio sink for headless runs | Supported (automatic) |
| Sega Chihiro netboot `.bin` images | Supported with the Chihiro machine; firmware and a FATX netboot image are required |
| Sega Chihiro GD-ROM sources | Supported through **File → Open Chihiro GD-ROM...**; cue/bin, CHD, ZIP and XBOXOG ISO are prepared and cached on first launch, and a GD-ROM needs its MAME key ZIP |
| Chihiro cabinet controls, cards and force feedback | Supported; see [Chihiro controls](../guides/chihiro-controls.md) |
| Four save-state slots | Supported in-process and through the separate-process control channel |
| Xbox memory units (XMU) | Supported: 8 MB FATX images, attach/eject in both hosting modes, browse, export and edit |
| Memory-unit save management | Import, new folder, rename and delete (folders recursively) for one entry at a time; the card must be ejected while the image is rewritten |
| Automatic session save/resume | Supported in both hosting modes; one `xgrid-session` snapshot |
| Pause, frame step and speed | Supported in both hosting modes |
| Powered-off screen and stay-open mode | Supported |
| Power on when XGrid starts | Supported |
| Core filters (nearest, bilinear, scanlines, CRT, sharp bilinear, curved CRT, bicubic, Lanczos, Scale2x, CRT slot, CRT shadow, CAS, FSR 1.0) | Supported in the GPU core blit |
| Core FPS and diagnostics overlays | Supported, in-process live; next launch for a separate process |
| EEPROM region/language/video profile | Supported; applied at launch to the configured EEPROM, preserving its serial, MAC and keys |
| Per-title override (memory, renderer, filters) | Supported |
| Disc swap while running | Supported in-process and through the separate-process control channel |
| Xbox System Link over the internet | Supported for two XGrid instances with the same System Link title through the lobby; the host DHCP/network path is validated with Halo 2 |
| Chihiro cabinet link over the internet | Supported for two cabinets with the same netboot image through the lobby's TCP relay |
| Console screenshots | Core-side on every host (ABI or control channel); the shell captures its whole window only when no console is running |
| Video recording, instant replay and input recording | Core-side H.264 MP4 (MJPEG AVI fallback), replay ring and `.xgin` input capture with in-process hosting; video recordings include the core's mixed audio |
| Headless runs and CLI overrides | Supported with the XGrid core |
| Linux core from the tracked tree | Supported on x64 and ARM64 as a separate process; X11 reparents the picture into the game view, Wayland keeps its own window |
| macOS core | Apple Silicon only; OpenGL/NULL, separate SDL window |

## Sega Chihiro

**FATX netboot `.bin` images** launch directly from the Library. Redump
cue/bin sets, MAME `.chd` files, ZIPs and `XBOXOG - Chihiro` ISOs launch through
**File → Open Chihiro GD-ROM...**; the first launch prepares a cached FATX image
and later launches reuse it. A GD-ROM needs its MAME key ZIP. A `.bin` in the
firmware folder is firmware, not a game.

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
| **Windows is the fully integrated host** | In-process hosting, core-side video/input recording and guest memory are Windows-only. Linux X11 embeds the separate core picture and macOS/Wayland keep their own window; shell-mapped pads and rumble work where the shell hosts the picture (Windows and Linux X11). |
| **Control-channel features** | Pause/step, speed, save states, disc changes and screenshots work in-process and in the separate process through the local control channel. Video/input recording, instant replay and guest memory access still require in-process hosting. |
| **Separate-process presentation settings** | Presentation filters, colour/geometry, the FPS overlay and pacing are selected at launch through the generated configuration. Changing them live needs in-process hosting; pause/step, speed, snapshots and disc changes are live in both modes. |
| **QEMU state is single-use in-process** | One machine per shell. A later launch falls back to a separate process until XGrid restarts. |
| **ZArchive file-tree names** | The synthesizer uses XDVDFS rules: Latin-1, up to 42 characters, no separators. Entry-form archives have no such limit. |
| **Network play scope** | Two XGrid instances can share one Ethernet segment through the lobby for Xbox System Link, or carry a two-cabinet Chihiro link through the lobby's TCP relay. This is not Xbox Live and does not provide deterministic lockstep. Three- or four-cabinet Chihiro links remain LAN/direct only. |
| **Chihiro GD-ROM launch is cached** | The ported machine boots FATX images, not a GD-ROM drive. **File → Open Chihiro GD-ROM...** decrypts a cue/bin set, CHD, ZIP or XBOXOG ISO into `<data>/chihiro-cache/` on first launch and reuses it afterwards. A Redump/CHD source needs its MAME key ZIP; standalone conversion is still available in Settings or the CLI. |
| **Chihiro network titles need the network firmware** | Put `ver1305.bin` in the firmware folder. MJ2, MJ3, MJ3 Evolution and OutRun 2 SP check its version; the MJ titles then wait for their cabinet network. |
| **Chihiro audio is incomplete** | Upstream xemu's Chihiro audio emulation can produce silence or missing effects. The WAV capture and the Xbox audio path work. |
| **Direct3D 11 is disabled in 0.4.0** | The source tree keeps the development backend, but release cores are built without it. OpenGL is the compatibility default. |
| **No firmware or games** | Everything copyrighted must come from the user. |
| **Alpha shell** | UI and settings may change between releases. |

## Renderer notes

- The build writes `xgrid-core.json` with the renderers it compiled.
- A build without Vulkan hides Vulkan in Settings and coerces a saved Vulkan
  choice to OpenGL.
- Direct3D 11 is development-only in 0.4.0: release cores are built without it,
  and a saved `D3D11` choice is coerced to OpenGL.
- The NULL renderer runs the machine with no picture; use it for diagnostics.

## Media notes

- A loose `.xbe` is not bootable. Wrap it in an ISO, CHD, CCI or ZAR.
- CHD, CCI and ZAR are read on demand; no extraction step is required.
- A qcow2 HDD holds save states inside the image. A raw or read-only HDD gets a
  dedicated `xbox_snapshots.qcow2` store; Chihiro launches create
  `chihiro_snapshots.qcow2` for their snapshots instead.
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
