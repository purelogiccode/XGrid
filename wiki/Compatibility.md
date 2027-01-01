# Compatibility

XGrid is alpha software. The 0.3.0 release was boot-tested with ten retail
titles on Windows x64 and Linux x64; the ARM64 and macOS columns were extended
to all ten titles on 0.6.0:

- Windows x64: **10/10**
- Windows ARM64: **10/10**
- Linux x64: **10/10**
- Linux ARM64: **10/10**
- macOS Apple Silicon: **10/10**

The [render gallery](https://purelogiccode.github.io/XGrid/compatibility.html)
shows the local CHD library with a screenshot and a render/not-render result for
each tested disc. It is a render smoke test, not a playability rating: a render
can be a publisher logo, title screen, menu or FMV, and the gallery separates
did-not-launch, black-frame and no-capture outcomes. The current gallery covers
1,350 CHDs: 1,329 render and 21 not render (18 black, 2 dashboard and 1 no
capture). The original 1,057-title set is unchanged at 1,041 render and 16 not
render. The 293 newer CHDs add 288 renders and five black results; follow-up
captures at 90s, 120s and 180s resolved 12 titles that were still black through
60s. F1 2002 (Europe) renders with the optional Audio DSP JIT enabled (the
default DSP interpreter hits a core assertion); its card notes that. The
954-title baseline is unchanged apart from two fixes. The 13 dashboard results
were investigated: 10 bootable discs now render after the DVD authentication
(`0182`) and non-zero cold RAM (`0183`) core fixes; Star Wars - The Clone Wars &
Tetris Worlds now launches past the dashboard and is black after the boot logo
(the pre-patched `+` variant is also black); Harry Potter and the Prisoner of
Azkaban and Metal Arms (Beta) have no root `default.xbe` (nested ISO / malformed
image) and remain dashboard. See the
[compatibility matrix](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility-matrix.md#dashboard-title-resolution-2026-12-20).

A 2026-12-31 revisit of all 21 failed titles tested both cores with the gallery
cadence. The primary OpenGL core passes only Pro Fishing Challenge at 45s/60s,
and its frames are vertical gradient stripes rather than a usable picture.
Core2 (Vulkan) rendered 9 of the 21 with real logos, title screens or game
frames. A 2027-01-01 follow-up added Core2's xbdm import stubs (NBA Inside
Drive 2004 beta), an NFL Fever volume-info quirk and Magic 480p compatibility
defaults on both cores (the shell default also lets the primary core render
Magic through XGrid), bringing Core2 to **12 of the 21** rendering titles. The remaining nine
are seven malformed or damaged disc/XBE images (including Monster Garage's
malformed XDVDFS), Star Wars - The Clone Wars & Tetris Worlds's missing
dashboard/font HDD prerequisite, and the Metal Gear Solid 2 two-disc beta's
Disc 1 image lacking the companion `DISC2_*` data set its startup loader opens
(retail single-disc Substance with both sets renders on Core2). The published gallery
remains the primary-core record; see the
[failed-title Core2 revisit](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility-matrix.md#failed-title-core2-revisit-2026-12-31)
and
[crash follow-up](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility-matrix.md#core2-crash-follow-up-2027-01-01).

The Windows tests also covered `START`/`A` input, and save-state slot 1
save/load passed on both Windows architectures. The ARM64 and macOS runs also
probed `START`/`A` input and saved and loaded a slot through the control
channel. Every host uses the separate-process core and reaches save states,
pause/step, speed, disc changes, video/input recording and guest memory through
the local control channel.

The full table, host details and reproduction commands are in
[Compatibility matrix](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility-matrix.md).

Known platform limits:

- Windows ARM64 was tested with Mesa llvmpipe because the Azure test VM has no
  hardware OpenGL 4.0 driver. Real ARM64 hardware may differ.
- The Linux matrix ran under WSL2/llvmpipe (x64) and Xvfb/llvmpipe (ARM64).
- The 0.6.0 macOS run used the portable archive with the Homebrew runtime
  libraries installed on the host. The release packaging now bundles those
  libraries into both the DMG and the portable archive.
- A macOS host without SDL3 needs the 0.6.0 startup fix (deferred gamepad
  probe); older builds could fail during shell startup.
- The matrix covers boot and a rendered publisher/title frame, not every scene
  or FMV.
- The current 1,350-CHD render gallery has 1,329 renders and 21 not render
  (18 black, 2 dashboard and 1 no capture). The black outcomes include upstream
  xemu 0.8.140 limitations, five newer demos/betas and Star Wars - The Clone
  Wars & Tetris Worlds (black after the boot logo with the retail BIOS). F1 2002
  (Europe) renders with the optional Audio DSP JIT enabled. The full breakdown
  is in the compatibility matrix.
- The core includes the adopted xemu 0.8.141 NV2A fixes: OpenGL/Vulkan logic
  operations, YB16YA16 textures, degenerate-primitive suppression,
  vertex-shader context constants, and Vulkan occlusion-query,
  compute-workgroup and uniform-copy fixes. Vulkan logic operations require the
  device feature; a host without it keeps the previous blend path.
- The core answers the Xbox DVD security challenge/response flow (MODE
  SENSE/SELECT page `0x3e` and the synthetic Sphinx table), paces PAL50 modes
  at 50 Hz, implements PVIDEO overlay 1, the PVIDEO `SIZE_IN` derivation and
  overlay reset, and the vertex-shader exceptional-value rules, and includes
  the late NOP-trap, draw-array carryover, combiner clamp and PVIDEO edge-clamp
  fixes. Border-texture coordinate adjustment, legacy `CLAMP_OGL` border-color
  blending, class `0x19` image-blit clip rectangles and fixed-function depth
  clipping implemented in the core match the hardware pgraph test images
  (within 1-level filtering rounding on edge probes).
- Both cores support Xbox console trainers (`.etm`/`.xbtf`) through the
  **Memory and cheats** workbench: put files under
  `trainers/<TITLEID>/`, enable options there and restart the title. Up to
  eight armed files (100 options each) run before the game's entry point; the
  primary core injects them through the in-memory disc overlay and Core2 uses
  xbased's native loader (`xcheat=<path>|<states>`, manifest feature
  `trainers`). The disc image is never modified. Wrong or mismatched trainers
  can crash or corrupt a title.
- Both cores support opt-in PNG/DDS replacement texture packs through **Game
  info > Texture packs**: put pack folders under `texture-packs/<TITLEID>/`
  with 16 hex-digit canonical hash file names (`<hash>.png` or `.dds`), toggle
  packs and guest texture dumping there, and relaunch. Up to 32 packs per title
  apply on the next launch; 2D swizzled color textures are replaced with the
  full replacement resolution and generated mip chains. The primary OpenGL and
  Vulkan paths and Core2's HLE path share `core/xgrid-core/textures/`; Core2
  advertises `texture-packs`. The disc image is never modified. Wrong
  replacements can corrupt a title's graphics; see
  [Texture packs](Texture-Packs).
- Both cores offer an optional CPU clock cap in **Settings -> System** (Off,
  Stock Xbox 733 MHz or 1.4 GHz modded), also as a per-title override. It caps
  guest instruction issue with a 1.45-cycles-per-instruction timing model and
  leaves guest timers, the TSC and the reported CPU frequency unchanged; Core2
  advertises it as `cpu-clock` (patch 0026). **Disc read-ahead** maps to the
  primary decoded-block cache and Core2's adaptive xbased disc cache (levels
  1-4 give 8-32 MiB ahead, default 2 = 16 MiB, 0 off; Core2 advertises
  `media-readahead`, patch 0027).
- Both cores swap and eject discs live: Core2 advertises `disc-swap` and performs
  the change in place at the guest CPU's pause point (patch 0037), draining disc
  reads, re-binding open disc files by path, replaying mods file overlays,
  restarting its disc cache and advancing the virtual tray change count. A
  manifest without `disc-swap` keeps the restart fallback.
- Core2 selects an SDL output device by name (`--audio-device`, patch 0017)
  and rebuilds its running stream for a device change or SDL device add/remove
  event through `AUDIO REOPEN` (patch 0039, manifest feature `audio-reopen`);
  the shell switches the output device live from Settings when the manifest
  lists it, including clearing it back to the system default, and applies
  **Volume limit** changes live through `AUDIO VOLUME` when the manifest lists
  `audio-volume`; a backend change still applies on the next launch. The
  primary core also applies `AUDIO VOLUME` live.
- Both cores apply aspect ratio and fit mode changes live through
  `DISPLAY ASPECT` (Core2 requires `present-aspect-fit`), presentation mode and
  Vertical sync changes live through `present.mode`, and exclusive-fullscreen
  preference changes live through `WINDOW EXCLUSIVE` (Core2 requires
  `exclusive-fullscreen-live`).
- Core2 boots the Xbox dashboard from its `xemu/hdd` folder with no disc when its
  manifest lists `dashboard` (patch 0038), accepts a live-inserted disc in the
  guest dashboard, and handles guest relaunches and returns to the dashboard in
  the same process while keeping cache drives and memory-card working copies.
- Core2 supports HDR10 and scRGB output with paper/peak white and clip/soft
  tone-mapping when its manifest lists `hdr` (patch 0024). The existing window
  passes, shader presets and overlays render into an SDR image and a final pass
  encodes the HDR swapchain, so screenshots, recordings, frame hashes and
  headless captures remain SDR-identical; a display without Windows HDR enabled
  falls back to SDR with a logged reason.
- No firmware, HDD image or game data is distributed with XGrid.

See [Troubleshooting](Troubleshooting) and
[Upstream differences](Upstream-Differences) for core-level notes.
