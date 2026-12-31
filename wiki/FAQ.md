# FAQ

## What is XGrid?

A custom enhanced and patched core that began as **xemu 0.8.139**, now evolving
separately, with a modern **Avalonia desktop shell**.

## Does it include BIOS files or games?

No. Supply your own legally obtained firmware, HDD image and game images.

## Which platforms work?

Windows 10/11 x64 and ARM64 have installers and full integration. Linux x64
and ARM64 ship the standalone core in their own window, with AppImages. macOS
Apple Silicon ships a DMG with a native core in its own window.

## Can I record video?

Yes. The core records video in its own process.
**F9** starts or stops an MP4 video recording (MJPEG AVI without x264). Files
go to `<data>/recordings/` and include the core's mixed audio. See
[Video recording](Recording).

Input recording is separate: **Emulation > Record Input...** captures the pad
stream, and **Replay Input...** applies it after you load a save state. See
[Input recording and replay](Input-Recording).

## How do I change the console region without editing the EEPROM?

Use **Settings → System → Console profile**. Auto region reads the game's XBE
certificate; otherwise pick North America, Japan or Europe, plus a language and
video standard. The profile also covers video flags (aspect, 480p, 720p, 1080i
and PAL-60), audio flags (stereo, mono, surround, AC-3 and DTS) and the DVD
region, with **Auto (keep EEPROM)** preserving values you do not choose.
Individual titles can override the console video flags under **Per-title
settings**. The core writes those fields into the configured `eeprom.bin` and
keeps the serial, MAC, HDD key and online key. The AV pack remains under
Graphics.

## Does it need .NET?

No for release archives; they are self-contained. Yes for source builds (.NET 11
SDK).

## Which renderer should I use?

**OpenGL** is the safe default. Vulkan is offered only when the core was built with it. Null is headless.

## Which media formats work?

ISO/XISO (optimized or Redump), CHD, CCI (single or split), ZArchive (entry or
file tree), extracted game folders with `default.xbe`, Chihiro `.bin`, and
raw/qcow2 HDD. A loose XBE outside a game folder is inspection only.

## Do file-tree ZAR archives work?

Yes. The core synthesizes an XDVDFS volume in memory. Names must be Latin-1, up
to 42 characters, without separators.

## Can games use custom soundtracks?

Yes. **Hard drive > Import music...** builds the console's `MUSIC\ST.DB` and
WMA song files on `E:` from a host music folder; each subfolder becomes a
soundtrack. ffmpeg converts MP3/WAV/FLAC and other formats to the dashboard's
WMA format, while existing WMA files can be copied without it. Games with
built-in custom-soundtrack support then list the soundtracks. See
[Hard drive](Hard-Drive).

## Can I run an extracted game folder?

Yes. Add the folder holding `default.xbe` and the game files to the Library, or
open its `default.xbe` with **File > Open Disc...**. The core synthesizes the
XDVDFS disc in memory and reads the files in place, so prepatched and homebrew
builds boot without repacking an ISO. The same Latin-1, 42-character name rules
apply, and symlinks are skipped.

## Can I play Chihiro games?

Yes, with netboot `.bin` images or direct GD-ROM sources and the Chihiro
firmware. Use **File → Open Chihiro GD-ROM...** for a cue/bin set, CHD, ZIP or
XBOXOG ISO; the primary core reads the source directly into the DIMM without a
converted cache. A GD-ROM needs its MAME key ZIP. Standalone conversion remains
in Settings and the CLI.

## Can I use a split CCI set?

Yes. Open the first part (`game.1.cci`); the core discovers the rest.

## Does XGrid stay open after power off?

Yes by default. Turn off **Keep XGrid open after power off** to close after a
normal shutdown. A faulted core stays open.

## Can it resume where I left off?

Yes. Enable **Save state before power off** and **Resume the saved session**.
**Autosave when paused** or an **Autosave interval** refreshes the snapshot
during play. The automatic state rotates between `xgrid-session` and
`xgrid-session-backup`, so an interrupted save leaves the previous state
resumable. A successful resume deletes both generations so they are not
restored twice. Launching a game from the Library starts fresh.

## Do save states work?

Yes. The shell reaches the snapshot store through the core's local control
channel. Video/input recording and guest memory also use that channel.

## Where are save states stored?

Inside the qcow2 HDD image, or in `xbox_snapshots.qcow2` when the HDD is raw or
read-only. Per-title quick slots are named `xgrid-slot-<TITLEID>-1` to `-4`;
the legacy `xgrid-slot-1` to `-4` names remain loadable. The automatic pair is
`xgrid-session` and `xgrid-session-backup`. Chihiro uses
`chihiro_snapshots.qcow2`. Labels, previews and compatibility metadata live in
`xemu/xgrid-slots.json` and `xemu/save-state-previews/`.

## Where is `settings.json`?

Windows: `%APPDATA%\XGrid\settings.json`. Linux: `~/.config/XGrid/settings.json`.
macOS: `~/Library/Application Support/XGrid/settings.json`. Override with
`XGRID_FRONTEND_DATA_DIR` or `--data-dir`.

## Can I use my own xemu.toml?

No. XGrid generates a complete file for every launch. Configure through the
shell.

## Can I swap discs while running?

Yes. `Ctrl+O` opens/swaps, `Ctrl+E` ejects while the core supports live disc
control. Live disc changes use the core control channel; if the channel is
unavailable, power off first. Both the primary core and Core2 (manifest feature
`disc-swap`) support live swap and eject; Core2 changes the disc in place at
the guest CPU's pause point. A core whose manifest omits `disc-swap` restarts
with the chosen image, and a playlist change keeps the playlist position and
play session.

## Does it support multiple controllers or netplay?

Up to four players are supported (SDL3 on Windows, Linux and macOS, including
DirectInput/HID PlayStation pads, with native XInput fallback on Windows;
mapped by the shell), with keyboard on player 1.
Up to four XGrid instances can also host or join an Xbox System Link room over
the internet through **Emulation > Network Play...**. Every console needs the
same game and the dashboard network setting on **Automatic**. It is not Xbox Live.
See [Network play](Network-Play).

## How do I update?

XGrid checks the latest GitHub release at most once per day. The update dialog
can download the package for your platform and verify its published size and
SHA-256; then **Install now** restarts into the update, **Install on restart**
queues it for the next exit, or you can open the verified package manually.
**Skip this version** hides one release,
and **Settings → Updates** has the channel, **Check now** and the download state.
To update by hand, keep your data folder, replace the application folder, and
start it. Save states live in the HDD image or `xbox_snapshots.qcow2` and
survive. See [Updating](Updating).

## Is XGrid affiliated with Microsoft or xemu?

No. It is an independent project. xemu and QEMU are credited in
`THIRD_PARTY_NOTICES.md`.

Full FAQ: [FAQ](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/faq.md).
