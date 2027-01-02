# Configuration

XGrid keeps its own settings, generates a fresh core configuration for every
launch, and stores save states inside the machine's storage. Nothing in the
application folder is modified at runtime.

## Data folder

| Platform | Default |
| --- | --- |
| Windows | `%APPDATA%\XGrid\` |
| Linux | the platform application-data folder (usually `~/.config/XGrid/`) |
| macOS | `~/Library/Application Support/XGrid/` |

Override it with:

```text
XGRID_FRONTEND_DATA_DIR=/path/to/folder
```

or with `--data-dir <path>` for one session. This is useful for portable installs
and automated tests.

## Command line

Switches are case-insensitive and accept either `--name value` or
`--name=value`. A recognized switch with a bad value stops the run with exit code
`2`; an unrecognized argument is passed through unchanged for Avalonia and the
platform.

| Argument | Meaning |
| --- | --- |
| `--autostart` | Power on the console as soon as the shell is ready. |
| `-fullscreen`, `--fullscreen`, `-f` | Start the launched game fullscreen when a console powers on; otherwise open the shell fullscreen. |
| `--disc <path>` | Insert this ISO/XISO, CHD, CCI or ZAR image, or a Chihiro netboot `.bin`, and power on. |
| `--core <path>` | Use this emulator binary for the session (explicit core selection). |
| `--data-dir <path>` | Use this shell data folder for the session. |
| `--bios <path>` | Flash ROM image for the session. |
| `--mcpx <path>` | 512-byte MCPX boot ROM for the session. |
| `--eeprom <path>` | 256-byte EEPROM image for the session. |
| `--hdd <path>` | Raw or qcow2 hard-disk image for the session. |
| `--renderer <name>` | `AUTO`, `OPENGL`, `VULKAN` or `NULL`. |
| `--scale <1-8>` | Internal surface scale. |
| `--filtering <mode>` | Core texture filtering: `linear` or `nearest`. |
| `--filter <mode>` | Presentation filter: `nearest`, `bilinear`, `scanline`, `crt`, `sharp-bilinear`, `crt-curved`, `bicubic`, `lanczos`, `scale2x`, `crt-slot`, `crt-shadow`, `cas` or `fsr`. |
| `--aspect <mode>` | `native`, `auto`, `4x3` (or `4:3`) or `16x9` (or `16:9`). |
| `--fit <mode>` | `center`, `scale` or `stretch`. |
| `--ram <64\|128\|256>` | Guest RAM in megabytes; 256 is experimental. |
| `--cpu-clock <mode>` | CPU clock cap: `off` (uncapped), `stock` (733 MHz) or `boost` (1.4 GHz). Shell session override; the core setting is `[perf] cpu_clock`. |
| `--audio <backend>` | `auto`, `wasapi`, `dsound`, `pa`, `alsa`, `jack`, `pipewire`, `oss`, `sndio`, `sdl`, `coreaudio`, `none` or `wav`. |
| `--audio-device <id>` | Backend-specific output device. DirectSound uses a device GUID, WASAPI an endpoint ID; the other backends use their device/server name. |
| `--headless` | Run without the shell window; see [Command line and headless](../guides/headless.md). |
| `--benchmark` | Headless benchmark run; 600 frames when no other limit is set. |
| `--seconds <n>` | Headless wall-clock limit (60 when no frame or guest-frame limit is set; 1–86400). |
| `--frames <n>` | Stop a headless run after `n` published frames (1–100,000,000). |
| `--guest-frames <n>` | Pause and stop a headless run after `n` guest flips (1–100,000,000). |
| `--screenshot <path>` | Capture the final headless frame as a PNG through the core's screenshot path. |
| `--screenshot-at <seconds>` | Capture extra PNGs at comma-separated elapsed seconds; writes `<base>-<seconds>s.png` from the `--screenshot` base path and stops after the last capture. |
| `--press-at <seconds>` | Press A once at this headless elapsed second (1-86400); useful for the dashboard's disc launch. |
| `--gdb` | Open the QEMU gdbstub in a headless run. |
| `--gdb-port <n>` | gdbstub TCP port (1-65535, default 1234); implies `--gdb`. |
| `--gdb-wait` | Start the guest paused for a debugger (`-S`); implies `--gdb`. |
| `--gdb-remote` | Listen on all interfaces instead of loopback; implies `--gdb`. |
| `--summary <path>` | Write the headless JSON report to this path. |
| `-h`, `--help`, `-?` | Print the command-line reference. |
| `--version` | Print the application version. |

`AUTO` uses Vulkan when the core lists it and the last Vulkan launch for the
host opened. A failed launch is remembered in `renderer-state.json`, so AUTO
stays on OpenGL until Vulkan is selected explicitly and succeeds.

A positional argument that ends in `.iso`, `.xiso`, `.chd`, `.cci`, `.zar` or
`.bin` is treated as `--disc` and implies `--autostart`:

```text
XGrid.exe -f "D:\Games\Halo.iso"
```

`-f` follows the picture. With a disc or `--autostart`, the core's own game
window starts fullscreen and the shell stays windowed behind it; without an
autostart the shell opens fullscreen. It is a session override of the
**Start fullscreen** graphics setting and is never saved.

An unquoted disc path that a launcher split at spaces is reassembled before it
is inserted.

Use `--` to stop parsing; every following argument is passed to Avalonia
unchanged. Command-line overrides apply to the current session only. They are
never written into `settings.json`, and they win over per-title overrides.

### Headless runs

`--headless` boots the core without the Avalonia window and without presenting a
picture. The core still renders off-screen. The primary core publishes the full
`XGDS` shared section; Core2 keeps its hidden window and publishes the
counters-only header and frame counter. Headless runs use the null audio sink
unless `--audio` explicitly selects another backend.

`--seconds`, `--frames`, `--guest-frames`, `--screenshot`, `--summary` and
`--benchmark` select headless mode on their own. Without a limit, a normal
headless run stops after 60 seconds and a benchmark run stops after 600 frames.
A frame or guest-frame limit without a time limit runs until that many frames
or guest flips, so combine both when the guest might never reach the limit.
`Ctrl+C` also stops it cleanly.

```text
XGrid.exe --headless --seconds 30 --disc "D:\Games\Halo.iso"
```

The console output and JSON report are documented in
[Command line and headless](../guides/headless.md). For scripted batches over
many titles, core-captured screenshots and a gallery report, use
`XGrid.Cli.exe test --out <dir> --folder <games>`; see the
[scripted render tests](../guides/headless.md#scripted-render-tests) section.
To benchmark each title on both cores and write the better core as its
per-title default, use `XGrid.Cli.exe core-select --out <dir> --folder <games>
--apply`; see
[automatic core selection](../guides/headless.md#automatic-core-selection).
Exit codes are:

| Code | Meaning |
| --- | --- |
| `0` | Clean run. |
| `1` | Core failure, or the requested summary or screenshot could not be written. |
| `2` | Configuration or media validation failed. |
| `3` | The core ran but published no frames. |

## Files

```text
<data>/
  settings.json          shell configuration
  settings.json.bak      previous file after a corrupt load
  settings.json.newer    file from a newer schema, kept for a newer XGrid
  screenshots/           F8 captures
  recordings/            F9 videos
  covers/                local game cover art
  covers-cache/          online catalog and downloaded covers (safe to delete)
  patches/               user-supplied per-title JSON patches
    catalog/             optional signed patch catalog (manifest + verified patches)
  mods/                  user-supplied community mods (.ips/.JMP/mod.txt + files/)
  cheats/                per-title cheats (<TITLEID>.json) and scripted cheats
  trainers/              user-supplied Xbox console trainers (<TITLEID>/*.etm|*.xbtf)
  texture-packs/         user-supplied PNG/DDS replacement texture packs
    <TITLEID>/           <pack-folder>/<hash>.png|.dds, pack.json and selected.json
  texture-dumps/         canonical RGBA texture dumps written by the core
    <TITLEID>/           <hash>.png dumped for pack authoring
  xemu/
    xemu.toml            generated core configuration
    xgrid-trainers.txt   primary-core trainer selection for the current launch
    xgrid-texture-packs.txt  enabled texture pack folders for the current launch
    xgrid.log             core log
    xgrid-session.json   session sidecar: current generation and compatibility
    xgrid-slots.json     per-title save-state sidecar: title, store, preview and label
    xgrid-slots.corrupt.json  preserved copy when the slot sidecar cannot be read
    xgrid-patches.json   per-patch enable toggles
    xgrid-patch-catalog.json  enabled catalog entries and undo records
    xgrid-crash.json     crash marker and consecutive-exit count
    audio.wav            WAV capture, when selected
    save-state-previews/ bounded PNG previews copied from core screenshots
    shader-cache/        per-title OpenGL and Vulkan caches (safe to delete)
    hle/                 Core2 HLE/shader caches and scratch data
    hdd/                 Core2 memfs hard disk (Partition0..2, eeprom.bin, eeprom.mac, imported notes)
    mu/                  Core2 memory-unit working folders (written back on eject/exit)
    savestates/          Core2 save states
    shaders/             Core2 librashader preset lookup folder
    xbox_snapshots.qcow2  Xbox snapshot store, when the HDD is raw/read-only
    chihiro_snapshots.qcow2  Chihiro snapshot store, when used
```

A headless run writes its report only where `--summary` points and its capture
only where `--screenshot` points; no file is created by default.

### `settings.json`

The shell writes indented JSON. The main fields are:

| Field | Meaning |
| --- | --- |
| `SchemaVersion` | Settings schema written by this build. A newer schema is backed up and not loaded. |
| `BiosPath` | BIOS/flash ROM image. Also supplies the certificate key for re-signing imported saves when paired with the MCPX 1.0 boot ROM. |
| `McpxRomPath` | 512-byte MCPX boot ROM. |
| `EepromPath` | 256-byte EEPROM image. The core updates its region, language, video standard, video flags, audio flags and DVD region in place; save/content import reads its hard-disk key and MAC address. |
| `Eeprom` | Console profile: region, language, video standard, video flags, audio flags and DVD region. Automatic choices are resolved or left to preserve the EEPROM before launch. |
| `HddPath` | Raw or qcow2 HDD image. Also opened offline by the [Hard drive](../guides/hdd-manager.md) page for browsing, FATX edits and save/content import. |
| `DvdPath` | Default disc image, Chihiro GD-ROM source or netboot `.bin`. |
| `Chihiro` | Chihiro switch, firmware directory, GD-ROM key paths, cabinet, pointer, card, JVS and link settings. |
| `Developer` | QEMU gdbstub switch, port, start-paused and remote-access opt-in, plus the XBE and symbol paths for the gdb script builder. |
| `RamMb` | 64, 128 or 256 experimental (a Chihiro launch is forced to 128). |
| `SkipBootAnimation` | Skip the full Xbox boot animation. |
| `HardFpu` | Use hardware-accelerated FPU emulation (default `true`). |
| `CacheShaders` | Cache compiled shaders to disk (default `true`). |
| `CpuClock` | Optional CPU clock cap: `off` (uncapped, default), `stock` (733 MHz) or `boost` (1.4 GHz). Caps guest instruction issue; guest timers, TSC and the reported CPU frequency stay unchanged. Applies on the next launch; Core2 requires its manifest's `cpu-clock` feature. |
| `MediaReadahead` | Disc read-ahead level: 0-4, default 2. On the primary core it is the number of decoded CHD/CCI/ZArchive blocks prefetched; Core2 maps 0 to read-ahead off and 1-4 to an 8/16/24/32 MiB xbased read-ahead window when its manifest lists `media-readahead`, and also applies the level to its shared ZArchive decoded-block cache. |
| `ShowFpsOverlay` | Draw the core-side frame-rate overlay. Applies live. |
| `ShowDiagnosticOverlay` | Draw the core-side diagnostics overlay. Applies live. |
| `ShowStatsOverlay` | Draw the core-side 5DO-style stats overlay. Applies live. |
| `ShowInputOverlay` | Draw the core-side four-pad input display overlay. Applies live. |
| `OverlayPosition` | Overlay corner: `0` top-left, `1` top-right, `2` bottom-left, `3` bottom-right. Applies live. |
| `OverlayScale` | Overlay glyph scale: `0` automatic, `1` to `4` fixed. Applies live. |
| `OverlayOpacity` | Overlay background opacity percentage, 20-100. Applies live. |
| `OverlayDetail` | `0` compact, `1` standard (frame-time graph), `2` full (both graphs). Applies live. |
| `OverlayUpdateMilliseconds` | Minimum overlay rebuild interval, 100-2000 ms. Applies live. |
| `OverlayMargin` | Distance from the picture edge, 0-96 pixels. Applies live. |
| `PowerOnAtStartup` | Power on automatically when the shell opens. |
| `StayOpenAfterPowerOff` | Keep the shell open on the game library after a normal shutdown. |
| `SaveStateOnExit` | Write the automatic session snapshot before stopping the console. |
| `ResumeStateOnStart` | Restore the automatic session snapshot when Power On / Off starts the dashboard. A successful restore deletes both session generations. |
| `AutoSaveStateOnPause` | Write the automatic session snapshot when the console pauses. |
| `AutoSaveStateIntervalMinutes` | Write the automatic session snapshot every N minutes while the console runs; 0 disables the timer. Values are clamped to 0-120. |
| `ApplyPatches` | Apply enabled, conflict-free user-supplied and verified signed-catalog patches after a game starts. Per-file toggles live in `xemu/xgrid-patches.json`; the Patches page's Apply now still works when this is off. |
| `Filter` | `nearest`, `bilinear`, `scanline`, `crt`, `sharp-bilinear`, `crt-curved`, `bicubic`, `lanczos`, `scale2x`, `crt-slot`, `crt-shadow`, `cas` or `fsr`. |
| `Graphics` | Renderer, preferred Vulkan GPU, scale, filtering, anisotropic filtering, FXAA, downsampling, shader preset, parameters and librashader runtime path, overscan, per-edge crop, window, aspect, fit, AV pack. |
| `Recording` | Recording frame rate, video quality and encoder preference (`auto`, `hardware`, `software`, `nvenc`, `amf`, `qsv`, `videotoolbox` or `av1`). |
| `Audio` | Backend key, output device, WASAPI latency, DSP, JIT, HRTF, 5.1 surround, volume and worker count. |
| `Communicator` | Xbox Live Communicator: expansion slot (`-1` detached, `0..7` player-major), microphone/earpiece enable switches and 0-200% gain percentages. |
| `Input` | Keyboard, gamepad and mouse button maps, player-to-controller-slot assignments, per-port emulated controller types (`ControllerKinds`: `gamepad`, `controller_s`, `steering_wheel`, `light_gun` or `steel_battalion`), dead zones, trigger threshold, inversion, stick swap, Nintendo face layout (`SwapFaceButtons`), square stick gates (`LeftStickSquare`/`RightStickSquare`), mouse stick (`MouseStick`: `off`, `left` or `right`) and `MouseSensitivityPercent` (10-400). |
| `MemoryCards` | Eight memory-unit image paths, player-major: player 1 slots A and B first. Empty entries leave the slot unused. The primary core restores them through the generated `xemu.toml`; Core2 receives them as `--mu PLAYER:SLOT:PATH` options when its manifest lists `memory-units`. |
| `Accent` | Accent palette key. |
| `Language` | UI locale code, or `system` for the host locale. |
| `CoreSelection` | Default core: `primary` (xemu-lineage `xgrid`), `secondary` (xbased Core2), `explicit` (use `XemuCorePath`) or legacy `auto` (explicit path when set, otherwise primary). |
| `XemuCorePath` | Explicit core executable for `CoreSelection` `explicit` (or legacy `auto` with a path), or empty. |
| `LibraryFolders` | Folders scanned by the Library; their XBE certificates also supply per-title keys when imported saves are re-signed. |
| `LibraryGridView` | `true` for tiles, `false` for the detailed list. |
| `LibraryIconSize` | Tile width in pixels (128-384). |
| `CouchLayout` | `true` for the big-picture Library with large cover cards and the short action menu. |
| `LibraryPlatformFilter` | `0` all platforms, `1` Xbox only, `2` Chihiro only. |
| `LibraryHoverPreviews` | `true` to show the static lazy render-test screenshot or custom-cover preview on pointer hover. |
| `LibraryFavorites` | Favorite keys: `title:XXXXXXXX` or image path. |
| `LibraryPlayState` | Accumulated seconds, last-played UTC time and launch count per key. |
| `LibraryTitleIds` | Cached XBE title IDs keyed by image path, populated on launch. |
| `Covers` | Local cover folder, online toggle, automatic download, catalog URL, fuzzy matching, annotation stripping and fuzzy threshold. |
| `Netplay` | Lobby URL, display name and transport (`auto`, `direct` or `relay`) for Xbox System Link rooms and the Chihiro cabinet-link room. |
| `Network` | Per-launch network profile (`default`, `insignia` or `lan`), the Insignia primary/secondary IPv4 resolvers, the pcap adapter name and the semicolon-separated NAT port-forward rules (`host:guest:protocol`). Invalid addresses fall back to the defaults and malformed rules are dropped. |
| `RecentGames` | Recently launched titles (path, title and UTC time), newest first, up to 10. |
| `TitleOverrides` | Per-title overrides keyed by `title:XXXXXXXX` or image path. Each row is a nullable delta: per-title `Core` (`xgrid` or `xbased`; null inherits `CoreSelection`), RAM, `CpuClock` (`off`, `stock` or `boost`), presentation filter, an expanded `Graphics` object, an optional `VideoFlags` object (video aspect plus 480p, 720p, 1080i and PAL-60 flags) and an optional `Input` profile. The original `Renderer` and `Filtering` members are read from older files and migrated into `Graphics`. When Core2 changes the running program in place, the matched title's live-tunable fields (input profile, filter, frame-rate limit/skip, colour, geometry, crop, aspect ratio, fit, exclusive fullscreen, anisotropy, FXAA, downsampling, shader preset/parameters, presentation mode, Vertical sync and HDR when the manifest lists them) are applied to the running core and the global values return with the dashboard; launch-only fields still need a direct launch. |
| `DonationEmail` | Optional email used to recognize a donation; stored locally and sent only to the donation check. |
| `HasDonated` | `true` after the donation service confirms a completed donation; hides the banner permanently. Closing the banner with its X button is per-run and is not saved. |
| `DonationLastCheckedUtc` | Last successful or attempted donation check, in UTC. |

Collections, notes, hidden/completed/broken flags, custom titles, custom cover
paths, date added and the saved library filters are stored separately in
`library-state.json`; that file has its own schema version and corrupt-file
backup. See [Data folders](data-folders.md).

Invalid values are repaired on load: RAM is 64, 128 or 256, scale is 1-8, unknown
renderers fall back to OpenGL, unknown filters fall back to nearest, unknown
network profiles fall back to `default`, invalid resolver addresses fall back to
the Insignia defaults, unknown EEPROM profile keys fall back to `auto`, and empty
override keys or rows are dropped. A per-title delta is repaired the same way:
null still means inherit, invalid enum values become null, and numeric values
are clamped to the ranges above. Cover options are clamped to the supported
fuzzy range and the catalog URL is normalized to a `catalog.json` URL. Favorite
and play-state keys are canonicalized; title-ID keys are rebuilt from their
parsed value and path keys are made absolute.

A corrupt settings file is moved to `settings.json.bak` and defaults are used.
A file from a newer schema is moved to `settings.json.newer` and is not loaded.

Per-title texture pack selection is separate from `settings.json`: each title's
`texture-packs/<TITLEID>/selected.json` records its enabled pack folder names
(sorted) and the `dump` switch; see [Texture packs](../guides/texture-packs.md).

### Generated `xemu.toml`

The shell never reads a user-edited core configuration. Every launch writes a
complete file, so two launches cannot inherit each other's state.

| Section | Keys |
| --- | --- |
| `[general]` | `show_welcome`, `skip_boot_anim`, `screenshot_dir`, `shader_cache_dir` |
| `[general.updates]` | `check = false` |
| `[display]` | `renderer`, `filtering` |
| `[display.quality]` | `surface_scale`, `fxaa`, `downsample`, `aniso`, `shader_preset`, `shader_preset_params` (the preset keys are omitted when empty) |
| `[display.vulkan]` | `preferred_physical_device` when a preferred Vulkan GPU is configured |
| `[display.color]` | `brightness`, `contrast`, `saturation`, `gamma` |
| `[display.geometry]` | `integer_scale`, `overscan`, `cropl`, `cropr`, `cropt`, `cropb` |
| `[display.window]` | `startup_size`, `last_width`, `last_height`, `vsync`, `fullscreen_on_startup`, `fullscreen_exclusive` |
| `[display.ui]` | `show_menubar`, `show_notifications`, `fit`, `aspect_ratio` |
| `[perf]` | `hard_fpu`, `cache_shaders`, `cpu_clock` (`off`, `stock` or `boost`) |
| `[input.bindings]` | `port1 = 'keyboard'` when the shell supplies the pad, plus `portN_driver` selecting each port's XID device (`usb-xbox-gamepad`, `usb-xbox-gamepad-s`, `usb-xbox-wheel`, `usb-xbox-lightgun` or `usb-xbox-steel-battalion`). |
| `[input.peripherals.portN]` | `peripheral_type_0/1` and `peripheral_param_0/1` for each of the four controller ports; type `1` is a memory unit and type `2` is an Xbox Live Communicator headset. |
| `[audio]` | `use_dsp`, `use_dsp_jit`, `hrtf`, `surround`, `volume_limit` |
| `[audio.vp]` | `num_workers` |
| `[audio.xblc]` | `microphone`, `microphone_gain`, `earpiece`, `earpiece_gain` for the headset, with gains from 0 to 2. |
| `[sys]` | `default_machine`, `mem_limit`, `avpack` |
| `[sys.eeprom]` | `region`, `language`, `video_standard`, `video_aspect`, `video_480p`, `video_720p`, `video_1080i`, `video_pal60`, `audio_mode`, `audio_ac3`, `audio_dts`, `dvd_region` |
| `[sys.files]` | `bootrom_path`, `flashrom_path`, `eeprom_path`, `hdd_path`, `hdd_format`, `dvd_path`, `snapshot_store_path` |
| `[chihiro.roms]` | Chihiro only: BIOS, media board, board EEPROMs, optional network firmware, the direct GD-ROM key archive (`disc_key_path`) and the Chihiro `snapshot_store_path` |
| `[chihiro.card_reader]` | Chihiro only: enable and card-file paths |
| `[chihiro.jvs]` | Chihiro only: profile and cabinet keys |
| `[chihiro.jvs_p2]` | Chihiro only: player-2 gun keys |
| `[chihiro.gamepad]` | Chihiro only: player pad selection, dead zone, trigger threshold and cabinet button map |
| `[chihiro.settings]` | Chihiro only: free play, region, DIMM, board type, force feedback, pointers |
| `[chihiro.link]` | Chihiro only: linked-cabinet settings. An online room overrides the host/port/cabinet values for that launch only. |
| `[net]` | Network play, Insignia, LAN adapter or NAT port forwards: `enable = true` with `backend = 'udp'` (System Link), `backend = 'pcap'` (LAN adapter) or `backend = 'nat'` (Insignia and NAT port forwards) |
| `[net.udp]` | Network play only: loopback `bind_addr` for the core and `remote_addr` for the bridge |
| `[net.pcap]` | LAN adapter profile: `netif = '\\Device\\NPF_{...}'` host adapter name |
| `[net.nat]` | NAT profiles: optional `dns = '46.101.64.175'` guest-visible resolver for Insignia; the core forwards DNS to it directly instead of the host resolver |
| `[[net.nat.forward_ports]]` | NAT profiles: one table per rule with `host`, `guest` and `protocol = 'tcp'` or `'udp'` |

`shader_cache_dir` selects the per-title cache folder. The folder is
`title-XXXXXXXX-<timestamp>-<size>` when the XBE certificate is readable,
`<disc-name>-<hash>` when it is not, and `dashboard` without a disc. OpenGL
writes its `shader_cache_list` and `shaders/` there; Vulkan writes
`vulkan-cache/` below it. The shell trims the oldest files when the combined
`shader-cache/` tree and Core2's `hle/hle_spirv`, `hle/hle_spirv-vk11`,
`hle/hle_pipeline_cache`, `hle/hle_pipelines` and legacy
`hle/hle_pipeline_cache.bin` cache files exceed 2 GiB, stopping at 80%;
unrelated `hle/` scratch files are left alone. Core2 maps **Cache shaders to
disk** to xbased's `prebuild=` option.

The `[input.peripherals.*]` sections are written only when at least one memory
card or the Xbox Live Communicator is configured. The primary core attaches
those devices when it binds the controller for each port; Core2 receives the
same card paths as `--mu PLAYER:SLOT:PATH` launch arguments and changes cards
through `XMU` over the local control channel. A slot holds either a card or the
headset, and validation refuses a launch that configures both in one slot. A
Core2 manifest without `memory-units` drops saved card paths from the launch
(keeping them in `settings.json` for the primary core). The headset audio
section is always written and applies on the next launch. See
[Memory cards and save data](../guides/memory-cards.md) and
[Audio](../guides/audio.md#xbox-live-communicator-headset).

`mem_limit` is the core's string enum (`'64'`, `'128'` or experimental
`'256'`). `default_machine` is
`'xbox'` or `'chihiro'`; a Chihiro launch also writes the `[chihiro.*]` sections.
When network play is active, `[net]` replaces the core's NAT with a loopback UDP
Ethernet tunnel; the shell's bridge supplies DHCP (`10.77.0.100` or
`10.77.0.101`), ARP and the gateway, and relays frames through the lobby. When
the **Xbox Live (Insignia)** profile is selected for a normal Xbox launch,
`[net]` enables the core NAT (`backend = 'nat'`) and `[net.nat] dns` gives the
guest DHCP DNS server; the core disables slirp's host-resolver interception so
queries reach that resolver directly. System Link and Insignia are mutually
exclusive per launch; a System Link launch writes the UDP tunnel and omits the
Insignia DNS override.

Runtime selections resolve in a fixed order: launch arguments
(`-xgrid-config key=value`, repeatable), the command layer, the
environment, the generated TOML and then built-in defaults. The presentation filter, colour adjustments, integer scaling, signed
overscan, per-edge crop, FXAA, downsampling, host anisotropy, shader preset and
preset parameters read `display.filtering`, `display.color.*`,
`display.geometry.*` and `display.quality.*` from the TOML;
the frame-rate limit, frame skip and overlays have no TOML key and fall back to
the environment or the default. The frame-rate limit accepts `-1` or `auto`
(Auto: resolve from the active display refresh), `0` (unlimited) or `1..1000`
through `present.fps-limit`, `XGRID_FPS_LIMIT` or `DISPLAY FPS`. `CONFIG` on
the loopback control
channel returns the effective values as JSON with the winning source, and the
core emits one `config` event per setting. String settings use the same layers
and appear in the JSON `strings` array: `present.preset` (`XGRID_PRESET`,
`display.quality.shader_preset`) is the Vulkan `.slangp` preset path, and
`present.preset-params` (`XGRID_PRESET_PARAMS`,
`display.quality.shader_preset_params`) is its semicolon-separated
`name=value` tuning text. The limits are 511 UTF-8 bytes for the path and 4095
for the parameters. `CONFIG SET present.preset=...` and
`CONFIG RESET present.preset` (and the `-params` key) work like the integer
settings; `DISPLAY PRESET [base64]` and `DISPLAY PRESET-PARAMS [base64]` set
the command layer, with an empty value disabling the preset or restoring the
preset defaults.

Core2 compiles the same settings resolver. Its launch flags seed the base
configuration layer (reported with source `toml` for schema compatibility; Core2
has no TOML file), environment variables apply above it, and `CONFIG SET` plus
the `DISPLAY` commands update the command layer. All presentation settings are
reported by Core2's `CONFIG` JSON and applied live where the presenter supports
it; `present.sink-mode` remains a launch-only setting.

The presentation filter, frame-rate limit, frame-skip choice, overlays and host
audio selection can also be selected through the `DISPLAY` and `AUDIO` commands
over the control channel, or through the `XGRID_PRESENT_FILTER`,
`XGRID_FPS_LIMIT`, `XGRID_FRAME_SKIP`, `XGRID_FPS_OVERLAY`,
`XGRID_DIAGNOSTIC_OVERLAY`, `XGRID_STATS_OVERLAY`, `XGRID_CROP_LEFT`,
`XGRID_CROP_RIGHT`, `XGRID_CROP_TOP`, `XGRID_CROP_BOTTOM`, `XGRID_ANISOTROPY`,
`XGRID_FXAA`, `XGRID_DOWNSAMPLE`, `XGRID_PRESET`, `XGRID_PRESET_PARAMS`,
`XGRID_OVERLAY_POSITION`,
`XGRID_OVERLAY_SCALE`, `XGRID_OVERLAY_OPACITY`, `XGRID_OVERLAY_DETAIL`,
`XGRID_OVERLAY_INTERVAL`, `XGRID_OVERLAY_MARGIN` environment variables at launch. `DISPLAY STATS-OVERLAY
0|1` and the `present.stats-overlay` runtime setting toggle the 5DO-style stats
overlay.

The overlay style is also a runtime setting: `present.overlay-position`,
`present.overlay-scale`, `present.overlay-opacity`, `present.overlay-detail`,
`present.overlay-interval` and `present.overlay-margin` can be set with
`CONFIG SET key=value` or the `DISPLAY OVERLAY-POSITION`,
`DISPLAY OVERLAY-SCALE`, `DISPLAY OVERLAY-OPACITY`, `DISPLAY OVERLAY-DETAIL`,
`DISPLAY OVERLAY-INTERVAL` and `DISPLAY OVERLAY-MARGIN` control lines. They
apply on the next presented frame.

The presentation-only keys `present.mode`, `present.hdr-mode`,
`present.paper-white`, `present.peak-white` and `present.tone-map` are launch
options rather than `xemu.toml` keys. The shell passes the primary core's
initial `present.mode` through `XGRID_PRESENT_MODE` so a live `CONFIG SET
present.mode` command-layer change can override it; the HDR keys use
`-xgrid-config`. `present.mode` selects the Vulkan swapchain mode, and
`present.hdr-mode` selects the HDR output: `0` off, `1` HDR10 or `2` scRGB.
The paper and peak white levels are nits. `present.tone-map` selects `clip`
(highlights clip at peak white) or `soft` (highlights roll off smoothly below
peak white). The older `present.hdr` boolean is still accepted as an alias for
HDR10. HDR falls back to the other HDR format or to SDR when the surface does
not list a matching format. Both cores accept `present.mode` through `CONFIG
SET` while a title runs and apply it live; Core2 also accepts the HDR keys live
when its manifest lists `present-mode-advanced` and `hdr` (the primary core
keeps HDR launch-only).

### Vulkan debug overrides

Two developer-only string keys under `[display.vulkan]` disable detected
Vulkan capabilities or change driver workarounds for one run:

```toml
[display.vulkan]
debug_caps = '-gpl,-swizzle'
debug_quirks = '+no_interp'
```

The shell never writes these keys. Set them in a configuration passed to a
directly launched core with `-config_path`, or use the
`XGRID_VK_DEBUG_CAPS` and `XGRID_VK_DEBUG_QUIRKS` environment variables; a
non-empty environment value overrides the TOML value. They are read once when
the Vulkan device is created. Unknown or malformed tokens are logged and
ignored. The accepted capability and quirk names, fallback behavior and log
lines are listed in [Developer mode](../guides/developer-mode.md#vulkan-debug-capability-and-quirk-overrides).

### Core capability manifest

`xgrid-core.json` beside the core reports the compiled backends:

```json
{
  "core": "xgrid",
  "version": "0.8.139",
  "build": "0123456789ab",
  "renderers": ["OPENGL", "VULKAN", "NULL"],
  "audioDrivers": ["wasapi", "dsound", "none"]
}
```

The shell uses it to identify the selected core (`xgrid` or `xbased`), read its
features, and filter renderer, audio and capability-gated controls. A missing or
malformed manifest means "unknown"; the shell keeps the configured choice and
the core may fall back. Settings and per-title tuning read the manifest of the
resolved core, so choosing Core2 restricts renderer choices to what Core2
reports and hides controls for features Core2 does not list. Primary `xgrid`
manifests predate the `features` list and keep the full primary capability set.
Shell-side feature keys that Core2 can add as support lands include
`save-states`, `disc-swap`, `dashboard`, `guest-memory`, `memory-units`, `cheats`, `mods`,
`trainers`, `texture-packs`, `recording`, `input-recording`, `tas`, `frame-hash`, `xemu-firmware`,
`xemu-hdd`, `chihiro`, `hdr`, `present-mode-advanced`, `present-aspect-fit`, `exclusive-fullscreen`, `exclusive-fullscreen-live`,
`frame-rate-limit`, `frame-skip`, `overlay-diagnostics`, `overlay-stats`,
`overlay-input`, `overlay-style`, `vulkan-device`, `shader-runtime`,
`audio-dsp-options`, `audio-voice-workers`, `audio-wav`, `audio-device`, `audio-reopen`,
`audio-volume`, `soft-fpu`,
`cpu-clock`, `network-lan`, `network-lan-udp`, `network-port-forward`, `network-system-link`, `gdbstub`,
`console-profile`, `headless`, `media`, `media-readahead` and `ram-256`.
`network-lan-udp` lists Core2's LAN profile over xbased's UDP broadcast
backend (`net=lan`), distinct from the primary core's pcap `network-lan`
profile. `headless` lists a core
that supports headless, benchmark and scripted runs through the display sink;
the primary `xgrid` core is assumed to support it, and Core2 lists it when its
counters-only `XGRID_DISPLAY_SHM` sink is available. A Core2 manifest without it
is rejected before launch with a clear unsupported-core message. `network-nat` also enables the Insignia DNS
profile on Core2. `media` lists the machine-less `MEDIA PROBE`/`MEDIA BROWSE`
service (ISO/XISO, CHD, CCI, ZArchive, extracted folders and loose `.xbe`). `overlay-diagnostics`, `overlay-stats`, `overlay-input` and
`overlay-style` list Core2's own `DISPLAY` overlay commands and style options,
drawn through xbased's overlay API with the counters Core2 tracks.
`input-recording`, `tas` and `frame-hash` list Core2's `.xgin` input
recorder/replayer (`INPUT` commands), the TAS studio timeline/rerecord flow and
`FRAME HASH`; Core2 records its own manifest version and build in recording
headers, so recordings are not interchangeable with the primary core. The built
Core2 manifest currently advertises `playback`, `present`, `input`, `stats`,
`stats-basic`, `events`, `diagnostics`, `screenshots`, `controller-kinds`,
`network-nat`, `network-lan-udp`, `network-port-forward`, `network-system-link`, `headless`, `save-states`,
`guest-memory`, `cheats`, `mods`, `trainers`, `texture-packs`,
`recording`, `input-recording`, `tas`, `frame-hash`, `audio-wav`,
`audio-voice-workers`, `audio-device`, `audio-reopen`, `audio-volume`, `frame-rate-limit`, `frame-skip`,
`media`, `vulkan-device`, `shader-runtime`, `present-mode-advanced`, `present-aspect-fit`,
`exclusive-fullscreen`, `exclusive-fullscreen-live`, `overlay-diagnostics`, `overlay-stats`,
`overlay-input`, `overlay-style`, `console-profile`, `hdr`, `memory-units`,
`cpu-clock`, `media-readahead`, `disc-swap` and `dashboard`.
`trainers` lists the shell's Xbox console trainer support on Core2: the launch
planner passes each armed `.etm`/`.xbtf` file as
`xcheat=<path>|<states>` to xbased's native loader, and a manifest without the
feature launches without trainers (the primary core reads the selection from
`xgrid-trainers.txt` and injects it into the in-memory executable overlay).
`texture-packs` lists the shared PNG/DDS replacement texture support on Core2:
the shell writes enabled pack folders to `xgrid-texture-packs.txt`, sets
`XGRID_TEXTURE_PACKS_FILE` and optionally `XGRID_TEXTURE_DUMP_DIR`, and Core2's
HLE texture upload substitutes canonical RGBA8 replacements and mip chains;
Core2 also accepts standalone `--texture-packs FILE` and `--texture-dump-dir
DIR` host options. The primary core uses the same module through its OpenGL
and Vulkan NV2A texture paths; a manifest without `texture-packs` launches
without pack files or dump output.
`recording` lists
Core2's MJPEG AVI video recorder with 48 kHz stereo PCM audio through the
`RECORD` commands (patches 0018 and 0019). `vulkan-device` lists Core2's
`--vulkan-device NAME` launch option and xbased's exact-name Vulkan physical
device selection (patch 0009); `shader-runtime` lists Core2's custom
`XGRID_LIBRASHADER` librashader runtime path support (patch 0020);
`present-mode-advanced` lists Core2's `--present-mode
auto|vsync|mailbox|immediate|vrr` mapping to xbased's swapchain present modes
(patch 0022); `present-aspect-fit` lists live `DISPLAY ASPECT` aspect-ratio and
fit-mode changes; `hdr` lists Core2's `--hdr-mode off|hdr10|scrg`,
`--paper-white N`, `--peak-white N` and `--tone-map clip|soft` HDR output with
SDR fallback and SDR-identical captures (patch 0024); `memory-units` lists
Core2's eight-slot FATX memory-unit support (`--mu PLAYER:SLOT:PATH`, runtime
`XMU` attach/detach/status/path, patch 0025); `cpu-clock` lists Core2's
`--cpu-clock off|stock|boost` instruction-issue cap at 733 MHz or 1.4 GHz
(patch 0026), with the same 1.45-cycles-per-instruction timing model as the
primary core; `media-readahead` lists Core2's `--media-readahead 0..4` mapping
to xbased's disc-cache read-ahead window in 8 MiB steps at levels 1-4 (default
2 = 16 MiB, 0 off, patch 0027), matching the shell's **Disc read-ahead**
setting; `exclusive-fullscreen` lists Core2's `--fullscreen-exclusive`
mode switch through SDL with borderless fallback, and `exclusive-fullscreen-live`
lists live `WINDOW EXCLUSIVE` preference changes; `network-port-forward` lists
Core2's `hostfwd=HOST:GUEST:PROTO` NAT port-forward support (patch 0021, up to 32 rules);
`network-system-link` lists Core2's `net=udp` tunnel backend (`udpbind=` and
`udpremote=`, patch 0023) used by the shell's System Link bridge;
`console-profile` lists Core2's console-profile
options (patch 0010); `audio-wav` lists Core2's `--audio-wav PATH` WAV capture
backend (patch 0015); `audio-voice-workers` lists Core2's `--voice-workers N`
mapping to xbased's voice-processor `workers=` option (patch 0016);
`audio-device` lists Core2's `--audio-device NAME` SDL playback device
selection (patch 0017); `audio-reopen` lists rebuilding the running SDL output
stream on the selected device (or clearing it back to the system default)
through `AUDIO REOPEN` and SDL device add/remove events (patch 0039);
`audio-volume` lists live `AUDIO VOLUME 0..1` output gain changes;
`disc-swap` lists Core2's live `DISC LOAD`/`DISC EJECT`
support at the guest CPU's pause point (patch 0037), replacing the restart
fallback when omitted; `dashboard` lists Core2's dashboard boot without a disc
(`--dashboard none`, xbased's `dash` option) and in-process handling of guest
relaunches and returns to the dashboard (patch 0038). A Core2 manifest without
`dashboard` still requires a disc image or game folder for a launch.

## Environment variables

| Variable | Effect |
| --- | --- |
| `XGRID_FRONTEND_DATA_DIR` | Override the shell data folder (equivalent to `--data-dir`). |
| `XGRID_FFMPEG` | Explicit `ffmpeg` executable used by **Hard drive > Import music...** for custom-soundtrack WMA conversion; otherwise `ffmpeg` is looked up beside XGrid and on `PATH`. |
| `XGRID_CORE` | Override the core executable path. `XGRID_XEMU_CORE` is accepted as a legacy alias. |
| `XGRID_DISPLAY_SHM` | Display sink name (set by the shell for the core process; named file mapping on Windows, POSIX shared memory on Unix). |
| `XGRID_INPUT_SHM` | Input sink name or shared-memory file path (set by the shell for the core process). |
| `XGRID_CONTROL_FILE` | File that receives the core's loopback control port. |
| `XGRID_CONTROL_TOKEN` | Per-launch token the shell uses to authenticate to the control channel. |
| `XGRID_PRESENT_FILTER` | Initial presentation filter for the core (`nearest`, `bilinear`, `scanline`, `crt`, `sharp-bilinear`, `crt-curved`, `bicubic`, `lanczos`, `scale2x`, `crt-slot`, `crt-shadow`, `cas`, `fsr`). |
| `XGRID_FPS_OVERLAY` | `1` starts with the core-drawn frame-rate overlay. |
| `XGRID_DIAGNOSTIC_OVERLAY` | `1` starts with the core-drawn diagnostics overlay. |
| `XGRID_STATS_OVERLAY` | `1` starts with the core-drawn 5DO-style stats overlay. |
| `XGRID_INPUT_OVERLAY` | `1` starts with the core-drawn four-pad input display overlay. |
| `XGRID_CROP_LEFT`, `XGRID_CROP_RIGHT` | Per-edge horizontal crop in console pixels (`0`-`96`). |
| `XGRID_CROP_TOP`, `XGRID_CROP_BOTTOM` | Per-edge vertical crop in console pixels (`0`-`72`). |
| `XGRID_ANISOTROPY` | Host anisotropic filtering: `0` (guest request) or `2`, `4`, `8`, `16`. |
| `XGRID_FXAA` | `1` enables presentation FXAA. |
| `XGRID_DOWNSAMPLE` | Downsample target: `0` off or `1`, `2`, `4` times the console resolution. |
| `XGRID_PRESET` | Vulkan `.slangp` shader preset path, or empty for the built-in filter. |
| `XGRID_PRESET_PARAMS` | Semicolon-separated preset parameter overrides; empty restores the preset defaults. |
| `XGRID_OVERLAY_POSITION` | Overlay corner: `0` top-left, `1` top-right, `2` bottom-left, `3` bottom-right. |
| `XGRID_OVERLAY_SCALE` | Overlay glyph scale: `0` automatic, `1` to `4` fixed. |
| `XGRID_OVERLAY_OPACITY` | Overlay background opacity, 20-100 percent. |
| `XGRID_OVERLAY_DETAIL` | Overlay detail: `0` compact, `1` standard, `2` full. |
| `XGRID_OVERLAY_INTERVAL` | Minimum overlay update interval in milliseconds, 100-2000. |
| `XGRID_OVERLAY_MARGIN` | Overlay margin from the picture edge in pixels, 0-96. |
| `XGRID_FPS_LIMIT` | Presented frame-rate limit in frames per second: `-1` or `auto` follows the active display refresh (falling back to 60 fps when it is unknown) and re-resolves on display or fullscreen changes; `0` or unset is unlimited; `1..1000` is a fixed cap. |
| `XGRID_MEDIA_READAHEAD` | Background sequential decoded-block prefetch: `0` disables it, `1`-`4` sets the block count (default `2`). On the primary core it covers CHD, CCI and ZArchive blocks. The shell sets this from **Settings → System → Disc read-ahead**. Random seeks cancel the queued prefetch and still decode the requested block. Core2 uses it for its ZArchive decoder and also takes `--media-readahead 0..4` for xbased's disc cache when its manifest lists `media-readahead`. |
| `XGRID_LIBRASHADER` | Explicit librashader runtime library path; the override must resolve to an existing regular file, otherwise the core falls through to the normal search. The shell sets this from **Settings → Graphics → Shader runtime** when configured (for Core2 only when its manifest lists `shader-runtime`); otherwise the core searches beside itself and the platform library path. |
| `XGRID_TRAINERS_FILE` | Primary-core trainer selection file written per launch (`xemu/xgrid-trainers.txt`): each line is `<absolute path>|<states>`. The block overlay injects the listed `.etm`/`.xbtf` files into the in-memory `default.xbe`. Core2 receives armed trainers as `xcheat=<path>|<states>` core options instead. |
| `XGRID_TEXTURE_PACKS_FILE` | Enabled texture pack folder list written per launch (`xemu/xgrid-texture-packs.txt`), one absolute pack folder per line. Both cores index `<16-hex-hash>.png`/`.dds` replacements from these folders in order; see [Texture packs](../guides/texture-packs.md). |
| `XGRID_TEXTURE_DUMP_DIR` | Folder where both cores write canonical `<hash>.png` RGBA dumps when texture dumping is enabled for a title (`texture-dumps/<TITLEID>`); set only while the workbench/Games info dump switch is on for the launch. |
| `XGRID_FRAME_SKIP` | `1` drops missed presentation deadlines when a frame-rate limit is set; the shell sets it on by default. |
| `XGRID_PRESENT_MODE` | Vulkan swapchain mode: `auto`, `vsync`, `mailbox`, `immediate` or `vrr`. The shell sets the initial primary-core mode through this variable so live `CONFIG SET present.mode` changes override it. |
| `XGRID_PRESENT_HDR` | `1` requests HDR10 output; older alias for `present.hdr-mode=1`. |
| `XGRID_PRESENT_HDR_MODE` | HDR output: `off`, `hdr10` or `scrg`. |
| `XGRID_PRESENT_PAPER_WHITE` | HDR paper-white level in nits (100-1000). |
| `XGRID_PRESENT_PEAK_WHITE` | HDR peak-white level in nits (400-4000). |
| `XGRID_PRESENT_TONE_MAP` | HDR highlight mapping: `clip` or `soft`. |
| `XGRID_VK_DEBUG_CAPS` | Debug-only Vulkan capability override: comma- or space-separated `-name` entries disable detected features (`eds1`, `vids`, `gpl`, `cbc`, `mem_budget`, `present_id`, `present_wait`, `swizzle`, `vk13`, or `-all`). Overrides `display.vulkan.debug_caps`; see [Developer mode](../guides/developer-mode.md#vulkan-debug-capability-and-quirk-overrides). |
| `XGRID_VK_DEBUG_QUIRKS` | Debug-only Vulkan driver-quirk override: `+name` or `name` enables and `-name` disables `no_eds1`, `no_vids`, `no_gpl`, `no_interp` or `linear_display` (`all`, `+all` or `-all` for every quirk). Overrides `display.vulkan.debug_quirks`. |
| `XGRID_LOG_DIRECTORY` | Log folder (default: `XGrid/logs` under the per-user local application data). |
| `XGRID_LOG_LEVEL` | Minimum Serilog level: `Verbose`, `Debug`, `Information`, `Warning`, `Error`, `Fatal`. |
| `XGRID_FRONTEND_TRACE` | `1` enables debug-level frontend and native-surface diagnostics. |
| `XGRID_DISABLE_BUG_REPORTS` | `1` stops forwarding warnings and errors to the bug-report API. |
| `XGRID_DISABLE_STATISTICS` | `1` stops the startup usage hit. |
| `XGRID_DISABLE_UPDATE_CHECK` | `1` stops the GitHub release check. |
| `XGRID_GITHUB_TOKEN` | Optional token for a higher GitHub API rate limit. |
| `XGRID_BUGREPORT_API_KEY` | Override the bug-report API key. |
| `XGRID_STATS_API_KEY` | Override the statistics API key. |
| `XGRID_DONATION_ENDPOINT` | Override the donation verification endpoint. |
| `XGRID_DONATION_PAGE` | Override the donation page URL. |
| `XGRID_DONATION_API_KEY` | Override the donation verification API key. |

## Save states

Snapshots are stored inside the qcow2 HDD image, or in `xbox_snapshots.qcow2`
when the HDD is raw or read-only. Quick slots use a title namespace and keep the
legacy global names loadable:

```text
xgrid-slot-<TITLEID>-1 ... xgrid-slot-<TITLEID>-4   per-title quick slots
xgrid-slot-1 ... xgrid-slot-4                       legacy/global quick slots
xgrid-session                                       automatic session snapshot
xgrid-session-backup                                previous automatic session snapshot
```

`xemu/xgrid-slots.json` records each managed slot's title, title id, store
fingerprint, core version/build, save time, VM-state size, preview path and user
label. A load validates that sidecar and explains a mismatch instead of loading
blindly. `xemu/save-state-previews/` holds at most 64 previews and 64 MiB, newest
states first.

The automatic state alternates between its two names. `xemu/xgrid-session.json`
records which one is current, so a save writes the inactive generation and an
interrupted save leaves the last good session snapshot intact. They are
QEMU/xemu snapshots, not files in the data folder (the store is a file when the
HDD cannot hold them). A Chihiro launch uses `chihiro_snapshots.qcow2` instead.
See [Save states](../guides/save-states.md).

## Screenshots

**F8** writes a PNG to `<data>/screenshots/`. The core captures its own picture:

```text
xemu-YYYY-MM-DD-HH-MM-SS.png
```

The core writes the console picture through the control channel. When no console runs,
or when the core does not answer the request, the shell captures its own window:

```text
screenshot-YYYYMMDD-HHMMSS.png
```

Core2 and shell captures get `-1`, `-2`, and so on when two land in the same second.

## Recording

**F9** starts or stops an MP4 video recording (MJPEG AVI without x264; Core2
always records MJPEG AVI with 48 kHz stereo PCM audio). It runs inside the core
process on the asynchronous capture ring and one encode worker:

```text
<data>/recordings/
  recording-YYYYMMDD-HHMMSS.mp4
```

The core probes hardware H.264/AV1 encoders at run time (NVENC, AMF, QSV and
macOS VideoToolbox) and falls back to x264, then to MJPEG AVI when the build has
no x264. The vendor runtimes are loaded from the host and are not bundled. The
control channel can pass an optional encoder preference to
`RECORD START` (`auto`, `hardware`, `software`/`x264`, `nvenc`, `amf`, `qsv`,
`videotoolbox`, `av1`) and query the active backend with `RECORD ENCODER`.

`Recording` in `settings.json` holds the frame rate (1-120), video quality
(1-100) and encoder preference (`auto` by default). MP4 uses 64-bit chunk
offsets; the AVI fallback stops at the AVI 1.0 4 GiB limit. Recording includes
the core's mixed 48 kHz stereo audio. Core2 records MJPEG AVI with the same
frame-rate and quality controls and a single `auto` encoder option. See
[Video recording](../guides/recording.md).

## EEPROM profile

The core writes the selected console profile into the configured 256-byte
EEPROM image at launch. It decrypts the security block with the key version
already used by the file, changes the profile fields, recomputes the checksums
and re-encrypts the block. Serial number, MAC address, HDD key, online key and
every user-section field outside the profile are preserved. A Chihiro launch
uses its generated `chihiro_eeprom.bin` in the data folder: it is created with
the debug key on the first run and patched in place by later profile changes,
so region, video and audio settings take effect on the next launch.

```toml
[sys.eeprom]
region = 'north_america'      # auto, north_america, japan, europe
language = 'english'          # auto, english, japanese, german, french, spanish,
                              # italian, korean, chinese, portuguese
video_standard = 'ntsc_m'     # auto, ntsc_m, ntsc_j, pal_i, pal_m
video_aspect = 'widescreen'   # auto, normal, widescreen, letterbox
video_480p = 'on'             # auto, on, off
video_720p = 'auto'           # auto, on, off
video_1080i = 'off'           # auto, on, off
video_pal60 = 'auto'          # auto, on, off
audio_mode = 'surround'       # auto, stereo, mono, surround
audio_ac3 = 'on'              # auto, on, off
audio_dts = 'off'             # auto, on, off
dvd_region = 'region_2'       # auto, free, region_1 ... region_8
```

The video flags are the game-facing user EEPROM values: aspect bits for
normal, widescreen or letterbox, HDTV 480p/720p/1080i modes and the PAL-60 flag.
The audio flags select stereo, mono or Dolby Surround and the AC-3 and DTS
capability bits. `dvd_region` is the DVD playback kit zone stored in the user
section. For every new field, `auto` preserves the existing EEPROM value (or
uses the generated default for a new file), `on` sets the flag and `off` clears
it. Masked updates only touch the bits selected by the profile, so overriding
one video flag leaves the others unchanged; changing any user-section field
recomputes the user checksum and changing the video standard recomputes the
factory checksum.

The shell resolves `auto` for the original three fields before writing the
launch configuration:

- **region** follows the game's XBE certificate mask, preferring North America,
  then Europe, then Japan. With no readable certificate the existing EEPROM
  region is kept.
- **language** follows the XGrid UI locale.
- **video standard** follows the resolved region: NTSC-M, NTSC-J or PAL-I. With
  no resolved region it also stays `auto`.

A per-title `VideoFlags` override is applied to the effective launch profile
before the game starts: setting a title's aspect or one of the 480p, 720p,
1080i or PAL-60 flags replaces that part of the global profile for that launch,
while unset members inherit the global profile. In `settings.json` the object
uses the nullable members `Aspect` (`normal`, `widescreen` or `letterbox`),
`Hdtv480p`, `Hdtv720p`, `Hdtv1080i` and `Pal60`.

A core launched directly with `auto` keeps the file's existing field. If the
security block cannot be decrypted, the core logs a warning and boots with the
file unchanged. The AV pack is separate: `sys.avpack` controls the SMC's reported
cable.

Core2 maps the same profile through xbased core options (patch 0010):
`region=`, `lang=`, `videostd=`, `videoaspect=`, `p480`/`p720`/`i1080`,
`pal60=auto|0|1`, `consoleaudio=auto|stereo|mono|surround`, `ac3`/`dts` and
`dvdregion=`. Core2 applies the profile to each launch without touching the
existing `<data>/xemu/hdd/eeprom.bin` identity, and seeds a newly created
EEPROM with the explicit values. Auto region and video standard keep xbased's
per-disc and multi-region language behavior; auto video flags and audio flags
preserve the stored bits, and explicit flags update only their own bits. The
manifest advertises `console-profile` when this mapping is available.

## Core working directory

The shell creates `<data>/xemu/` and uses it as the core's current directory. That
is where `xemu.toml`, `xgrid.log` and `audio.wav` live.

## Related pages

- [Architecture](architecture.md)
- [Data folders](data-folders.md)
- [Error and status codes](error-codes.md)
- [Settings](../guides/settings.md)
- [Troubleshooting](troubleshooting.md)
- [Command line and headless](../guides/headless.md)
