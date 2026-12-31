# Frequently asked questions

## What is XGrid?

A desktop Xbox emulator built around a **custom enhanced and patched core** with
a modern **Avalonia shell**. The core began as xemu 0.8.139 but is now maintained
as part of XGrid and evolves separately from the original xemu codebase.

## Is XGrid a fork of xemu?

It began as an in-tree xemu 0.8.139 core. It is now the **XGrid core**: maintained
in `core/`, enhanced in `core/xgrid-core/`, with the original edit provenance in
`core/xemu-patches/`. It is no longer a stock xemu checkout and is not obliged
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
pause/step, speed, disc swap, screenshots, video/input recording and guest
memory all reach it through the local control channel.

## Can I record video?

Yes, through the control channel. Press `F9` to start or stop an MP4 video
recording (MJPEG AVI without x264). Files go to `<data>/recordings/`.
Recording includes the core's audio; the core samples its own picture and the
shell never receives it. See [Video recording](../guides/recording.md).

Input recording is separate: **Emulation > Record Input...** captures the pad
stream, and **Replay Input...** applies it after you load a save state. See
[Input recording and replay](../guides/input-recording.md).

## How do I change the console region without editing the EEPROM?

Use **Settings > System > Console profile**. Auto region reads the game's XBE
certificate; otherwise pick North America, Japan or Europe, plus a language and
video standard. The profile also covers video flags (aspect, 480p, 720p, 1080i
and PAL-60), audio flags (stereo, mono, surround, AC-3 and DTS) and the DVD
region, with **Auto (keep EEPROM)** preserving values you do not choose. The
core writes those fields into the configured `eeprom.bin` and preserves its
serial, MAC, HDD key and online key. Individual titles can override the console
video flags under **Per-title settings**. The AV pack stays under Graphics. See
[Configuration](configuration.md#eeprom-profile).

## Does it need .NET installed?

No for release archives; they are self-contained. Yes for building from source
(.NET 11 SDK).

## Why is there a donation banner?

XGrid is donationware. The banner stays under the toolbar until the donation
service confirms a completed donation for the email you used on the website.
The **X** button closes it for the current run and it returns on the next
start; only a confirmed donation hides it permanently. It is also hidden in
fullscreen. See [Supporting XGrid](../guides/donations.md).

## Does donating unlock features?

No. Every feature is available without a donation. The banner is the only
difference, and it disappears after a confirmed donation.

## Which renderer should I use?

**OpenGL** is the safe default. **Vulkan** is offered only when the core build
includes it. **NULL** is headless and shows no picture.
development-only and is not offered in release cores.

## Why is Vulkan missing?

The core was built without Vulkan dependencies. The build writes
`xgrid-core.json` with the compiled renderers, and the shell hides what the build
cannot start.

## What media formats work?

- ISO/XISO — direct; optimized XISO and full Redump images both boot.
- CHD — real-time decode, including full Redump CHDs.
- CCI — single or split, real-time LZ4 decode.
- ZAR — real-time decode for entry-form and file-tree archives.
- Extracted game folder — a folder holding `default.xbe` and its files boots as
  a synthesized XDVDFS disc, read from the host files on demand.
- Chihiro `.bin` - netboot images; `.cue`, `.chd` and `.zip` through **File → Open Chihiro GD-ROM...**.
- XBE — inspection only unless it is a game folder's `default.xbe`.

See [Media formats](../guides/media.md).

## Do file-tree `.zar` archives work?

Yes. The core builds an XDVDFS volume in memory at open time and reads the files
from the compressed archive. Nothing is extracted. If a file name cannot be
represented in XDVDFS (Latin-1, up to 42 characters, no separators), the archive
is refused with the offending name.

## Can games use custom soundtracks?

Yes. Use **Hard drive > Import music...** to turn a host music folder into the
console's `E:\TDATA\FFFE0000\MUSIC\ST.DB` and WMA songs; games with built-in
custom-soundtrack support then list them like dashboard-ripped soundtracks.
Each subfolder becomes a soundtrack. ffmpeg converts MP3/WAV/FLAC/M4A/AAC/OGG/
Opus to the dashboard's WMA format, while existing WMA files can be copied
without it. See [Hard drive](../guides/hdd-manager.md).

## Can I run an extracted game folder?

Yes. Add the folder that holds `default.xbe` and the game files to the Library,
or open its `default.xbe`. The core synthesizes the XDVDFS volume in memory and
reads each file from the host folder on demand, so prepatched and homebrew
builds boot without repacking an ISO. The same XDVDFS name rules apply. Use a
game folder or wrap a loose executable that is not `default.xbe` in an image.

## Can XGrid play Sega Chihiro games?

Yes, with **netboot `.bin` images** or **direct GD-ROM sources** and the Chihiro
firmware. Open **Settings → System → Sega Chihiro**, choose the folder with the
five firmware files, then launch a `.bin` from the Library. For a cue/bin set,
CHD, ZIP or XBOXOG ISO, use **File → Open Chihiro GD-ROM...**; the primary core
reads the source directly into the DIMM without a converted cache. A GD-ROM
needs its MAME key ZIP. Standalone conversion remains in Settings and the CLI. See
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

## Do save states work?

Yes. The shell reaches the snapshot store through the core's local control
channel on Windows, Linux and macOS. Recording, input recording and guest
memory also use the same channel.

## Where are save states stored?

Inside the HDD image, as xemu/QEMU snapshots. Per-title quick slots are named
`xgrid-slot-<TITLEID>-1` to `-4`; the legacy `xgrid-slot-1` … `xgrid-slot-4`
names remain loadable. The automatic pair is `xgrid-session` and
`xgrid-session-backup`. Labels, previews and compatibility metadata live in
`xemu/xgrid-slots.json` and `xemu/save-state-previews/`. They are not files in
the application folder.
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

It is listed for inspection but cannot boot on its own. If it is a game folder's
`default.xbe`, use that folder; otherwise wrap it in an ISO, CHD, CCI or ZAR.

## Does XGrid support netplay or multiple controllers?

The shell publishes up to four players (SDL3 on Windows, Linux and macOS,
including DirectInput/HID PlayStation pads, with native XInput fallback on
Windows), with keyboard on player 1. It also
supports **two- to four-console Xbox System Link over the internet** through the lobby:
select a game, open **Emulation > Network Play...**, then host or join a room.
Every console needs the same title and the Xbox dashboard network setting on
**Automatic**. System Link rooms are not Xbox Live; for Xbox Live through the
community Insignia service select the **Xbox Live (Insignia)** network profile
under **Settings → Network** and launch the title normally (System Link and
Insignia are mutually exclusive per launch). Chihiro linked cabinets use their
own direct-link settings. See [Network play](../guides/network-play.md) and
[Insignia mode](../guides/insignia.md).

## Can I swap discs while the console is running?

Yes. Use `Ctrl+O`, the toolbar **Open** button, or click another Library game.
`Ctrl+E` ejects while the core supports live disc control. Live disc changes
go through the core control channel; if the channel is unavailable, power off
before changing the disc. Both the primary core and Core2 (manifest feature
`disc-swap`) support live swap and eject; Core2 performs the change in place at
the guest CPU's pause point. A core whose manifest omits `disc-swap` restarts
with the chosen image, and a playlist change keeps the playlist position and
play session.

## How do I update?

At launch, the update dialog can download the package for your platform, verify
its published size and SHA-256, then **Install now** (restart after exit), **Install
on restart** (next exit) or open the verified package manually. To update by
hand, keep your data folder, replace the application folder with the new release,
and start it. Save states live in the HDD image, so they survive.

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
