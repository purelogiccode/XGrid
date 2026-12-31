# Getting started

## Requirements

- Windows 10/11 x64/ARM64, Linux x64 (glibc 2.35+) or Linux ARM64 (glibc 2.39+), or Apple Silicon macOS.
- An OpenGL-capable GPU with current drivers.
- Your own legally obtained Xbox firmware. A normal Xbox launch needs all four:
  - BIOS/flash ROM (`Complex_4627.bin`, 256 KB, 512 KB or 1 MB) - required;
  - MCPX boot ROM (`mcpx_1.0.bin`, 512 bytes) - required;
  - EEPROM (`eeprom.bin`, 256 bytes) - required;
  - HDD image (raw or qcow2) - required.
- A disc image for games: ISO/XISO (optimized or full Redump), CHD, CCI,
  ZArchive (entry form or file tree) or an extracted game folder with
  `default.xbe`. Optional only if you just want the dashboard.
- For Sega Chihiro, its own firmware folder:
  - `chihiro_xbox_bios.bin` (512 KB) - required;
  - `fpr21042_m29w160et.bin` (2 MB) - required;
  - `ic10_g24lc64.bin` (8 KB), `ic11_24lc024.bin` (128 bytes) and
    `pc20_g24lc64.bin` (8 KB) - required;
  - `ver1305.bin` (1 MiB) - optional network firmware;
  - a game `.bin` netboot image (128-1024 MiB), or a cue/bin, CHD, ZIP or
    XBOXOG ISO launched through **File → Open Chihiro GD-ROM...**.
- Keep **AV pack** at **HDTV**. VGA can leave some titles black; switch back to
  HDTV if a game does not appear after the boot animation.

## Install

1. Download the release archive. The **Windows and Linux x64/ARM64** packages,
   the **macOS DMG** and the macOS portable archive include the emulator; on
   macOS the Homebrew runtime dylibs are bundled too. Windows users can use the
   per-user installer or the portable zip.
2. Extract it anywhere. The application is portable.
3. Run `XGrid` (installer, `./XGrid`, or the macOS app).

Release archives are self-contained; no .NET runtime is needed. Verify the
published SHA-256 checksum before running.

> The binaries are unsigned by default. Windows SmartScreen may warn; the
> release notes state when a build carries an Authenticode signature. On macOS,
> clear quarantine with
> `xattr -dr com.apple.quarantine /path/to/XGrid`.

## Updates

XGrid checks the latest GitHub release at most once per day and shows a prompt
when a newer version is published. **Download update** verifies the published
size and SHA-256; **Install now** applies it after the shell and core exit and
restarts, **Install on restart** queues it for the next exit, and the verified
package can still be opened manually. Nothing installs without your choice.
Choose **Skip this version** to hide one release, or change the channel and run
**Check now** in **Settings → Updates**. The command line has the same check,
download and verification under `XGrid.Cli update`.

## First boot

On a fresh install, a first-run wizard opens and asks for the BIOS, MCPX boot
ROM, EEPROM and hard-disk images plus an optional game folder. **Finish** saves
them; **Set up later** leaves everything for Settings.

The same fields stay available in **Settings → System**:

1. Set **BIOS image**, **MCPX boot ROM**, **EEPROM image** and **Hard-disk
   image**.
2. Leave **Guest memory** at 64 MB for a retail console (128 MB debug kit, 256 MB experimental).
3. Click **Save settings**.
4. Open **Settings → Library** and add your game folders.
5. Open **Library** and double-click a game tile (or press **Enter**).
7. To boot the dashboard without a disc, use **Emulation → Power On / Off**
   (or press **F5**). With Core2 selected, the dashboard comes from
   `<data>/xemu/hdd/Partition2/xboxdash.xbe` when its manifest lists
   `dashboard`.

## Where files live

| Path | Contents |
| --- | --- |
| `<data>/settings.json` | Shell configuration. |
| `<data>/xemu/xemu.toml` | Generated core configuration. |
| `<data>/xemu/xgrid.log` | Core log. |
| `<data>/xemu/audio.wav` | WAV capture. |
| `<data>/screenshots/` | F8 captures. |
| `<data>/recordings/` | F9 videos and `.xgin` input recordings. |
| `<data>/covers/` | Local cover art. |
| `%LOCALAPPDATA%\XGrid\updates\` | Update state and verified packages (platform local-app-data). |

Default data folders:

- Windows: `%APPDATA%\XGrid\`
- Linux: `~/.config/XGrid/` (platform application-data folder)
- macOS: `~/Library/Application Support/XGrid/`

Set `XGRID_FRONTEND_DATA_DIR` or `--data-dir` to override.

## Next

- [Settings](Settings)
- [Game library](Game-Library)
- [Playing games](Playing-Games)
- [Save states](Save-States)
- [Troubleshooting](Troubleshooting)

Full guide: [Quick start](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/quick-start.md)
and [First boot](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/first-boot.md).
