# Compatibility matrix

This page records the release-gate boot matrix. The Windows x64 and Linux x64
rows are the **0.3.0** pass; the ARM64 and macOS columns were re-run on **0.6.0**
(2026-12-11). It is evidence for the packaged core, not a claim that every scene
in every title works.

## Scope

Ten retail titles make up the matrix; each target was run for the rows shown
below. The packaged bundles and the same boot chain are used everywhere:

| Target | Host | Renderer |
| --- | --- | --- |
| Windows x64 | Windows 11, Ryzen 9 7900, RTX 4070 | OpenGL (hardware) |
| Windows ARM64 | Windows 11 ARM64, Azure Cobalt 100 | OpenGL 4.6 via Mesa llvmpipe 26.3.1 (test only) |
| Linux x64 | Ubuntu 24.04 under WSL2, Ryzen 9 7900 | OpenGL via Xvfb + llvmpipe |
| Linux ARM64 | Ubuntu 24.04, Azure Cobalt 100 | OpenGL via Xvfb + llvmpipe |
| macOS arm64 | macOS 26.6.2, Apple M5 Pro virtual | OpenGL 4.1 Apple Software Renderer |

The Azure Windows ARM64 VM has no hardware OpenGL 4.0 driver. Mesa llvmpipe is
placed beside the packaged app for this test only; the release core and its
renderer selection are unchanged. Real ARM64 hardware with a vendor OpenGL 4.x
driver was not available for this pass.

The 0.6.0 macOS run used the portable archive with the Homebrew runtime
libraries (`sdl3`, `glib`, `libepoxy`, `x264`, `zstd`, `libpcap`, `libusb`,
`lz4`, `libsamplerate`) installed on the host. Both the DMG and the portable
archive now bundle those libraries with `dylibbundler` into
`core/xgrid/libs`. The same run also used the shell startup fix that defers the
gamepad probe until the activity log exists, so a host without SDL3 stays up
instead of throwing a `NullReferenceException`.

Each run uses the same standard boot chain: `Complex_4627.bin`,
`mcpx_1.0.bin`, `eeprom.bin` and the dashboard HDD image. The title is
started from its CHD image. Evidence is a screenshot of the core's own picture
after 45–60 seconds, not a shell canvas or a window thumbnail.

## Results

| Title | Windows x64 | Windows ARM64 | Linux x64 | Linux ARM64 | macOS arm64 |
| --- | --- | --- | --- | --- | --- |
| Smashing Drive (USA) | Pass | Pass | Pass | Pass | Pass |
| Ultra Bust-A-Move (USA) | Pass | Pass | Pass | Pass | Pass |
| AMF Bowling 2004 (USA) | Pass | Pass | Pass | Pass | Pass |
| Grooverider - Slot Car Thunder (USA) | Pass | Pass | Pass | Pass | Pass |
| Mojo! (USA) | Pass | Pass | Pass | Pass | Pass |
| Xbox Live Arcade (USA) | Pass | Pass | Pass | Pass | Pass |
| Ford Racing 2 (USA) | Pass | Pass | Pass | Pass | Pass |
| BlowOut (USA) | Pass | Pass | Pass | Pass | Pass |
| Tom and Jerry in War of the Whiskers (USA) | Pass | Pass | Pass | Pass | Pass |
| Namco Museum 50th Anniversary (USA) | Pass | Pass | Pass | Pass | Pass |

`Pass` means the packaged core started the title and presented a non-blank
picture at the publisher logo, title screen or in-game frame. `Not run` is not a
failure; those rows were outside the smaller ARM and macOS pass.

Totals: Windows x64 **10/10**, Windows ARM64 **10/10**, Linux x64 **10/10**,
Linux ARM64 **10/10**, macOS arm64 **10/10**.

## Input and save states

- **Input:** the `START`/`A` probe changed the presented picture on all ten
  Windows x64 rows, on six of the ten Windows ARM64 rows (the static frames
  stayed unchanged), on the Linux ARM64 Smashing Drive row and on the macOS
  rows where the sampled frame was animated.
- **Save states:** slot 1 save and load passed on Windows x64 and Windows ARM64,
  on Linux ARM64 (Smashing Drive probe through the control channel) and on
  macOS arm64 (Smashing Drive probe through the control channel). The shell
  reported the core's `save state Save slot 1: ok` and `Load slot 1: ok`
  messages on every host. Snapshot writes can take tens of seconds on slow
  storage; the load probe retries while the core is still finishing the save.

## Reproduce

The harnesses are in `scripts/` and take the packaged bundle, firmware, HDD and
disc paths:

```powershell
pwsh -File scripts/compat-shell-check.ps1 -Disc <chd> -Hdd <qcow2> -FirmwareDir <dir> `
  -Frontend <bundle>\XGrid.exe -Core <bundle>\core\xgrid\XGridCore.exe `
  -SettleSeconds 45 -InputProbe -SaveState
```

```bash
bash scripts/compat-core-check.sh --bundle <bundle> --firmware <dir> \
  --hdd <qcow2> --disc <chd> --name "<title>" --out <dir> --seconds 45 \
  --input-keys START,A --save-state
```

```bash
bash scripts/compat-core-check-macos.sh --bundle <app>/Contents/MacOS \
  --firmware <dir> --hdd <qcow2> --disc <chd> --name "<title>" --out <dir> \
  --seconds 45 --input-keys START,A --save-state
```

The test images and firmware are local user data; they are not part of the
repository or the release.

## Black-title classification (2026-12-11)

The seven render-gallery titles that did not produce a frame were re-run through
**upstream xemu 0.8.140** (`data/xemu`, commit `04ff7fb4a750`) with the same
firmware, HDD, 64 MB RAM and OpenGL renderer. Each CHD passed `chdman verify`
(overall SHA-1), each XBE parsed, and the disc was converted with
`chdman extractdvd` because upstream xemu does not read CHD directly. Frames
were captured with xemu's F12 screenshot at 45 s and with a direct window
capture at 75 s.

| Title | XGrid (master) | Upstream xemu 0.8.140 | Classification |
| --- | --- | --- | --- |
| Gravity Games Bike – Street. Vert. Dirt. | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Lara Croft Tomb Raider – Legend | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Marvel vs. Capcom 2 | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Metal Gear Solid 2 – Subsistence beta | Black | Black at 45 s and 75 s | Upstream limitation; beta image, no retail baseline |
| Monster Garage | Xbox boot logo at 45 s, black at 60 s | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| NFL Fever 2004 | Xbox boot logo at 45 s, black at 60 s | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Sneak King | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Pro Fishing Challenge | Black after the DSP crash fix (0157) | Crashes at `dsp_emu.c.inc:35`, illegal DSP `0x0c1890` | Upstream limitation; XGrid now gets past the crash |

The CHD SHA-1 and XBE checks rule out simple container corruption; they do not
prove the payload matches a Redump set, so a bad dump remains possible for any
title with no second copy. The practical result is the same: none of the seven
is an XGrid render regression, and no XGrid fix is indicated by this pass.

## Dashboard-title resolution (2026-12-20)

The 13 render-gallery titles that stopped at the EvolutionX dashboard were
re-tested on the retail `Complex_4627.bin` boot chain. Two core changes removed
the dashboard result for bootable discs:

- **Xbox DVD authentication (`0182`).** The disc authentication flow issues
  MODE SENSE(10) page `0x3e` and READ DVD STRUCTURE at address `0xff02fdff`
  (layer `0xfe`). Some retail titles verify the returned security sector
  against the kernel's exported `XePublicKeyData`. The IDE/ATAPI device now
  answers both commands: the page reports the authenticated Xbox partition, and
  the security sector carries the mounted title's XBE certificate timestamp,
  its SHA-1 digest and a PKCS #1 v1.5 signature under a core compatibility
  RSA-2048 key. The guest kernel's Microsoft public-key blob is replaced with
  the matching compatibility key before the sector is returned. The native
  `test-xgrid-dvd-auth` test covers the page, the security-sector digest and
  signature vector and the public-key blob.
- **Non-zero cold RAM (`0183`).** Console RAM is not zeroed at power-on, but the
  emulated RAM started zeroed. Ed, Edd n Eddy calls `XGetLaunchInfo` with a
  NULL `LaunchDataPage`, gets `ERROR_NOT_FOUND`, and reads an uninitialized
  stack local; on a zeroed stack it treats the launch data as type 0, derives
  an empty base path, fails to open `engine.ini` and exits to the dashboard.
  Filling guest RAM with `0xcd` gives the same non-zero stack behaviour as the
  debug BIOS's `Stak` stack fill.

| Title | Result | Cause |
| --- | --- | --- |
| Arx Fatalis (USA, Europe) (En,Fr,De,Es,It) | Render | DVD authentication |
| Dr. Seuss' The Cat in the Hat (USA, Japan) | Render | DVD authentication |
| Ed, Edd n Eddy - The Mis-Edventures (USA) (En,Fr) | Render | Non-zero cold RAM |
| Evil Dead - A Fistful of Boomstick (USA, Europe) | Render | DVD authentication |
| Freestyle Street Soccer (USA) (En,Es) | Render | DVD authentication |
| Godzilla - Destroy All Monsters Melee (USA, Europe) (En,Fr,De,Es,It) | Render | DVD authentication |
| Harry Potter and the Prisoner of Azkaban (USA) | Dashboard | Image contains a nested ISO with no root `default.xbe` |
| Metal Arms - Glitch in the System (USA) (Beta) (2003-05-02) | Dashboard | Image has no root `default.xbe` |
| Otogi - Myth of Demons (USA) | Render | DVD authentication |
| Star Wars - The Clone Wars & Tetris Worlds (USA) | Black after boot logo | Launches past the dashboard; the pre-patched `+` variant is also black after the boot logo (separate CDX launcher issue) |
| Tao Feng - Fist of the Lotus (USA, Asia) | Render | DVD authentication |
| Xbox Music Mixer (USA) | Render | DVD authentication |
| XIII (USA, Europe) (En,Fr,De,Es,It) | Render | DVD authentication |

The two malformed images still show the EvolutionX dashboard because the
kernel falls back to the dashboard when the disc has no root `default.xbe`;
they are disc-image defects, not emulation defects. Star Wars - The Clone Wars
& Tetris Worlds moves from the dashboard bucket to the black bucket, so no
dashboard result remains for a bootable disc. The scan's boot-frame check also
recognizes the Xbox boot-logo frame, so a boot-only frame is not counted as a
render. The re-run gallery result is **1041 render / 16 not render** (13 black,
2 dashboard, 1 no capture).

## Disc and video accuracy pass (2026-12-20)

The core now completes the selected disc/video accuracy items:

- **XDVD security challenge responses (`0184`).** MODE SELECT(10) page `0x3e`
  updates the per-drive challenge page (including partition and authenticated
  state) over both the DMA and PIO data-out paths, and MODE SENSE(10) returns
  the matching response from a synthetic Sphinx challenge table embedded in the
  READ DVD STRUCTURE security sector. The compatibility public-key replacement
  and signed sector remain in place; the native test covers the page, challenge
  table decryption, response lookup and signature vector.
- **PAL50 video timing (`0185`).** The guest vblank pace reads the VGA CRTC
  vertical total; 625-line PAL50 modes use 20 ms (50 Hz) instead of 16.67 ms
  (60 Hz), while NTSC, PAL-60, 480p, 720p and 1080i stay at 60 Hz. The helper is
  covered by `test-xgrid-video-timing`.
- **NV2A watchlist edge cases (`0186`).** A non-zero `NO_OPERATION` trap keeps
  the guest at the pushbuffer pointers until the interrupt is raised (`#3170`);
  out-of-order `DRAW_ARRAYS` uses the last referenced vertex for attribute
  carryover (`#3118`); general-combiner outputs to vertex/texture destinations
  clamp to `[0,1]` while R0/R1 stay signed (`#3091`); PVIDEO input edges clamp
  to the last row/column (`#2434`). The shader test pins the combiner clamp.

Arx Fatalis and Otogi were re-spotted at 22 s after the DVD and video-timing
changes and still render. The full 1,057-title gallery was not re-run, so the
published counts remain **1041 render / 16 not render**. The remaining NV2A
watchlist items were subsequently addressed in `0190` below.

### PVIDEO overlay 1 and vertex-shader exceptional values (2026-12-20)

- **PVIDEO overlay 1 (`#2429`, `0187`).** The two PVIDEO overlay register sets
  are decoded by the shared `xgrid-pvideo` helper (the second set is four bytes
  after the first; the color key register is shared). OpenGL and Vulkan now
  upload and composite both overlays, with overlay 1 drawn after overlay 0;
  `NV_PVIDEO_STOP` bit 0 clears both enable bits. The native
  `test-xgrid-pvideo` test covers the register parsing, enable bits, shared
  color key and input-size cap.
- **Exceptional vertex-shader values (`#3184`, `0188`).** The generated GLSL
  vertex shader now follows the hardware MAC rules (flush-to-zero, saturating
  finite overflow, zero-product and canonical-NaN handling), sign-magnitude
  `SLT`/`SGE`/`MIN`/`MAX`, bounded `ARL` constant reads, `RCP`/`RCC`/`RSQ`
  exceptional handling, and the 33-entry EXPP/LOGP/LIT approximation tables.
  The helpers are vectorized and the ILU tables are emitted only when the
  shader uses EXP/LOG/LIT. `test-xgrid-shaders` checks the generated helper set
  and conditional tables. The residual approximation is limited to the RSQ
  rounding and sub-1/8192 relative LIT error documented upstream.

Otogi (OpenGL and Vulkan) still renders its title screen after the shader
change, with unchanged 33 ms guest frame pacing on the fixed title scene.

### PVIDEO SIZE_IN semantics and overlay reset (2026-12-20)

- **PVIDEO `SIZE_IN` `0xFFFFFFFF` (`#1196`, `0189`).** The implicit-stop hack is
  removed. A maximum `SIZE_IN` follows the same hardware cap as any input size
  larger than `SIZE_OUT`: the effective input size is derived from `SIZE_OUT`
  and `DS_DX`/`DT_DY`, so the overlay renders with the derived geometry.
  `NV_PMC_ENABLE` is stored and read back; clearing its PVIDEO enable bit
  resets the PVIDEO register file and invalidates both overlay scanline
  ranges. This tears down Ultimate Beach Soccer's overlay at the end of its
  FMV and preserves the title screen. The native `test-xgrid-pvideo` test
  covers the derived input sizes (unity, larger and smaller deltas and small
  output) and the register reset.

### NV2A clip rectangles, depth clipping and CLAMP_OGL (2026-12-20)

- **Class `0x19` image-blit clip rectangles (`#2408`, `0190`).** The core
  decodes `SET_POINT`/`SET_SIZE` on the clip-rectangle object and
  `NV09F_SET_CONTEXT_CLIP_RECTANGLE`, and intersects the destination rectangle
  in both the OpenGL and Vulkan blit paths (empty clips write nothing,
  1x1 clips write one pixel, and oversized clips leave that side unclipped).
  The pgraph `Image blit::Clip` hardware image matches pixel-for-pixel, and
  `test-xgrid-pgraph` pins the intersection arithmetic.
- **Fixed-function depth clipping (`#843`, `0190`).** Fixed-function vertex
  shaders no longer let the host clip volume decide depth at the depth format
  maximum; the raw depth varying reaches the pixel shader, which applies the
  `SET_CLIP_MIN`/`SET_CLIP_MAX` discard or clamp and writes `gl_FragDepth`.
  The pgraph depth fixed-function and `ZMinMaxControl` scenes match the
  hardware images within 1-level gradient rounding, and `test-xgrid-shaders`
  checks the clip/clamp shader path.
- **Border texture adjustment and `CLAMP_OGL` (`#1004`, `#1005`, `0190`).**
  Swizzled border textures adjust coordinates for the 4-texel border, and
  legacy `CLAMP_OGL` now blends the border color inside the half-texel edge
  strip under linear filtering while preserving nearest-filter edge behavior.
  The pgraph `Texture border` 2D/3D images match the hardware results (with
  1-level sampling rounding on the 2D/cubemap edge probes), and
  `test-xgrid-shaders` covers the generated adjustment and blending code.

## Failed-title Core2 revisit (2026-12-31)

All 21 titles that did not render in the published 1,350-CHD primary-core
gallery were retested with both cores from the 0.10.1 release bundle
(`b921ea79`): the primary core with OpenGL and Core2 (`XGridCore2.exe`) with
Vulkan. Each run used the gallery cadence: captures at 20s and 30s, a fresh
retry at 45s and 60s when invalid, and the extra pass at 25s, 40s, 50s, 55s
and 60s. Runs used 64 MB RAM, no audio, nearest filtering, 1x scale and
isolated qcow2 overlays of the shared HDD base; Core2 started with a fresh
folder HDD per attempt. Core2 captures were checked visually against the
title and game frames, not only against the brightness threshold.

The old core now passes one of the 21 titles. **Pro Fishing Challenge** renders
at 45s/60s under the gallery's non-black rule, but its frames are vertical
gradient stripes with DSP out-of-range warnings and are not a usable game
picture. Every other old-core title is still black, or dashboard for the two
malformed images, through all base and extra captures. The later shell
compatibility default for Magic - The Gathering - Battlegrounds (title ID
`0x4947800E`, 2027-01-01) also makes that title render on the primary core when
launched through XGrid; the revisit snapshot above was recorded before it.

Core2 renders **9 of the 21** previously failed titles with real logos, title
screens or game frames:

| Title | Old core (OpenGL) | Core2 (Vulkan) | Note |
| --- | --- | --- | --- |
| Grand Theft Auto - San Andreas (Europe) (En,Fr,De,Es,It) | Black | Render | Rockstar North logo |
| Grand Theft Auto - San Andreas (Germany) (Rev 1) | Black | Render | Rockstar North logo |
| Gravity Games Bike - Street. Vert. Dirt. (USA) | Black | Render | Legal text, then gameplay |
| Lara Croft Tomb Raider - Legend (USA, Europe) (En,Fr,De,Es,It) | Black | Render | Title screen |
| Mace Griffin - Bounty Hunter (Europe) (En,Fr,Es,It) | Black | Render | Game frame at 30s |
| Marvel vs. Capcom 2 - New Age of Heroes (USA) | Black | Render | Title screen |
| Prince of Persia - The Sands of Time (Europe) (En,Fr,De,Es,It) | Black | Render | Game frame at 30s |
| Pro Fishing Challenge (USA) | Render (stripes) | Render | ATLUS logo at 20s, game at 30s |
| Test Equipment Boot Loader Utility (USA) | Black | Render | Utility screen |

At the 2026-12-31 pass the remaining **12 titles** still failed on Core2:

- **Disc/XBE defects (6):** Harry Potter and the Prisoner of Azkaban (USA),
  Metal Arms - Glitch in the System (USA) (Beta) and the two Re-Volt
  (Europe/USA) betas have no root `default.xbe`; the Lamborghini Europe and USA
  betas fail XBE parsing (`-4`).
- **Guest crashes or relaunch failure (5):** Magic - The Gathering -
  Battlegrounds (USA) (Demo), Monster Garage (USA), NBA Inside Drive 2004
  (USA) (Beta) and NFL Fever 2004 (USA) stop with unhandled guest exceptions
  (`c0000005`); Star Wars - The Clone Wars & Tetris Worlds (USA) requests a
  relaunch to `dashupdate.xbe`, then crashes.
- **Persistent black (1):** Metal Gear Solid 2 - Subsistence (Europe) beta
  (Disc 1) stays black through all base and extra captures.

The 2027-01-01 follow-up below reclassifies all five cases and records the
xbdm, NFL volume-info and Magic 480p fixes; the counts above are the
2026-12-31 snapshot. The shell's Magic 480p default also lets the primary core
render Magic through XGrid, so current primary output is two of the 21 while
the Core2 count below is twelve.
The published gallery page remains the primary-core OpenGL
record (**1,329 render / 21 not render**); this Core2 pass is separate
evidence. The nine revisit titles plus the follow-up's NBA Inside Drive 2004
beta and NFL Fever 2004 (eleven total) are in the bundled recommended-core
catalog (`CoreRecommendationCatalog`) as suggestion-only Core2 recommendations;
a Core2 gallery column remains future work. Evidence (state files, logs and PNGs) is
kept locally under the ignored `wt-data/compat-revisit/` tree.

## Core2 crash follow-up (2027-01-01)

The five Core2 guest exceptions or relaunch failures from the 2026-12-31
revisit were followed up with the diagnostic Core2 build and the current core;
the persistent-black Metal Gear Solid 2 beta (Disc 1) was followed up in the
same pass. All five CHDs pass `chdman verify` (raw and overall SHA-1) and their
extracted XBEs parse, so none is a damaged CHD container; the payloads and
guest causes differ.

| Title | Disc/image | Core2 result | Classification |
| --- | --- | --- | --- |
| Magic - The Gathering - Battlegrounds (USA) (Demo) | Valid CHD and XBE | Renders the legal, publisher and intro frames through the 480p compatibility defaults on both cores | Title-side progressive-mode bug; patch 0043 and the shell launch default report 480p on HDTV for this title; not an image defect |
| NBA Inside Drive 2004 (USA) (Beta) | Valid CHD; debug XBE imports `xbdm.dll` | Renders Bink, legal and team-logo intro after the xbdm fix, then exhausts its 64 MiB XBE limit loading `MEDIA\Videos\Intro.Bik` | xbased import-stub bug (patch 0041); not an image defect |
| Monster Garage (USA) | CHD container valid; XDVDFS metadata malformed | Still crashes parsing `data/pre/qb.prx`; the directory entry points one sector before the PRE header | Bad/malformed disc image |
| NFL Fever 2004 (USA) | Valid CHD and XBE | Boots through the NFL intro at ~56 fps after the SyncSets volume quirk | xbased volume-info compatibility quirk (patch 0042); not an image defect |
| Star Wars - The Clone Wars & Tetris Worlds (USA) | Valid multi-title disc: CDX launcher, real Dashboard Updater, `CW` and `TW` games | Launcher relaunches into the Dashboard Updater because the HDD has no dashboard; the updater dereferences a missing font | HDD/dashboard data prerequisite; not an emulation or image bug |

**Magic - The Gathering - Battlegrounds (USA) (Demo).** The title's D3D setup
has a dead-branch bug at `0x1a10e1`: `or eax, 8; je` (`83 c8 08 74 07`) can
never take the zero branch, so it sets `X_D3DPRESENTFLAG_PROGRESSIVE` (`0x40`)
whenever the SMC reports an HDTV/component AV pack. With the default HDTV AV
pack and the EEPROM's 480p flag off, the XDK D3D mode table has no matching
progressive 640x480 mode, so `Direct3DCreateDevice` returns `0x80004005` and
clears `g_pDevice` (`0x220af8`). The title ignores the failure and calls
`0x205410`, which dereferences `[g_pDevice + 0x19f8]` at `0x20541b`. The
primary xemu core fails the same way under the same configuration (`eax =
0x80004005` at `0x38273` through its gdbstub), so this is a title bug, not an
xbased kernel gap. Patch 0043 reports the 480p flag on for title ID
`0x4947800E` when the AV pack is HDTV and the stored 480p flag is
automatic/off, so Core2's default launch creates the progressive 640x480 mode
and renders the legal, publisher and intro frames through 15 s instead of
crashing. The shell launch planner applies the same title-scoped 480p default
when the AV pack is HDTV and 480p is left auto, so the primary core also
renders the intro through XGrid's default launch (487 guest frames at ~55 fps
in 11 s; the 6 s screenshot shows the intro chamber). An explicit 480p on/off
choice is respected by both paths. Direct core launches
without the shell default still need the explicit per-title 480p override or
the standard/composite AV pack. The CHD and its extracted XBE are valid.

**NBA Inside Drive 2004 (USA) (Beta).** The debug build imports `xbdm.dll`
ordinals 1 (`DmAllocatePool`), 9 (`DmFreePool`) and 33
(`DmRegisterPerformanceCounter`). With the debug monitor absent the unresolved
thunks pointed at `0x80000001`, and the first pool call ran into the debug fill
at `0x80000000` and crashed at `0x80000006`. Patch 0041 forwards the pool calls
to the kernel's `ExAllocatePool` / `ExAllocatePoolWithTag` / `ExFreePool`
entries and returns `0x02DB0000` from `DmRegisterPerformanceCounter`. After the
fix the title boots and renders its Bink, legal and team-logo intro frames
instead of stopping. Its XBE init flags include `XBE_INIT_64M_RAM_ONLY`, so
Core2 keeps it at 64 MiB even when 128 MiB is requested; after the intro it
runs out of physical memory loading `MEDIA\Videos\Intro.Bik` and its own
exception handler draws the red register dump. That later stop is a separate
64 MiB beta limit, not the fixed xbdm crash.

**Monster Garage (USA).** The CHD container passes `chdman verify`, and two
independent CHD readers return the same sector bytes. The XDVDFS directory tree
does not match the file payloads: all 68 `data/pre/*.prx` files have a valid PRE
v3 header at directory start + 1 sector and none at the reported start (for
example `fonts.prx` start 104946, header 104947; `qb.prx` start 113061, header
113062; `skeletons.prx` start 113056, header 113057). Root XBEs, `data/fonts`
and all 25 `data/images` files start at their reported sectors, so this is not
a global CHD offset or sector-size error. Other directories have the same
defect: the `data/levels/Arena` table at sector 88273 lists `arena.qb` at
88274, but sector 88274 is an older directory table (old starts 59567/59643)
and the actual payload begins at 88275; `data/scripts/qdir.txt` at 481116 is
an old entry pointing at 480859 and its text starts at 481117. File tails are
therefore truncated or replaced by the next directory entry (`qb.prx` and
`fonts.prx` lose their final entry data, and `skeletons.prx` loses entries after
the first 8192 bytes). xbased's XDVDFS reader follows the standard start-sector
meaning, and a comparison title with a normal PRE container decodes exactly;
the image itself is malformed/bad and the guest crash is downstream of it.

**NFL Fever 2004 (USA).** The title's `RDiskFile::Open` failure is ignored by
its UI loader; it calls `RFileSystem::Tell` on the unopened file and
dereferences `[NULL + 0x34]` at `0x2f2fb5`. The open failed because the title's
SyncSets setup chooses its cache roots by testing whether `D:\` reports
512-byte sectors: `NtQueryVolumeInformationFile` reported 2048 for the
emulated game disc, so the cache paths stayed on the read-only `D:\art` tree,
the title skipped unpacking its `art\dvd\*.dvd.ff` packs, and
`art\ui\PackageHierarchy.dat` was not there. Patch 0042 reports the disc volume
for title ID `0x4D53004D` with 512-byte sectors and 4 sectors per allocation
unit (same 2048-byte allocation unit and 7 GiB total). Core2 then opens the
`.dvd.ff` packs, populates the cache partitions, and renders the intro at
about 56 fps. The disc and XBE are valid; this is a targeted xbased volume-info
compatibility quirk, not emulation of any other title's media.

**Star Wars - The Clone Wars & Tetris Worlds (USA).** The disc is a valid
multi-title release: root `default.xbe` is the CDX launcher, `CW/default.xbe`
and `TW/default.xbe` are the two games, and root `dashupdate.xbe` is the genuine
Microsoft Xbox Dashboard Updater (version `0x10027100`). The launcher compares
the disc updater version with `y:\xboxdash.xbe`; when the HDD has no dashboard
it calls `XLaunchNewImage` with `\Device\CdRom0;dashupdate.xbe` and launch type
`-1`, which xbased follows correctly. The updater's font manager looks for
`y:\fonts\*.xtf` and default `y:\HGGothicM.xtf`, finds none in the Core2 folder
HDD (or in the EvoX qcow2 image), gets a null font object and dereferences it
at `0x2f1cd`. With placeholder `xboxdash.xbe` / `XODash\xonlinedash.xbe`
entries at the updater's version in the test HDD, the launcher skips the updater
and renders the CDX menu (766 frames in 15 s, no crash). This is a missing
dashboard/font HDD prerequisite, not a disc or xbased defect; retail dashboard
data is user-supplied and not in the repository.

**Metal Gear Solid 2 - Subsistence (Europe) (En,Fr,De,Es,It) (Beta)
(2002-11-21) (Disc 1).** The CHD passes `chdman verify` (raw and overall SHA-1)
and its XDVDFS filesystem and `default.xbe` are valid. The disc has 10 root
entries: `default.xbe` and `disc1_0.dat` through `disc1_8.dat` (3.44 GB), with
no `disc2_*.dat` set. The beta XBE scans both DAT groups at startup
(`D:\DISC%d_%d.DAT` for disc 1 and 2): it opens `disc1_0.dat` through
`disc1_8.dat`, reads the 0x800-byte table header from the first handle
(`0x20`), then tries to open `disc2_0.dat`. That open fails and the title's
error path reads from the uninitialized second-group handle slot (handle `0`);
`NtReadFile` returns `STATUS_INVALID_HANDLE` (`0xc0000008`) and the title loops
printing `Read ErrorD` with no video init, so no frame is presented. The retail
single-disc `Metal Gear Solid 2 - Substance (USA)` image carries both the
`disc1_*` and `disc2_*` sets; Core2 renders its Konami logo at 20 s (1,029
guest frames, first frame at 0.95 s, 51.9 fps). The beta Disc 1 is therefore a
valid Disc 1 image of the two-disc beta whose companion `DISC2_*` data is on
Disc 2; it is not an xbased defect or a damaged CHD.

With the NBA xbdm fix, the NFL volume-info quirk, the Magic 480p quirk and the
Metal Gear Solid 2 beta classification, the failed-title Core2 pass now has
**12 of the 21** titles rendering real frames. The remaining nine are seven
malformed/damaged disc or XBE images (the six from the original pass plus
Monster Garage), Star Wars's missing-dashboard/font HDD prerequisite, and the
Metal Gear Solid 2 two-disc beta's missing companion Disc 2 data (retail
Substance with both sets renders).

## Release gate

Run the matrix on every core or packaging change that can affect boot,
presentation or input. A release must record the tested titles, the host and
renderer, and any `No frame` result in the release notes or the release
checklist. The package verifier (`scripts/package-verify.ps1`) remains the
gate for artifact integrity; this matrix is the gate for emulation evidence.
