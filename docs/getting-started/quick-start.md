# Quick start

This page takes you from a downloaded archive to a running Xbox game with the
fewest steps. The detailed versions are
[Installation](installation.md) and [First boot](first-boot.md).

## Before you begin

You need:

- a Windows 10/11 x64/ARM64, Linux x64/ARM64, or Apple Silicon Mac;
- your own legally obtained Xbox **BIOS**, **MCPX boot ROM**, **EEPROM** and
  **hard-disk image**;
- at least one game image (ISO/XISO, CHD, CCI or ZArchive) or an extracted
  game folder with `default.xbe`, or the HDD dashboard is enough to start.

XGrid ships no firmware or game data. The current 0.10.0 Windows and Linux
x64/ARM64 packages include the emulator; the macOS DMG includes a native Apple
Silicon core. Windows users can choose the installer or the portable zip.

## 1. Download and extract

Download the package for your platform from the
[releases page](https://github.com/purelogiccode/XGrid/releases). Windows users
can run the per-user installer; the archives and DMG are portable. If no
package is published yet, build the tree with
[Building from source](../development/building.md).

| Platform | Run |
| --- | --- |
| Windows x64/ARM64 | Installer, or `XGrid.exe` from the portable zip |
| Linux archive | `./XGrid` |
| Linux AppImage | `chmod +x XGrid-linux-*.AppImage`, then run it |
| macOS Apple Silicon | Open the DMG and drag XGrid to Applications |

Keep the extracted folder together. The packaged core lives under `core/xgrid/`.

## 2. Finish the first-run wizard

On a fresh install, XGrid opens a setup wizard. Choose:

- **BIOS image** — required (256 KB or 512 KB);
- **MCPX boot ROM** — required 512-byte `mcpx_1.0.bin`;
- **EEPROM** — `eeprom.bin` (optional if it sits beside the core);
- **Hard disk** — raw or qcow2 HDD image;
- **Games folder** — optional; you can add folders later.

Click **Finish**. If you choose **Set up later**, configure the same files in
**Settings → System** before powering on. If `mcpx_1.0.bin` is not beside the
core, set **MCPX boot ROM** here or later in Settings too.

> If XGrid cannot find a required file at launch, it refuses the launch, names
> the missing file, opens Settings and records the reason in the Activity log.

## 3. Add your games

Open **Settings → Library → Add folder**, or use **View → Add library folder…**.
XGrid scans recursively for `.iso`, `.xiso`, `.chd`, `.cci`, `.zar`, extracted
game folders with `default.xbe`, `.bin` (Chihiro) and `.xbe` (inspection only
outside a game folder).

The scan reads file metadata, not disc contents. A library is capped at 4,096
entries per scan; add another root if your collection is larger.

## 4. Play

- To boot the dashboard: use **Emulation → Power On / Off** (or press `F5`).
- To play a disc: open **Library**, then double-click a tile or select it and
  press `Enter`.

The first launch of a title resolves its XBE title ID, so the title can pick up
its per-title override, favorite state and play time. Later scans reuse the
cached ID.

If the console is already running, choosing another game inserts the new disc
instead of rebooting. Live disc changes go through the core control channel.
Press `Ctrl+E` to eject, or `F5` to power off.

## 5. Learn the essentials

| Key | Action |
| --- | --- |
| `F5` | Power on / off |
| `P` | Pause / resume |
| `F10` | Step one frame while paused |
| `F6` / `F7` | Quick save / quick load |
| `F8` | Screenshot |
| `F9` | Start or stop recording |
| `F11` | Fullscreen on the running game's window, or the shell when idle |
| `Space` | Cycle fast-forward 4× → 8× → normal |
| `Ctrl+O` / `Ctrl+E` | Open or swap a disc / eject |
| `Esc` | Pause and leave shell fullscreen; stop the game; close XGrid |

See [Keyboard shortcuts](../reference/shortcuts.md) and
[Controllers and input](../guides/input.md).

## If something does not work

1. Open **Activity** and read the last error.
2. Confirm the BIOS, MCPX, EEPROM and HDD paths exist.
3. Confirm the core is present under `core/xgrid/`.
4. Read [Troubleshooting](../reference/troubleshooting.md).

## Next steps

- [Game library](../guides/library.md) — folders, covers, favorites and search.
- [Playing games](../guides/playing-games.md) — pause, fast-forward, disc swap
  and screenshots.
- [Settings](../guides/settings.md) — every option explained.
- [Media formats](../guides/media.md) — what files XGrid can read.
