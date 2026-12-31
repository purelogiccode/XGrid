# Requirements

This page lists what XGrid needs to run. For building XGrid itself, see
[Building from source](../development/building.md).

## Host system

| Item | Requirement |
| --- | --- |
| **Windows** | Windows 10 or 11, x64 or ARM64. Use the per-user installer or the portable archive. This is the fully integrated target; ARM64 is tested on Windows 11. |
| **Linux** | Linux x64 with glibc 2.35 or newer (Ubuntu 22.04 baseline) or Linux ARM64 with glibc 2.39 or newer (Ubuntu 24.04 baseline). The portable bundle and AppImage carry the standalone core, which presents in its own SDL window. Pause/step, speed, save states, live disc swap, video/input recording, guest memory and core-side screenshots reach the core through the local control channel. |
| **macOS** | macOS 12 or newer on Apple Silicon. Use the DMG or the portable archive; both bundle the core's Homebrew runtime dylibs. The core runs in its own SDL window; macOS Intel is not supported. |
| **CPU** | A modern x64 or ARM64 processor. QEMU TCG is CPU-intensive; faster single-core performance matters most. |
| **GPU** | An OpenGL-capable GPU with current drivers. Vulkan is offered only when the core build includes it. |
| **RAM** | 4 GB or more recommended. The emulated Xbox uses 64 MB (retail), 128 MB (debug kit) or 256 MB (experimental). |
| **Disk** | Space for the application, firmware, HDD image, cover cache and your disc images. Save states live inside the HDD image and need free space there. |

Release archives are **self-contained**. You do not need to install .NET to run
them. Building from source needs the .NET 11 SDK and the native toolchain
described in [Building from source](../development/building.md).

## Firmware and storage images

XGrid ships **no Microsoft firmware and no game data**. Supply your own legally
obtained files.

### Original Xbox

A normal Xbox launch requires all four console files. The disc is optional only
for booting the dashboard; playing a game also needs a disc image.

| Image | Typical file | Size | Required | Purpose |
| --- | --- | --- | --- | --- |
| **BIOS / flash ROM** | `Complex_4627.bin` | 256 KB, 512 KB or 1 MB | **Yes** | Retail Xbox BIOS. |
| **MCPX boot ROM** | `mcpx_1.0.bin` | 512 bytes | **Yes** | First-stage boot ROM for the retail boot chain. |
| **EEPROM** | `eeprom.bin` | 256 bytes | **Yes** | Console settings and EEPROM state. |
| **Hard-disk image** | `xbox_hdd.qcow2` or `.raw` | varies | **Yes** | Dashboard, game saves and save-state storage. |
| **Disc image** | `.iso`, `.xiso`, `.chd`, `.cci`, `.zar` | varies | For games | The game disc. |

XGrid validates that the MCPX ROM, BIOS, EEPROM and HDD paths resolve to files.
If a path is empty, XGrid first tries the file beside the emulator
(`mcpx_1.0.bin`, `eeprom.bin`, `xbox_hdd.qcow2`). Packaged releases do not
include them, so configure them explicitly in the first-run wizard or later in
**Settings → System**.

> **Firmware compatibility matters.** Use a matched, known-good Xbox firmware
> and HDD set. A mismatched BIOS, EEPROM or HDD image can prevent the console
> from booting, produce the wrong dashboard language, or fail to mount saves.

Keep **AV pack** at **HDTV**. VGA is available, but some titles do not produce a
picture with it; Metal Slug 5 is one known example. Switch back to HDTV if a
title stays black after the Xbox boot animation.

### Sega Chihiro

A Chihiro launch uses the Chihiro firmware and a game image instead of the Xbox
HDD, EEPROM and MCPX boot ROM. Put the five required firmware files in one
folder and select it in **Settings → System → Sega Chihiro**.

| File | Typical name | Size | Required | Purpose |
| --- | --- | --- | --- | --- |
| **Chihiro Xbox BIOS** | `chihiro_xbox_bios.bin` | 512 KB | **Yes** | Chihiro Xbox BIOS. |
| **Media-board flash** | `fpr21042_m29w160et.bin` | 2 MB | **Yes** | SEGABOOT media board. |
| **QC board EEPROM** | `ic10_g24lc64.bin` | 8 KB | **Yes** | QC board settings. |
| **Baseboard EEPROM** | `ic11_24lc024.bin` | 128 bytes | **Yes** | Cabinet settings and saves. |
| **SC board EEPROM** | `pc20_g24lc64.bin` | 8 KB | **Yes** | SC board settings. |
| **Network firmware** | `ver1305.bin` | 1 MiB | Optional | Network titles and linked cabinets. |
| **Game image** | a `.bin`, `.cue`, `.chd` or `.zip` | varies | **Yes** | Chihiro netboot or GD-ROM source. |

XGrid boots Chihiro **FATX `.bin` netboot images** and **direct GD-ROM
sources**. Choose **File → Open Chihiro GD-ROM...** for a cue/bin set, CHD, ZIP
or XBOXOG ISO; the primary core reads the source directly into the DIMM without
a converted cache. A GD-ROM needs the matching MAME key ZIP, asked for once.
The Settings converter remains available for standalone output. Without
`ver1305.bin`, network titles report
the older board version; MJ2/MJ3, OutRun 2 SP and Gundam need it. See the
[Sega Chihiro guide](../guides/chihiro.md) for setup, cabinet, light-gun and
linked-cabinet details.

## Disc images

| Format | Support | Notes |
| --- | --- | --- |
| **ISO / XISO** | Yes | Optimized XISO or full Redump; the game partition is mapped automatically. |
| **CHD** | Yes | Compressed MAME CHD; decoded on demand. |
| **CCI** | Yes | Single or split Cerbios/Repackinator image; decoded on demand. |
| **ZArchive (`.zar`)** | Yes | Entry form or file-tree form. |
| **Game folder (`default.xbe`)** | Yes | Extracted game; synthesized XDVDFS volume read from the host files. |
| **Chihiro `.bin`** | Yes | Sega Chihiro netboot image; not an Xbox disc. |
| **Chihiro `.cue`/`.chd`/`.zip`** | File menu | Mounted directly by **File → Open Chihiro GD-ROM...**; key needed for a GD-ROM. |
| **XBE** | Inspect only | A loose executable is not bootable on its own unless it is a game folder's `default.xbe`. |

See [Media formats](../guides/media.md).

## Controller

- **Keyboard** — always available; bindings are configurable.
- **Controllers** - supported for players 1-4. Windows, Linux and macOS use
  SDL3, which covers Xbox/XInput pads and DirectInput/HID PlayStation
  controllers; on Windows the shell falls back to native XInput if SDL3 cannot
  be loaded. The shell maps the pads and publishes all four ports to the core
  through its input sink. A Chihiro launch reads cabinet controls in the core.

A controller is optional. The default keyboard map is enough to reach the
dashboard and play.

## Network

XGrid works offline. The optional network features are the update check, the
cover catalog, usage statistics, bug reports, donation verification and
two- to four-console System Link network play through the lobby, plus the optional Xbox
Live through Insignia network profile on a normal launch. The automatic services
are best-effort and can be disabled; network play is used only when you host or
join a room and Insignia traffic is used only while its profile is selected. See
[Network play](../guides/network-play.md) and
[Insignia mode](../guides/insignia.md),
[Privacy and data](../legal/privacy.md) and
[Service endpoints](../reference/service-endpoints.md).

## Legal

- XGrid's own code is GPL-2.0-or-later.
- The core began from xemu 0.8.139 and QEMU and keeps their original notices; XGrid's core changes are GPL-2.0-or-later.
- You are responsible for the firmware and game images you use. The GPL does not
  grant rights to Microsoft's firmware or game content.

See [Licensing](../legal/licensing.md).

## Next step

Continue to [Installation](installation.md).
