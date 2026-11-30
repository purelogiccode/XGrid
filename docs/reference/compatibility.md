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
| 64 MB and 128 MB guest RAM | Supported |
| OpenGL renderer | Supported |
| Vulkan renderer | Only when the core build includes it |
| Direct3D 11 renderer | Not enabled in 0.3.0; development-only source |
| NULL/headless renderer | Supported, no picture |
| Keyboard input | Supported |
| XInput controllers, players 1–4 | Supported on Windows |
| Live host audio and WAV capture | Supported through the core |
| Audio backend and device selection | Supported; the list comes from the core and DirectSound devices are enumerated |
| Null audio sink for headless runs | Supported (automatic) |
| Sega Chihiro netboot `.bin` images | Supported with the Chihiro machine; firmware and a FATX netboot image are required |
| Chihiro cabinet controls, cards and force feedback | Supported; see [Chihiro controls](../guides/chihiro-controls.md) |
| Four save-state slots | Supported with in-process hosting |
| Automatic session save/resume | Supported with in-process hosting; one `xgrid-session` snapshot |
| Powered-off screen and stay-open mode | Supported |
| Power on when XGrid starts | Supported |
| Core filters (nearest, bilinear, scanlines, CRT, sharp bilinear, curved CRT, bicubic, Lanczos, Scale2x, CRT slot, CRT shadow, CAS, FSR 1.0) | Supported in the GPU core blit |
| Core FPS overlay | Supported, in-process live; next launch for a separate process |
| Per-title override (memory, renderer, filters) | Supported |
| Disc swap while running | Supported with in-process hosting |
| Xbox System Link over the internet | Supported for two XGrid instances with the same System Link title through the lobby; the host DHCP/network path is validated with Halo 2 |
| Chihiro cabinet link over the internet | Supported for two cabinets with the same netboot image through the lobby's TCP relay |
| Console screenshots | Core-side with in-process hosting; canvas-only shell capture in a Windows separate process; whole-window fallback when no console or on Linux |
| Headless runs and CLI overrides | Supported with the XGrid core |
| Linux core from the tracked tree | Supported on x64 and ARM64 as a separate process with its own window |
| macOS core | Apple Silicon only; OpenGL/NULL, separate SDL window |

## Sega Chihiro

Only **FATX netboot `.bin` images** are launchable. Redump cue/bin sets,
`XBOXOG - Chihiro` ISOs and MAME `.chd` files are conversion sources; a `.bin`
in the firmware folder is firmware, not a game.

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
| **Windows is the integrated emulation host** | In-process hosting, embedded picture, save states, pause/step, live disc swap and shell-mapped pads are Windows-only. The `linux-x64` and `linux-arm64` archives/AppImages and the macOS DMG bundle the standalone core, which presents and reads input through its own window; headless Linux runs use the shared-memory sink too. |
| **Save states are in-process only** | The separate-process host has no ABI for snapshot control, so manual slots and automatic session save/resume require in-process hosting. |
| **Pause, frame stepping and disc swap need in-process hosting** | Fast-forward also works in a separate process through the core window on Windows. On Linux, power off before changing a disc and use the core's own window for Space fast-forward. |
| **QEMU state is single-use in-process** | One machine per shell. A later launch falls back to a separate process until XGrid restarts. |
| **ZArchive file-tree names** | The synthesizer uses XDVDFS rules: Latin-1, up to 42 characters, no separators. Entry-form archives have no such limit. |
| **Network play scope** | Two XGrid instances can share one Ethernet segment through the lobby for Xbox System Link, or carry a two-cabinet Chihiro link through the lobby's TCP relay. This is not Xbox Live and does not provide deterministic lockstep. Three- or four-cabinet Chihiro links remain LAN/direct only. |
| **Chihiro GD-ROMs need conversion** | The ported machine boots FATX netboot `.bin` images. Xbox-format `XBOXOG - Chihiro` ISOs convert in Settings or with `XGrid.Cli chihiro-netboot`; Redump cue/bin sets and MAME `.chd` files convert with the game's MAME key ZIP. Direct GD-ROM emulation is not available. |
| **Chihiro network titles need the network firmware** | Put `ver1305.bin` in the firmware folder. MJ2, MJ3, MJ3 Evolution and OutRun 2 SP check its version; the MJ titles then wait for their cabinet network. |
| **Chihiro audio is incomplete** | Upstream xemu's Chihiro audio emulation can produce silence or missing effects. The WAV capture and the Xbox audio path work. |
| **Direct3D 11 is disabled in 0.3.0** | The source tree keeps the development backend, but release cores are built without it. OpenGL is the compatibility default. |
| **No firmware or games** | Everything copyrighted must come from the user. |
| **Alpha shell** | UI and settings may change between releases. |

## Renderer notes

- The build writes `xgrid-core.json` with the renderers it compiled.
- A build without Vulkan hides Vulkan in Settings and coerces a saved Vulkan
  choice to OpenGL.
- Direct3D 11 is development-only in 0.3.0: release cores are built without it,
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
