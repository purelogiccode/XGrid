# XGrid Wiki

**XGrid** is a custom enhanced and patched core that began as **xemu 0.8.139**,
now evolving separately with a modern **Avalonia** desktop shell. It adds a
library, settings, per-title overrides, real-time CHD/CCI/ZAR media, save states,
display/input plumbing, screenshots and packaging.

> XGrid is not affiliated with Microsoft or xemu. It ships no BIOS, EEPROM, HDD
> or game data. Supply your own legally obtained files.

## Start here

| Page | What it covers |
| --- | --- |
| [What's new](Whats-New) | The 0.10.1 highlights, downloads and upgrade notes. |
| [Getting started](Getting-Started) | Install, configure firmware and boot. |
| [Updating](Updating) | Automatic/manual update, rollback and portable data. |
| [Game library](Game-Library) | Scan folders, search, favorites, play time, collections, notes/flags, custom covers, game info and render badges. |
| [Play history](Play-History) | Completed sessions, their duration and result. |
| [Playing games](Playing-Games) | Power, pause, fast-forward, disc swap and screenshots. |
| [Network play](Network-Play) | Two- to four-console Xbox System Link over the internet. |
| [Settings](Settings) | Every tab and option. |
| [Display and filters](Display-and-Filters) | Game window, core filters, frame-rate limit/skip, fullscreen. |
| [Performance and pacing](Performance) | Renderer, resolution, pacing, storage and fast-forward tuning. |
| [Screenshots](Screenshots) | F8 captures, file names, sharing and privacy. |
| [Video recording](Recording) | F9 MP4 recording (AVI fallback), the recordings folder and `XGrid.Cli record` proof recordings. |
| [Input recording and replay](Input-Recording) | `.xgin` pad capture, TAS studio timeline/rerecording and deterministic frame-aligned replay over a save state. |
| [Input](Input) | Keyboard defaults, controller players 1-4, dead zones and shell-pad rumble. |
| [Audio](Audio) | Backends, DSP, HRTF and WAV capture. |
| [Save states](Save-States) | Four per-title slots, previews, F6/F7, boot-with-state and automatic resume. |
| [Memory cards and save data](Memory-Cards) | Create/attach XMU cards, browse and export saves. |
| [Hard drive](Hard-Drive) | Offline raw/qcow2 HDD browsing, FATX import/export, folder install, custom soundtrack import, save/download import and re-signing, cache clearing and restore. |
| [Community mods](Community-Mods) | User-supplied IPS/JMP patches and `mod.txt`/`files/` disc overlays. |
| [Memory and cheats](Memory-Cheats) | Hex viewer, exact/changed scans, watch list, freezes, scripted cheats and per-title cheat files. |
| [Media formats](Media-Formats) | ISO, CHD, CCI, ZAR and XBE behavior. |
| [Sega Chihiro](Chihiro) | Firmware, netboot and GD-ROM launch, linked cabinets. |
| [Chihiro controls](Chihiro-Controls) | Cabinet keys, guns, cards and force feedback. |
| [Headless and CLI](Headless) | Settings overrides, headless runs, scripted render tests, gameplay proof recordings and JSON reports. |
| [Logging and diagnostics](Diagnostics) | Serilog logs, bug reports, statistics and updates. |
| [Donations](Donations) | The donation banner, verification and privacy. |
| [Accessibility](Accessibility) | Tooltips, keyboard navigation and screen readers. |
| [Privacy and data](Privacy) | What is local, what is sent and how to opt out. |
| [Data folders](Data-Folders) | Settings, covers, screenshots, logs, caches and save stores. |
| [Error and status codes](Error-Codes) | Exit codes, startup, Chihiro and lobby statuses. |
| [Troubleshooting](Troubleshooting) | Common failures and fixes. |
| [FAQ](FAQ) | Short answers. |
| [Building from source](Building-from-Source) | Shell, native core and gates. |
| [xemu baseline differences](Upstream-Differences) | The historical delta from pristine xemu 0.8.139. |
| [Testing](Testing) | Test projects, commands and conventions. |
| [Test matrix](Test-Matrix) | Suites, scenario matrix and focused commands. |
| [Release checklist](Release-Checklist) | Gates, packaging, publishing and post-release checks. |
| [Licensing](Licensing) | GPL, xemu/QEMU and third-party notices. |

## At a glance

- **Core:** XGrid custom core, originally xemu 0.8.139 / QEMU 10.2 TCG i386;
  NV2A OpenGL/Vulkan/NULL, MCPX, APU/DSP, ACI,
  IDE/ATAPI, USB/OHCI, SMBus.
- **Shell:** Library, Play history, Save states, Patches, Memory and cheats,
  Memory cards, Hard drive, automatic game view, Settings, Activity, About.
- **Hosting:** one separate core process per session with its own game window,
  driven by a local control channel for playback, save states, disc changes,
  memory units and guest memory.
- **Media:** ISO/XISO (optimized or full Redump), compressed CHD, CCI, ZArchive
  (entry form or file tree), extracted game folders with `default.xbe`,
  raw/qcow2 HDD.
- **Display:** core-owned picture, 13 presentation filters, optional Vulkan
  librashader shader presets including CRT beam simulator subframes, FXAA,
  downsampling, host anisotropy, colour adjustments, integer scaling, signed
  overscan and per-edge crop, core-drawn FPS/diagnostics/stats overlays,
  frame-rate limit and skip, screenshots, video recording and `.xgin` input
  recording/replay.
- **Console profile:** EEPROM region, language, video standard, video aspect,
  480p/720p/1080i/PAL-60, audio mode, Dolby Digital, DTS and DVD region without
  hand editing; auto region from the disc certificate; per-title console video
  flags.
- **Input:** keyboard and controllers for players 1-4 (SDL3 on Windows, Linux and macOS, including DirectInput/HID PlayStation pads, with native XInput fallback on Windows through the shell input sink), XID rumble return, and per-port/per-title controller types (Xbox Controller, Controller S, steering wheel, light gun and Steel Battalion controller).
- **Audio:** core audio backends, DSP/HRTF options, 5.1 surround output, WAV
  capture and the Xbox Live Communicator headset on a controller expansion slot
  with microphone/earpiece switches and gain controls.
- **Session:** stay-open option, power on at launch and optional automatic
  save/resume.
- **Save data:** Xbox memory units in controller expansion slots, with card
  creation, attach/eject, browsing, folder organization and save
  import/export/rename/delete; offline raw/qcow2 hard-drive manager with save,
  download and title-update import/re-signing and custom soundtrack creation.
- **Patches:** user-supplied JSON per-title patches matched by XBE title ID and
  certificate version, with per-patch toggles, apply order and conflict
  reporting; an optional signed offline catalog can supply verified patches
  and recommended settings from the game information panel, with one-click
  undo.
- **Community mods:** user-supplied `.ips`/`.JMP` patches and `mod.txt` +
  `files/` disc overlays for ISO/XISO, CHD, CCI, ZArchive and extracted
  folders, applied by the core without modifying the game image.
- **Tooling:** RAM-only guest memory read/write and a polling change hash
  through the control channel, a hex viewer, value scans, freeze toggles,
  scripted cheats in a core-side VM and per-title cheat files, plus core-side
  input recording and replay. Guest memory never reaches MMIO or device
  registers.
- **Network play:** two- to four-console Xbox System Link through the lobby,
  with room slots, ready state, per-console local player counts, local DHCP/ARP
  bridging and per-pair direct-or-host-star-relay UDP transport; a two-cabinet
  Chihiro link uses the lobby TCP relay; an optional Xbox Live (Insignia)
  profile with a core NAT DNS override and connectivity test; a LAN adapter
  (pcap) profile; and NAT port forwarding rules.
- **Automation:** command-line settings overrides, headless runs with JSON
  reports, scripted render tests and `XGrid.Cli record` gameplay proof videos
  with `proofs.md` and YouTube link mapping.
- **Diagnostics:** Serilog rolling logs, warning/error bug reports, startup usage
  statistics and a GitHub release update check with a verified download.
- **Donationware:** optional banner and email-based recognition; no feature
  locks.
- **Platform:** Windows x64 and ARM64 have installers and full shell
  integration; Linux x64/ARM64 ship archives and AppImages; macOS Apple Silicon
  ships a DMG with a native core in its own window.

## Full documentation

The complete multi-page manual lives in the repository:

- [Documentation home](https://github.com/purelogiccode/XGrid/blob/master/docs/index.md)
- [Quick start](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/quick-start.md)
- [Architecture](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/architecture.md)
- [Configuration](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/configuration.md)
- [Compatibility](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility.md)
- [Troubleshooting](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/troubleshooting.md)
- [Licensing](https://github.com/purelogiccode/XGrid/blob/master/docs/legal/licensing.md)

## Status

XGrid is **alpha software**. The core is mature; the shell and compatibility work
are still evolving. Treat the compatibility page as the supported surface.
