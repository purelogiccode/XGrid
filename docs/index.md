# XGrid documentation

**XGrid is a custom enhanced and patched Xbox emulator core with a modern
Avalonia desktop shell.** The core began as **xemu 0.8.139**, but it now lives in
`core/` as part of XGrid and **will evolve separately from the original xemu
codebase**. XGrid adds the application around it: a game library, tabbed
settings, per-title overrides, real-time compressed media, save states, display
and input plumbing, diagnostics and packaging.

> XGrid is not affiliated with Microsoft or the xemu project. It ships no
> firmware, BIOS images, EEPROMs, hard-disk images or game data. You must supply
> your own legally obtained files.

> **New in 0.10.1:** automatic updates now use a simple GitHub release check
> with SHA-256 verification and no signing key, with working automatic
> downloads, Windows portable-archive auto-apply and review fixes. See
> [Updating XGrid](getting-started/updating.md),
> [What's new](whatsnew.md) and the
> [0.10.1 release notes](release-notes/v0.10.1.md).
>
> **Also in 0.10.0:** community mods (`.ips`/`.JMP` and `mod.txt` + `files/`
> overlays), scripted cheats, extracted game folders, hard-drive save/download
> import with re-signing and custom soundtrack creation, 5.1 surround audio, the
> Xbox Live Communicator headset, steering-wheel/light-gun/Steel Battalion
> controller types, the full EEPROM console profile with per-title video flags,
> CRT beam simulator subframes, and remaining emulator/network controls.
> Read [What's new](whatsnew.md) and the
> [0.10.0 release notes](release-notes/v0.10.0.md).

> **Also in 0.9.0:** optional Vulkan librashader shader presets, presentation
> extras (signed overscan, per-edge crop, FXAA, downsampling, anisotropy), the
> core-drawn stats overlay and presented-frame cadence, expanded per-title
> graphics overrides, staged update install actions, SDL3 controller support on
> Windows, and broad media/shell/core performance work.
> Read the [0.9.0 release notes](release-notes/v0.9.0.md).

## New to XGrid?

Start with the five-minute setup, then read the page for whatever you want to
change next.

1. **Install** — [Quick start](getting-started/quick-start.md) or
   [Installation](getting-started/installation.md).
2. **Configure firmware** — [First boot](getting-started/first-boot.md).
3. **Add games** — [Game library](guides/library.md).
4. **Play** — [Playing games](guides/playing-games.md).
5. **Tune it** — [Settings](guides/settings.md), [Display](guides/display.md),
   [Input](guides/input.md) and [Audio](guides/audio.md).

## What XGrid provides

| Area | Details |
| --- | --- |
| **Core** | XGrid custom core, originally xemu 0.8.139 / QEMU 10.2 TCG i386; NV2A OpenGL/Vulkan/NULL, MCPX, APU/DSP, ACI, IDE/ATAPI, USB/OHCI, SMBus |
| **Shell** | Avalonia 12.2 application with Library, Play history, automatic game view, Save states, Patches, Memory and cheats, Settings, Activity and About pages; localizable in nine languages |
| **Hosting** | Separate core process with its own game window on every host, driven by a local control channel for playback, save states, disc changes, memory units, recording, input recording and guest memory |
| **Media** | ISO/XISO, CHD, CCI, ZArchive (entry form or file tree), extracted game folders with `default.xbe`, Chihiro netboot `.bin` and GD-ROM sources, raw/qcow2 HDD |
| **Display** | Core-owned picture, 13 GPU presentation filters (scalers, CRT masks, CAS and FSR), optional Vulkan librashader `.slangp` shader presets with CRT beam simulator subframes, parameter tuning and runtime path selection, preferred Vulkan GPU, FXAA, downsampling, anisotropic filtering, final-blit colour adjustments, integer scaling, signed overscan and per-edge crop, resolution scale, aspect/fit, fullscreen, core-drawn FPS/diagnostics/stats overlays and speed badge, frame-rate limit and frame skip |
| **Recording** | Core-side H.264 MP4 recording (MJPEG AVI fallback) with encoder preference (Auto, hardware, x264, vendor or AV1), `.xgin` input recording/replay and the TAS studio timeline/rerecord/determinism workflow; recordings include the core's mixed stereo audio, and `XGrid.Cli record` records headless gameplay proof videos with a title table (`proofs.md`) showing each recording's core, encoder and optional YouTube link |
| **Audio** | Core audio backend, DSP, HRTF, optional 5.1 surround output and WASAPI options including shared-mode latency, plus the Xbox Live Communicator headset on a controller expansion slot with microphone/earpiece enable and gain settings |
| **Input** | Keyboard and host-pad mapping for players 1-4 (SDL3 on every host, including DirectInput/HID PlayStation gamepads, with native XInput fallback on Windows), per-port and per-title emulated controller types (Xbox Controller, Controller S, steering wheel, light gun and Steel Battalion controller), dead zones, trigger threshold, stick options, shell-pad rumble, controller focus navigation and the handheld preset |
| **Session** | Four save-state slots, automatic session save/resume, stay-open mode |
| **Save data** | Xbox memory units in controller expansion slots: create, attach, eject, browse, import/export, create folders, rename and delete saves; offline raw/qcow2 hard-drive manager for C/E/F/G/X/Y/Z with verified edits, backups, restore, folder install, save/download/title-update import with re-signing, custom soundtrack creation and cache clearing |
| **Patches** | User-supplied per-title JSON patch files matched by XBE title ID and optional certificate version, with per-file toggles, apply order and conflict explanations; optional signed offline catalog for verified patches and recommended settings on the game information panel |
| **Community mods** | User-supplied `.ips` and Jay's Magic Patcher `.JMP` patches for `default.xbe` plus `mod.txt` and `files/` disc overlays across ISO/XISO, CHD, CCI, ZArchive and extracted folders; the core rebuilds the XDVDFS tree in memory and maps untouched files to the original image |
| **Cheats** | Guest-RAM hex viewer with address jump and live refresh, 1/2/4-byte exact and changed scans over chunked reads and polling hashes, a watch list, confirmation-gated freeze toggles backed by per-title cheat files, scripted cheats in `cheats.txt` line syntax with conditions, pointer chains and once/per-frame execution in a core-side VM, and patch-format import/export; the game information panel discovers saved cheats |
| **Texture packs** | Opt-in per-title PNG/DDS replacement texture packs under `texture-packs/<TITLEID>/` on both cores, with pack metadata and toggles, canonical RGBA texture dumping for authoring, higher-resolution mip chains, and capability gating (`texture-packs`) |
| **Tooling** | RAM-only guest memory read/write and a polling hash for trainers, achievement watchers and save editors through the control channel, core-side input recording and replay, and the TAS studio timeline with deterministic replay verification |
| **Console profile** | EEPROM region, language, video standard, video/audio flags and DVD region applied without hand-editing; per-title video flags; auto region from the disc certificate |
| **Network play** | Two- to four-console Xbox System Link over the user's lobby (host/join codes, room slots, ready state, per-console local player counts, direct NAT punch-through, host-star UDP relay and local DHCP/ARP bridging), a two-cabinet Chihiro link over the lobby TCP relay, the optional **Xbox Live (Insignia)** profile with a core NAT DNS override and connectivity test, a **LAN adapter (pcap)** profile, and NAT port forwarding rules |
| **Library** | Recursive folder scan, cached startup, Xbox/Chihiro platform filter, search, filters, sorts, favorites, play time, collections, notes and flags, custom titles and covers, game info, render-test badges, keyboard and controller navigation, couch big-picture layout with a short action menu, local and online cover art |
| **Diagnostics** | Serilog rolling logs, searchable Activity page, bug reports, usage statistics, GitHub release update check with verified download plus staged **Install now** / **Install on restart** actions |
| **Automation** | Bundled `XGrid.Cli.exe` for headless runs, scripted render test batches with core screenshots, headless gameplay proof recordings with `proofs.md`/JSON/HTML reports and a YouTube link map, media identity and session overrides |

## Highlights

### A desktop application, not a bare emulator window

The Library scans your folders without hashing or opening every image. Cards show
covers, format, size, title ID and play time. Search, filters, sorts, favorites,
collections, notes, hidden/completed/broken flags, custom titles and covers,
game info and render-test badges are all in the shell, along with keyboard
navigation and batch actions. The console picture itself is still rendered by
the core.

### Media without an extraction step

- **ISO/XISO** — optimized XISOs and full Redump images boot directly.
- **CHD** — compressed discs are decoded on demand by `xgridchd`.
- **CCI** — single and split sets are decoded on demand by `xgridcci`.
- **ZArchive** - entry-form archives expose their ISO; file-tree archives are
  synthesized into an XDVDFS volume at open time.
- **Extracted game folder** - a folder with `default.xbe` and its files is
  synthesized into an XDVDFS volume and read from the host files on demand.

Read [Media formats](guides/media.md).

### A picture the core owns

The emulator renders and presents every frame with its own swapchain. On Windows
the core opens its own game window; during presentation the shell never copies,
filters or redraws the picture. Presentation filters are core
features selected by the shell; live statistics are shown on the Activity page.
The core writes screenshots on request; the shell captures its own window only
when no console is running.

Read [Display and filters](guides/display.md) and
[Architecture](reference/architecture.md).

### Recording without a shell frame path

The core can encode its composed picture to H.264 MP4 while you play, or to
MJPEG AVI when the build has no x264. `F9` starts or stops a recording. The
shell only selects the file and the rate, so the no-shell-frames rule still
holds. Recordings include the core's mixed audio as 48 kHz stereo PCM.

Read [Video recording](guides/recording.md).

The core can also record the four-pad input stream. **Emulation > Record Input**
writes a small `.xgin` file; after loading the matching save state, **Replay
Input** feeds the same inputs back at the same guest frames. Pause, frame step
and fast-forward stay aligned because the replay is frame-based.
**View > TAS studio** adds a four-pad input timeline with markers, frame counts,
scrubbing, rerecording from the bound save state, insert/delete input, segment
export, a core-drawn input display overlay and deterministic replay verification
that compares guest RAM and core frame hashes. Version 2 recordings enforce the
matching core build, title and state.

Read [Input recording and replay](guides/input-recording.md).

### A console profile without EEPROM surgery

The Settings page writes the region, language, video standard, video flags,
audio flags and DVD region into the configured EEPROM image while preserving its
serial, MAC and keys. With **Auto** region, XGrid reads the game's XBE
certificate and picks North America, Japan or Europe before launch; with no
readable disc certificate the EEPROM's existing region is kept. Video aspect,
480p, 720p, 1080i and PAL-60 can also be overridden per title. The AV pack
remains the existing SMBus setting.

Read [Settings](guides/settings.md) and
[Configuration](reference/configuration.md#eeprom-profile).

### Save states and a session that resumes

Four QEMU/xemu slots per title are stored inside the machine's storage, with a
versioned sidecar, previews and a manager for loading, booting, renaming and
deleting them. An optional automatic session snapshot is written on power-off,
on pause or at a configured interval and restored from Power On / Off. It
rotates between `xgrid-session` and `xgrid-session-backup`, so an interrupted
save keeps the previous state resumable. All of them work through the core
control channel.

Read [Save states](guides/save-states.md).

### Memory cards and save data

The **Memory cards** page manages Xbox memory units in the two expansion slots
on each controller. Create a blank 8 MB FATX card or attach an existing image,
then browse, organize, import or export save files. Cards configured while the
console is off are restored at the next power-on; a running console attaches and
ejects them over the local control channel.

Read [Memory cards and save data](guides/memory-cards.md).

### Hard drive

The **Hard drive** page browses and edits the console's raw or qcow2 Xbox
hard-disk image while the console is off. It exposes the C, E, F, G, X, Y and Z
FATX partitions with free-space display, import/export, folder install, custom
soundtrack import (ST.DB and WMA songs on E:), new folder, rename, delete, cache
clearing and restore from backup. It can also import saves from xemu, another
Xbox or a host folder and import downloads/title updates, re-signing save
signatures and `ContentMeta.xbx` metadata for the console configured in XGrid.
Every edit uses a verified temporary copy, keeps the previous image as `.bak`
and refuses to run while the console is mounted. Title updates, DLC, dashboards
and homebrew are user-supplied files; XGrid ships no game or dashboard content.

Read [Hard drive](guides/hdd-manager.md).

### Memory and cheat workbench

The **Memory and cheats** page reads, writes and hashes guest RAM through the
separate core's control channel without mapping emulator memory. It includes a
256-byte hex viewer with address jump and live refresh, exact and changed value
scans over 1 MiB chunks with candidate hashes, a watch list, confirmation-gated
freeze toggles that poll writes, and per-title JSON cheat files under
`cheats/` that reuse the patch format for import/export. A game's information
panel lists its saved cheats and opens the workbench. Save-state loads reapply
active freezes; powering off or closing stops polling. Only guest physical RAM
is accepted; MMIO and device registers are refused.

Read [Memory and cheats](guides/memory-cheats.md).

### Sega Chihiro in the same shell

The ported Chihiro machine boots netboot `.bin` images with its own firmware,
media board, DIMM, JVS, card readers, force feedback and linked cabinets. It also
mounts cue/bin, CHD, ZIP and XBOXOG ISO sources directly in the primary core
from **File → Open Chihiro GD-ROM...**. Xbox discs and Chihiro
images can share one library.

Read [Sega Chihiro](guides/chihiro.md).

## Platform support

| Platform | Status |
| --- | --- |
| **Windows 10/11 x64 and ARM64** | Full shell integration: separate core process with its own game window, save states, pause/step, fast-forward, live disc swap through the local control channel and shell-mapped pads through SDL3 with native XInput fallback |
| **Linux x64 and ARM64** | Portable bundle and AppImage carry the standalone core. The core opens its own game window on X11 and Wayland; the shell maps pads through SDL3. Save states, pause/step and disc swap use the control channel |
| **macOS Apple Silicon** | DMG and portable archive with a native shell and core; the core runs in its own SDL window and the shell maps pads through SDL3. macOS Intel is not produced |

## Project status

XGrid is **alpha software**. The emulator core is mature; the shell, media
drivers and compatibility work are still evolving. Treat
[Compatibility](reference/compatibility.md) as the supported surface, not a
promise that every Xbox disc will boot.

Known limitations:

- Save states, pause/step, speed, live disc swap, memory units, video/input
  recording and guest memory use the control channel.
  Fast-forward works through the control channel on every host.
- Network play is for two- to four-console Xbox System Link or a two-cabinet Chihiro link;
  System Link is not Xbox Live. For Xbox Live select the **Xbox Live (Insignia)**
  profile under Settings → Network (mutually exclusive with System Link).
  Three- or four-cabinet Chihiro links remain LAN/direct only.
- CHD and CCI are read-only. Keep the HDD image writable if you use save states.
- Chihiro audio and network titles have upstream limitations.
- Windows installers are per-user; macOS is ad-hoc signed and not notarized.

## Documentation map

| Section | Pages |
| --- | --- |
| **Getting started** | [Quick start](getting-started/quick-start.md) · [Requirements](getting-started/requirements.md) · [Installation](getting-started/installation.md) · [First boot](getting-started/first-boot.md) · [Updating](getting-started/updating.md) |
| **Using XGrid** | [Library](guides/library.md) · [Playing games](guides/playing-games.md) · [Network play](guides/network-play.md) · [Insignia mode](guides/insignia.md) · [Settings](guides/settings.md) · [Display](guides/display.md) · [Performance](guides/performance.md) · [Screenshots](guides/screenshots.md) · [Recording](guides/recording.md) · [Input recording](guides/input-recording.md) · [Input](guides/input.md) · [Audio](guides/audio.md) · [Save states](guides/save-states.md) · [Memory cards](guides/memory-cards.md) · [Hard drive](guides/hdd-manager.md) · [Per-title patches](guides/patches.md) · [Community mods](guides/community-mods.md) · [Memory and cheats](guides/memory-cheats.md) · [Media](guides/media.md) |
| **Advanced use** | [Sega Chihiro](guides/chihiro.md) · [Chihiro controls](guides/chihiro-controls.md) · [Command line and headless](guides/headless.md) · [Developer mode](guides/developer-mode.md) · [Logs and diagnostics](guides/diagnostics.md) · [Accessibility](guides/accessibility.md) · [Supporting XGrid](guides/donations.md) |
| **Reference** | [Architecture](reference/architecture.md) · [xemu baseline differences](reference/upstream-differences.md) · [Configuration](reference/configuration.md) · [Data folders](reference/data-folders.md) · [Error codes](reference/error-codes.md) · [Shortcuts](reference/shortcuts.md) · [Compatibility](reference/compatibility.md) · [Render gallery](compatibility.html) · [Troubleshooting](reference/troubleshooting.md) · [FAQ](reference/faq.md) · [Glossary](reference/glossary.md) · [Service endpoints](reference/service-endpoints.md) · [Donation API](reference/donation-api.md) |
| **Development** | [Building](development/building.md) · [Repository layout](development/repository-layout.md) · [Native core](development/core.md) · [Core lineage](development/xemu-upstream.md) · [Updating from upstream](development/xemu-upgrade.md) · [Native dependencies](development/dependencies.md) · [Quality gates](development/quality-gates.md) · [Testing](development/testing.md) · [Test matrix](development/test-matrix.md) · [Inspection](development/inspection.md) · [Release checklist](development/release-checklist.md) · [Covers](development/covers.md) · [Releasing](development/releasing.md) · [Contributing](development/contributing.md) |
| **Legal** | [Licensing](legal/licensing.md) · [Privacy](legal/privacy.md) · [Porting](legal/porting-policy.md) · [Release licensing](legal/release-licensing.md) · [Source availability](legal/source-availability.md) |
| **Project** | [Release notes](release-notes/index.md) · [Security policy](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md) · [Issues](https://github.com/purelogiccode/XGrid/issues) · [Wiki](https://github.com/purelogiccode/XGrid/tree/master/wiki) |

## License

XGrid's own source is **GPL-2.0-or-later**. The vendored xemu/QEMU tree keeps
its original GPL, LGPL and MIT notices. Every third-party component and ported
module is recorded in [`THIRD_PARTY_NOTICES.md`](https://github.com/purelogiccode/XGrid/blob/master/THIRD_PARTY_NOTICES.md).

See [Licensing](legal/licensing.md).
