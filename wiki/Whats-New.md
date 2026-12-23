# What's new in XGrid 0.8.1

XGrid 0.8.1 is a maintenance release for the 0.8 line. It completes the
first-run firmware setup, validates required files before a launch and updates
the shipped defaults.

## Highlights

- **First-run MCPX setup** - the wizard asks for the 512-byte MCPX boot ROM
  (`mcpx_1.0.bin`) alongside the BIOS, EEPROM and hard-disk images, with path
  validation and localized placeholders.
- **Launch preflight** - missing required firmware or storage files refuse the
  launch before the core starts, name the missing file in a toast, the status
  bar and the Activity log, and open Settings.
- **640x480 default resolution** - fresh configurations use the native window
  size across shell, headless and render-test settings.
- **Frame skip on by default** - missed presentation deadlines are dropped by
  default when an effective frame-rate limit is set.
- **Session-dismissible donation banner** - the **X** button closes it for the
  current run; it returns on the next start until a donation is confirmed.
- **Packaging fix** - `scripts/package.ps1` now parses its stale-output filter
  under Windows PowerShell.

See the [0.8.1 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.8.1.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

## Upgrade notes

- Existing `settings.json` files keep explicitly saved `StartupSize` and
  `FrameSkip` values; select **640x480** and enable **Skip missed frames** in
  Settings to adopt the new defaults, or use a fresh data folder.
- Existing firmware, library, save-state and patch paths are preserved.
- A dismissed donation banner is not saved and returns after restarting XGrid
  until a donation is confirmed.

## XGrid 0.8.0

XGrid 0.8.0 is the eighth alpha release. It brings NV2A accuracy and
fast-forward pacing up to date, adds the TAS studio, memory and cheat
workbench, offline hard-drive manager, four-console System Link rooms,
hardware video recording, signed recommended-settings patch catalog and staged
update apply with rollback, and hardens the media, updater and shell paths.

### Highlights

- **Core and display** - ported xemu 0.8.141 NV2A updates (OpenGL/Vulkan logic
  ops, YB16YA16 formats, degenerate primitives, PGRAPH vertex-shader constants,
  Vulkan occlusion queries); implemented clip rectangles, depth clipping,
  CLAMP_OGL, border-texture adjustment and PVIDEO overlay 1/SIZE_IN; fixed DVD
  authentication and cold-RAM dashboard title resolution; added 1x/4x/8x
  fast-forward with clock continuity and APU pacing, decoded-block media
  caching/read-ahead, auto frame limiting, incremental scans, extended
  diagnostics and opt-in RenderDoc capture.
- **TAS studio and recording** - edit `.xgin` timelines with markers, frame
  scrubbing, rerecord splicing, segment export, a core-drawn input display and
  deterministic RAM/frame-hash replay verification. Recording adds hardware
  H.264/AV1 backends alongside the MJPEG AVI fallback.
- **Memory and cheats** - guest-RAM hex viewer, exact/changed value scans,
  UTF-8/UTF-16LE text scans, watch list, confirmed freeze toggles and per-title
  cheat files with patch-format import/export. Guest memory never maps MMIO or
  device registers.
- **Hard drive manager** - offline raw/qcow2 Xbox HDD browsing and verified
  transactional FATX edits across C/E/F/G/X/Y/Z with `.bak` backups, restore,
  folder install, rename/delete and cache clearing.
- **Network play and comfort** - two- to four-console System Link rooms with
  room slots, readiness, local-player counts, direct NAT punching, host-star
  UDP relay fallback and two-cabinet Chihiro TCP links; couch controller
  navigation and a handheld preset.
- **Updates and patches** - staged update apply through a detached helper,
  startup handshake, automatic rollback and isolated user-data restoration;
  signed patch catalog with recommended per-title settings and one-click undo;
  bounded downloads, enforced stream timeouts and scoped GitHub tokens.
- **Reliability** - thread-safe netplay transport and bounded signaling,
  atomic input-recording saves, non-blocking headless press scheduling, FATX
  geometry alignment, ZArchive overflow checks, Chihiro CUE path confinement
  and archive quotas, sanitized XBE/GDB scripts, bounded disc title-id reads
  and stricter qcow2 backing/layout validation.

See the [0.8.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.8.0.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

### Upgrade notes

- Library, play-history, save-state, patch-catalog and update state files are
  versioned and migrate on first open; existing settings and play time are
  preserved.
- Signed patch-catalog entries, cheat files, input profiles and per-title
  overrides are optional; titles without them keep the global settings.
- Staged updates live under `%LOCALAPPDATA%\XGrid\updates` (the platform local
  application-data folder on Linux and macOS), with the helper started after
  the shell exits.
- Chihiro save states created before 0.7.0 remain rejected because the JVS
  buffer layout changed in 0.7.0.
- The render gallery is a render smoke test, not a playability rating.
