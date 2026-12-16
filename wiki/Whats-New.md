# What's new in XGrid 0.7.0

XGrid 0.7.0 is the seventh alpha release. It turns the library into a curated
collection, adds per-title control over settings, input, save states and
patches, and ships Insignia mode, comfort features, signed update manifests,
headless scripted input and the first full render-gallery regression gate.

## Highlights

- **Library management** - collections, notes and hidden/completed/broken flags,
  custom titles and covers, a game information panel, render-test badges with
  optional hover previews, expanded filters and sorts, multi-select batch
  actions, desktop and Start-menu shortcuts, and keyboard navigation. Curated
  state is versioned in `library-state.json`.
- **Play history** - a dedicated page records each completed session with its
  title, start and end time, duration and faulted result in `play-history.json`,
  separately from per-game play time.
- **Per-title control** - nullable overrides over global settings with
  inherit/reset and effective-settings comparison; per-title input profiles and
  an input test panel; per-title save-state slots with previews, labels, a
  manager and a boot-with policy; and a patch manager with per-patch toggles,
  apply order and conflict explanations.
- **Insignia mode** - **Settings → Network** can select the Xbox Live (Insignia)
  profile, which configures the core NAT with a guest DNS override. The page
  includes an account link, a DHCP/DNS/TCP connectivity test and a **Live**
  badge for supported titles, with a warning when System Link overrides
  Insignia. See [Insignia mode](Insignia).
- **Comfort and integrations** - auto-pause when the game is minimized or
  unfocused, a configurable shortcut map with core-window forwarding, an
  optional tray icon, opt-in Discord Rich Presence (with
  `XGRID_DISCORD_CLIENT_ID` set to a numeric Discord application id), a Steam
  shortcut writer with backup, and Dark/Light/System themes with 75%-150% UI
  scale.
- **Diagnostics** - core-fault reports attach native core diagnostics; the
  core-drawn overlay adds frame-time/frame-rate graphs, style controls and host
  CPU/thread load; Activity gains filters, export and a host-load header; Game
  info shows a per-title shader-cache panel.
- **Headless scripted input and captures** - `--screenshot-frame` captures at
  guest flip counts, and `--press`, `--press-frame`, `--press-hold-ms` and
  `--press-pad` script timed or guest-frame button presses. See
  [Headless and CLI](Headless).
- **Signed updates** - releases can publish an ECDSA P-256 signed update
  manifest with per-package signatures; the shell and `XGrid.Cli` verify
  signature, channel, version, skip list, downgrade guard and package SHA-256
  before a verified download. Nothing installs silently. See
  [Updating XGrid](Updating).
- **Compatibility and core** - the published render gallery covers 1,057 CHDs
  (1,031 render, 26 not render, 0 pending); the 954-title baseline has 2 fixes
  and **0 code regressions**. Core changes include texture-bounds handling, DSP
  interpreter fixes, a headless DXGI fallback, dsp56300 1.0.0 and libchdr
  updates, Vulkan swapchain idle-wait recreation, display colour on Vulkan
  readbacks, asynchronous recording capture-ring leases and macOS portable
  runtime dylib bundling.

## Upgrade notes

- Library state is versioned and migrates on first open; existing favorites,
  play time and settings are preserved.
- Per-title overrides, save-state slots, input profiles and patches are optional;
  titles without them keep the global settings.
- Update preferences, verified packages and the skipped version live in the
  platform local application-data folder under `XGrid/updates`.
- Chihiro save states created before 0.7.0 are rejected because the JVS
  buffers in the snapshot layout changed.
- The render gallery is a render smoke test, not a playability rating.

## Downloads

The Windows portable bundle and installer include `XGrid.Cli.exe` beside
`XGrid.exe`. Windows installers are per-user and unsigned unless signing secrets
are configured; the macOS application is ad-hoc signed and not notarized.

See the [0.7.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.7.0.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).
