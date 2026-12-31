# First boot

This walkthrough takes a fresh install to a running Xbox dashboard and then to a
game.

## 1. Start the shell

Launch `XGrid`. The Library page opens with the console
powered off. On a fresh install, a **first-run wizard** asks for the BIOS, MCPX
boot ROM, EEPROM and hard-disk images and an optional game folder.

- **Finish** saves the choices and closes the wizard.
- **Set up later** leaves everything for the Settings page.

If no BIOS is configured, the Library keeps showing a setup warning and the
Activity log explains what is missing.

## 2. Configure firmware and storage

Open **Settings → System**. The values below are the minimum for a normal retail
boot.

| Field | What to select |
| --- | --- |
| **BIOS image** | Your Xbox BIOS/flash ROM (required). |
| **MCPX boot ROM** | `mcpx_1.0.bin` (512 bytes). Empty looks beside the core. |
| **EEPROM image** | `eeprom.bin` (256 bytes). Empty looks beside the core. |
| **Hard-disk image** | Your Xbox HDD image (raw or qcow2). Empty looks beside the core. |
| **Default disc image** | Optional ISO/XISO, CHD, CCI or ZAR inserted at power-on when no game is selected. |
| **Guest memory** | 64 MB for a retail console, 128 MB for a debug kit, 256 MB for experimental use. |

Click **Save settings** at the top of the page (or press `Ctrl+S` while the
Settings page is open).

> **The core runs as a separate process.** Core-side screenshots, video/input
> recording and guest memory travel over the local control
> channel, as do save states, pause/step, speed and live disc changes. The core
> runs in its own process with its own window on every host.

## 3. Add your games

Open **Settings → Library → Add folder**, or use **View → Add library folder…**.
XGrid scans recursively for:

- `.iso` and `.xiso`
- `.chd`
- `.cci`
- `.zar`
- extracted game folders with `default.xbe` (listed once as **Folder**)
- `.bin` (Sega Chihiro netboot)
- `.xbe` (listed for inspection; not directly bootable unless it is a game folder's `default.xbe`)

The scan reads metadata only: names, sizes and extensions. It does not open the
disc, hash the image or decompress a CHD. A scan stops at 4,096 entries and skips
inaccessible folders.

## 4. Power on

Use **Emulation → Power On / Off**, or press `F5`.

- With no disc selected, XGrid boots the Xbox dashboard from the HDD image (for
  Core2, `xemu/hdd/Partition2/xboxdash.xbe` when its manifest lists
  `dashboard`).
- With a default disc configured, the disc is inserted at power-on.
- Launching a title from the Library boots that disc.

The status bar shows whether the console is running, the active renderer and the
current machine. The Activity page records the launch plan, RAM size, disc, audio
backend and any warning.

## 5. Launch a game

Open **Library**, find the title and double-click it (or select it and press
`Enter`).

If the console is already running, choosing another game **swaps the disc** into
the running machine through the core control channel. Use **Emulation → Power
On / Off** (`F5`) to restart instead, or `Ctrl+E` to eject.

Loose `.xbe` files outside a game folder are not launchable on their own. Use
the folder when the file is `default.xbe` beside the game data; otherwise wrap
it in an ISO, CHD, CCI or ZAR image.

## 6. Check the Activity log

**Activity** shows the session log: core start, renderer, RAM size, disc, audio
backend and failures. If a required firmware or storage file is missing, XGrid
refuses the launch, names the missing file in a toast and the status bar, opens
Settings instead of starting the core, and records the reason in the Activity
log.

Use **File → Open Config Folder** and **File → Open Screenshots Folder** to reach
the data files from the shell.

## Where files live

| Path | Contents |
| --- | --- |
| `<data>/settings.json` | Shell configuration. |
| `<data>/covers/` | Local cover art. |
| `<data>/covers-cache/` | Online catalog cache and downloaded covers (safe to delete). |
| `<data>/screenshots/` | `F8` captures. |
| `<data>/recordings/` | `F9` videos and `.xgin` input recordings. |
| `<data>/xemu/xemu.toml` | Generated core configuration for the current launch. |
| `<data>/xemu/xgrid.log` | Core log. |
| `<data>/xemu/audio.wav` | Audio capture when the WAV backend is selected. |

The HDD image and your game images stay wherever you put them. XGrid never
copies them into the data folder.

## Next steps

- [Game library](../guides/library.md) — folders, search, favorites and covers.
- [Playing games](../guides/playing-games.md) — pause, fast-forward, disc swap and
  screenshots.
- [Settings](../guides/settings.md) — every option explained.
- [Save states](../guides/save-states.md) — four slots and session resume.
- [Troubleshooting](../reference/troubleshooting.md) — if the console does not
  start.
