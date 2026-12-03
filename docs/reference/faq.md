# Frequently asked questions

## What is XGrid?

A desktop Xbox emulator built around a **custom enhanced and patched core** with
a modern **Avalonia shell**. The core began as xemu 0.8.139 but is now maintained
as part of XGrid and evolves separately from the original xemu codebase.

## Is XGrid a fork of xemu?

It began as an in-tree xemu 0.8.139 core. It is now the **XGrid core**: maintained
in `xemu/`, enhanced in `xemu/xgrid-core/`, with the original edit provenance in
`xemu/xemu-patches/`. It is no longer a stock xemu checkout and is not obliged
to follow upstream releases one-for-one.

## What language is the emulator written in?

The **emulator core** is the native XGrid core, based on xemu/QEMU. The **shell** is
C#/Avalonia. The managed validation projects are a test oracle, not the product
path.

## Why is the emulator native?

The native core inherited from xemu/QEMU provides mature device emulation and
the performance the product needs. The shell is C#; the emulator is not.

## Does XGrid include BIOS files or games?

No. It ships no Microsoft firmware, EEPROMs, HDD images or game data. You must
supply your own legally obtained files.

## Which platforms are supported?

Windows 10/11 x64 and ARM64 have the full shell integration. The Linux x64 and
ARM64 archives/AppImages and the macOS Apple Silicon DMG bundle the standalone
core. The core opens its own game window on every platform. Save states,
pause/step, speed, disc swap and screenshots reach it through the local control
channel; video/input recording, instant replay and guest memory still need the
Windows in-process core.

## Can I record video or save an instant replay?

Yes, with in-process core hosting on Windows. Press `F9` to start or stop an
MP4 video recording (MJPEG AVI without x264) and `Ctrl+F9` to save the last
moments from the core's replay buffer. Files go to `<data>/recordings/`.
Recording includes the core's audio and needs the in-process core because
the shell never receives the picture. See
[Video recording and instant replay](../guides/recording.md).

Input recording is separate: **Emulation > Record Input...** captures the pad
stream, and **Replay Input...** applies it after you load a save state. See
[Input recording and replay](../guides/input-recording.md).

## How do I change the console region without editing the EEPROM?

Use **Settings > System > Console profile**. Auto region reads the game's XBE
certificate; otherwise pick North America, Japan or Europe, plus a language and
video standard. The core writes those fields into the configured `eeprom.bin`
and preserves its serial, MAC, HDD key and online key. The AV pack stays under
Graphics. See
[Configuration](configuration.md#eeprom-profile).

## Does it need .NET installed?

No for release archives; they are self-contained. Yes for building from source
(.NET 11 SDK).

## Why is there a donation banner?

XGrid is donationware. The banner stays under the toolbar until the donation
service confirms a completed donation for the email you used on the website. It
is hidden in fullscreen and cannot be dismissed without a confirmed donation.
See [Supporting XGrid](../guides/donations.md).

## Does donating unlock features?

No. Every feature is available without a donation. The banner is the only
difference, and it disappears after a confirmed donation.

## Which renderer should I use?

**OpenGL** is the safe default. **Vulkan** is offered only when the core build
includes it. **NULL** is headless and shows no picture.
development-only and is not offered in 0.4.0.

## Why is Vulkan missing?

The core was built without Vulkan dependencies. The build writes
`xgrid-core.json` with the compiled renderers, and the shell hides what the build
cannot start.

## What media formats work?

- ISO/XISO — direct; optimized XISO and full Redump images both boot.
- CHD — real-time decode, including full Redump CHDs.
- CCI — single or split, real-time LZ4 decode.
- ZAR — real-time decode for entry-form and file-tree archives.
- Chihiro `.bin` - netboot images; `.cue`, `.chd` and `.zip` through **File → Open Chihiro GD-ROM...**.
- XBE — inspection only.

See [Media formats](../guides/media.md).

## Do file-tree `.zar` archives work?

Yes. The core builds an XDVDFS volume in memory at open time and reads the files
from the compressed archive. Nothing is extracted. If a file name cannot be
represented in XDVDFS (Latin-1, up to 42 characters, no separators), the archive
is refused with the offending name.

## Can XGrid play Sega Chihiro games?

Yes, with **netboot `.bin` images** or **direct GD-ROM sources** and the Chihiro
firmware. Open **Settings → System → Sega Chihiro**, choose the folder with the
five firmware files, then launch a `.bin` from the Library. For a cue/bin set,
CHD, ZIP or XBOXOG ISO, use **File → Open Chihiro GD-ROM...**; the first launch
prepares and caches the FATX image. A GD-ROM needs its MAME key ZIP. Standalone
conversion remains in Settings and the CLI. See
[Sega Chihiro](../guides/chihiro.md).

## Can I use a split CCI set?

Yes. Open the first part (`game.1.cci`); the core discovers `game.2.cci` and the
later parts and stitches them at sector granularity. The library lists the set
once under `game`.

## Does XGrid stay open when the console powers off?

Yes, by default. **Settings → System → Session → Keep XGrid open after power
off** leaves the shell on the game library. Turn it off to close XGrid after a
normal shutdown; a core fault always stays open so the error is visible.

## Can XGrid resume where I left off?

Yes. Enable **Save state before power off** and
**Resume the saved session** under **Settings → System → Session**. XGrid writes
an automatic session snapshot and restores it when Power On / Off starts
the dashboard. Launching a game from the Library starts it fresh. The
dashboard may appear for about 12 seconds while the core finishes early boot.
A successful resume deletes both snapshot generations, so the next launch
starts from the current session instead of restoring the same state again.
The snapshot rotates between `xgrid-session` and `xgrid-session-backup`, so an
interrupted save leaves the previous state resumable. Enable **Autosave when
paused** or set an **Autosave interval** to refresh the snapshot during play
instead of only at power off.

## How do I choose the audio device?

Open **Settings → Audio**. The backend list comes from the core's compiled audio
drivers. For DirectSound, **Output device** lists the host playback devices; use
**Refresh** after plugging in a device. PulseAudio, PipeWire, ALSA, OSS, sndio
and JACK accept an optional device or server name. **Null (no output)** discards
audio and is used automatically by headless runs.

A saved DirectSound device that is no longer attached falls back to the system
default with a warning in **Activity**.

## Do save states work in the separate process?

Yes. The shell reaches the same snapshot store through the core's local control
channel on Windows, Linux and macOS. Video/input recording, instant replay and
guest memory access still need in-process hosting.

## Where are save states stored?

Inside the HDD image, as xemu/QEMU snapshots named `xgrid-slot-1` …
`xgrid-slot-4`, plus `xgrid-session` and `xgrid-session-backup` when automatic
save or resume is enabled. They are not files in the application folder.
Chihiro uses
`chihiro_snapshots.qcow2`.

## Where is `settings.json`?

In the per-user data folder:

- Windows: `%APPDATA%\XGrid\settings.json`
- Linux: `~/.config/XGrid/settings.json` (platform application-data folder)
- macOS: `~/Library/Application Support/XGrid/settings.json`

Override with `XGRID_FRONTEND_DATA_DIR` or `--data-dir`.

## Can I use my own xemu configuration?

No. XGrid generates a complete `xemu.toml` for every launch so a launch cannot
inherit stale state. Configure through the shell.

## Can I use a loose XBE?

It is listed for inspection but cannot boot on its own. Wrap it in an ISO, CHD,
CCI or ZAR.

## Does XGrid support netplay or multiple controllers?

The shell publishes up to four players (XInput on Windows, SDL3 on Linux X11;
Wayland and macOS use the core's SDL input), with keyboard on player 1. It also
supports **two-player Xbox System Link over the internet** through the lobby:
select a game, open **Emulation > Network Play...**, then host or join a room.
Both players need the same title and the Xbox dashboard network setting on
**Automatic**. It is not Xbox Live, and Chihiro linked cabinets use their own
direct-link settings. See [Network play](../guides/network-play.md).

## Can I swap discs while the console is running?

Yes. Use `Ctrl+O`, the toolbar **Open** button, or click another Library game.
`Ctrl+E` ejects. Both hosting modes support live disc changes through the core
control channel; if the channel is unavailable, power off before changing the
disc.

## How do I update?

At launch, the update dialog can download the package for your platform, verify
its published SHA-256 and open the installer or disk image. To update by hand,
keep your data folder, replace the application folder with the new release, and
start it. Save states live in the HDD image, so they survive.

## How do I verify a download?

Compare the archive hash with `SHA256SUMS-<rid>.txt` or the release page. See
[Installation](../getting-started/installation.md#verify-the-download).

## Where do I report bugs?

Use the [issue tracker](https://github.com/purelogiccode/XGrid/issues) for
emulation/UI bugs. For vulnerabilities, follow
[`SECURITY.md`](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md)
and use a private advisory.

## Is XGrid affiliated with Microsoft or xemu?

No. XGrid is an independent project. xemu and QEMU are credited in
[`THIRD_PARTY_NOTICES.md`](https://github.com/purelogiccode/XGrid/blob/master/THIRD_PARTY_NOTICES.md).
