# Display and filters

The core owns the picture. It renders, filters and presents with its own
swapchain; the shell never copies, filters or redraws a frame.

## Presentation

- **Windows:** the core opens its own top-level game window, titled **Console**,
  and presents natively. The shell focuses it and owns it so it stays above the
  frontend window. OpenGL uses the GL/DXGI swapchain; Vulkan uses its own Win32
  swapchain. The shell never receives or reparents the picture.
- **Linux X11, Wayland and macOS:** the core opens its own SDL game window
  titled **Console** and presents through the backend's swapchain. On X11 the
  shell marks it transient for the frontend window so it stays above it. The
  Vulkan sink creates an X11, Wayland or MoltenVK Metal surface from that
  window.
- **Vulkan:** a Vulkan launch creates no OpenGL context. VGA/2D frames are
  uploaded into the Vulkan display image; the 3D path stays zero-copy. If the
  Vulkan device cannot be initialized or is lost later, the shell restarts the
  title with OpenGL. macOS MoltenVK is experimental: the Metal surface, VGA frame and
  triangle-list fan conversion work, and texture component swizzles use the
  pixel shader when image-view remapping is unavailable. The still xgu 3D sample
  and Smashing Drive (USA) render through Vulkan on macOS 26/MoltenVK 1.4.2;
  select OpenGL if a title fails on the MoltenVK path.
- **Headless:** the core renders off-screen into a shared-memory display sink for
  frame counting. See [Headless](Headless).

## Presentation filters

| Filter | Effect |
| --- | --- |
| Nearest | Crisp pixels, cheapest. |
| Bilinear | Softer edges. |
| Scanlines | Hard every-other-row light reduction. |
| CRT mask | Smooth CRT beam and aperture-grille R/G/B triad. |
| Sharp bilinear | Crisp source edges with a little bilinear smoothing. |
| CRT curved | CRT beam/grille plus barrel curvature and vignette. |
| Bicubic | Four-tap Catmull-Rom high-quality scaling. |
| Lanczos | Four-tap Lanczos-2 scaling with more edge definition. |
| Scale2x | Five-tap edge-aware pixel-art scaling. |
| CRT slot mask | Smooth beam with a staggered slot mask. |
| CRT shadow mask | Smooth beam with a diagonal RGB dot mask. |
| CAS | Five-tap contrast-adaptive sharpening. |
| FSR 1.0 | Twelve-tap EASU upscale plus a second RCAS sharpen pass. |

Every filter is selected by the shell but executed by the core's **GPU final
blit**. Nearest and bilinear change the sampler; masks and scalers run in a
fragment shader. The shell never copies or filters a frame. Masks use source
coordinates so the pattern stays stable; the scalers use four source taps per
axis, Scale2x the five-neighbour EPX rule, CAS five taps and FSR a two-pass EASU/RCAS
chain. If FSR's intermediate target cannot be created, the core falls back to
the nearest single-pass present rather than showing a black picture. The filter
is separate from the core's **Texture filtering** setting.

The filter, frame-rate limit and frame-skip choice resolve in the core as
launch argument, then shell command, then environment, then TOML, then the
built-in default. The core reports the winning values as `config` events.

With the secondary xbased core (Core2), all built-in filters are available:
nearest, bilinear, scanlines, sharp bilinear, bicubic, Lanczos, Scale2x, CAS,
FSR 1.0 and the four CRT profiles. Core2 maps the CRT profiles to xbased's
beam, curvature/vignette and aperture-grille, staggered slot or shadow-mask dot
patterns, and runs the remaining filters as xbased presenter shaders, so they
render as distinct filters. Core2 also honours the **Vertical sync** switch and
all **Presentation mode** choices when its manifest lists
`present-mode-advanced`: Auto follows the switch, VSync forces FIFO, and
Mailbox, Immediate and VRR choose the matching Vulkan mode with driver/surface
fallback. Core2 supports **Exclusive fullscreen** when its manifest lists
`exclusive-fullscreen`, switching to the display's largest mode on fullscreen
entry and falling back to borderless fullscreen when unavailable; a change
while a title runs applies live on both cores for the next fullscreen entry
(Core2 requires `exclusive-fullscreen-live`). Core2 also
supports **HDR output**, **HDR format**, **Paper white**, **Peak white** and
**Tone-map** when its manifest lists `hdr`: it selects HDR10 or scRGB with the
same scRGB -> HDR10 -> SDR fallback, keeps core overlays and shader presets on
an SDR intermediate, encodes that image in the final presenter pass, and keeps
screenshots, recordings, frame hashes and headless captures SDR-identical. Core2 supports
the **Aspect ratio** choices (Auto, Native, 4:3 and 16:9) and **Fit mode**
choices (Scale, Center and Stretch), including centered 1:1-pixel presentation
and native pixel aspect ratio; aspect ratio and fit changes apply live through
`DISPLAY ASPECT` on both cores (Core2 requires `present-aspect-fit`).

## Shader presets

On the Vulkan path, **Shader preset** selects a libretro `.slangp` preset
through the optional MPL-2.0 [librashader](https://github.com/SnowflakePowered/librashader)
runtime instead of the built-in filter. Both cores load the runtime dynamically
from **Settings → Graphics → Shader runtime** (`XGRID_LIBRASHADER`), beside the
core (`librashader.dll`, `librashader.so` or `librashader.dylib`), or the
platform library search; it is not linked or committed. An explicit override
must resolve to an existing regular file; an invalid path falls through to the
beside-the-core and platform search. Core2 uses the same override when its
manifest lists `shader-runtime`. Official Windows packages ship
`librashader.dll` beside each core executable; source builds can run
`pwsh -File scripts/fetch-librashader.ps1` (with `-Rid win-arm64` for ARM64) to
download the pinned release with SHA-256 verification into `core/dist/`.

The core prepass applies the DAC palette, crop and signed overscan to a
console-resolution target, runs the librashader chain at picture resolution and
then applies the user colour adjustments, HDR output and core overlays. It
replaces the built-in filter, FXAA, downsampling and FSR while active. Relative
names resolve in the current directory, beside the core (including its
`presets/` folder) and in `shaders/` under the core settings base path. Bundled
presets are `crt/crt-lottes.slangp`, `crt/crt-guest-advanced.slangp`,
`crt/crt-geom.slangp`, `subframe-bfi/crt-beam-simulator.slangp`,
`signal/ntsc-composite.slangp`, `signal/ntsc-svideo.slangp`,
`signal/ntsc-rf.slangp` and `signal/pal-composite.slangp`. Core2 maps the four
`signal/` names to its shipped xbased NTSC/PAL signal-chain presets and runs
them in the video-signal slot; its CRT and beam presets run in the tube slot.

The four `signal/` presets use DariusG's GPL-2.0-or-later `ntsc-simple` shader
as one viewport pass: NTSC composite, NTSC S-Video, NTSC RF and PAL composite.
They set the shader's `u_cable` (0 RF, 1 composite, 2 S-Video), `u_pal` and
`u_mode` parameters; `l_bw`, `c_bw` and `u_gain` are tunable through
**Shader preset parameters** (for example `l_bw=3.0;u_gain=1.2`). NTSC uses
`u_mode=0`; PAL composite uses `u_mode=1` for alternating line phase.

The CRT beam simulator receives librashader subframes when the display refresh
is a whole multiple (2 to 8 times, within 1%) of the console's 50 or 60 Hz
refresh at normal speed: the core presents one subframe per display refresh
with `total_subframes`/`current_subframe`, keeps the frame's preset input for
rescans and restarts a still frame's scan at the next console vblank. While
the beam runs, presentation follows the display refresh even if a lower
frame-rate limit is set. Other displays, fast-forward and non-Vulkan renderers
feed one subframe and the shader falls back to passthrough. Subframes remain
presentation-only. Core2's xbased presenter provides the same CRT beam
simulator subframe scheduling and fallback, including a warning event when the
display does not fit.

**Shader preset parameters** is a semicolon-separated `name=value` list for the
active preset's declared parameters, for example `shadowMask=1.5;maskstr=0.5`.
Empty resets the parameters to defaults. The settings are also
`present.preset` / `present.preset-params` (or `XGRID_PRESET` /
`XGRID_PRESET_PARAMS`, TOML `[display.quality] shader_preset` /
`shader_preset_params`) and `DISPLAY PRESET` / `DISPLAY PRESET-PARAMS` control
lines. `CONFIG RESET present.preset` clears the command layer. Core2 supports the same
`CONFIG` settings commands, seeding the base configuration layer from its launch
options and applying environment variables above it. Paths are limited
to 511 UTF-8 bytes and parameters to 4095 UTF-8 bytes. A per-title override can
choose **Off** to disable a global preset or **Defaults** to clear its global
parameters; an empty field without the checkbox inherits the global value. A
missing runtime, missing file or failed chain logs a warning, posts a
notification and falls back to the built-in filter until the path changes. Presets are presentation-only and are
not included in screenshots or recordings.

## Rendering settings

- **Renderer** — OpenGL, Vulkan (if compiled) or
  Null.
- **Preferred Vulkan GPU** - exact GPU name from the core log; empty selects the
  first compatible GPU. Core2 supports this when its manifest lists
  `vulkan-device`.
- **Internal resolution scale** — 1–6 or 8×.
- **Texture filtering** - linear or nearest.
- **Anisotropic filtering** - 0 (guest request only) or 2, 4, 8, 16 times;
  raises mipmapped linear guest textures and keeps the guest's larger request,
  capped by the GPU.
- **Presentation FXAA** - core edge anti-aliasing in the final shader.
- **Downsampling** - Off, 1x, 2x or 4x: averages the internal frame down to
  that multiple of the console resolution on the GPU before scaling.
- **Shader preset** and **Shader preset parameters** - Vulkan only `.slangp`
  preset path/name and optional `name=value;...` tuning; empty uses the
  built-in filter and resets the preset parameters.
- **Shader runtime** - optional librashader library path; empty searches beside
  the core and the platform library path. Core2 supports this when its manifest
  lists `shader-runtime`.
- **Aspect ratio** - auto, native, 4:3, 16:9.
- **Fit mode** — scale, center, stretch.
- **AV pack** — reported video output.
- **Vertical sync**, **Presentation mode**, **HDR output**, **HDR format**, **Paper white**, **Peak white**, **Tone-map**, **Start fullscreen**, **Exclusive fullscreen**.
  The HDR row reports whether the primary display supports HDR, whether
  Windows HDR is enabled and, when Windows reports it, the desktop SDR white
  level. Paper white defaults to **Auto (match display)**; the core performs its
  own surface probe at launch. Core2 supports these controls when its manifest
  lists `hdr`; otherwise the row is hidden and the launch plan disables HDR.
  Both cores apply presentation mode and Vertical sync changes to the running
  core live through `CONFIG SET` (Core2 needs `present-mode-advanced` for
  advanced explicit modes); Vertical sync drives the auto mode as FIFO or
  immediate. Core2 also applies HDR changes live when it lists `hdr`; the
  primary core applies HDR on the next launch. The Activity page and headless
  reports show the presentation and HDR modes actually selected after fallback.
- **Frame-rate limit** - Auto is the default for new settings; it follows the
  active display refresh and re-resolves on display or fullscreen changes
  (unknown refresh falls back to 60 fps), or pick Unlimited or a fixed
  30/60/90/120/144/240 fps cap on presentation. Unchanged frames are not
  re-presented, so an idle screen waits for the next guest frame or surface
  update; the counters-only headless benchmark keeps the continuous path. At normal
  speed the guest clock is unchanged; fast-forward scales both the guest virtual
  clock and the limit. The core also draws a speed badge
  (`Fast-forward x4`/`x8` and a brief `Normal speed (1x)` on return) over its
  picture. Core2 supports the same limit through the manifest feature
  `frame-rate-limit` and paces its own Vulkan presentation.
- **Skip missed frames** — on by default; drop late presentations instead of
  showing a catch-up burst. Applies only with an effective frame-rate limit.
  Core2 supports this through the manifest feature `frame-skip`.

A renderer the core was not built with is hidden; a saved choice falls back to
OpenGL. Vulkan keeps compiled shaders and its pipeline cache in
`xemu/vulkan-cache/`; later sessions reuse them.

## Colour and geometry

The core applies these in its final blit, after the Xbox DAC palette:

- **Brightness**, **contrast**, **saturation** - -100 to 100%; 0 is neutral and
  -100 saturation is greyscale.
- **Gamma** - 50 to 300%; 100 is neutral.
- **Integer scaling** - whole-multiple scaling of the aspect-corrected picture,
  centred with black borders. It overrides stretch fit.
- **Overscan** - -20% to 20%: positive values hide that share of every edge,
  negative values add an underscan border.
- **Per-edge crop** - cut up to 96 console pixels from left/right and 72 from
  top/bottom; the remaining picture fills its place without stretching and
  keeps its cropped aspect ratio.

The core applies changes live through the control channel. Screenshots and
recordings include the colour, FXAA, downsampling, overscan and crop settings;
integer scaling and the Vulkan shader preset chain only change the presented
window and are not part of captures.

## Fullscreen

**F11** toggles fullscreen on the core's game window while a game runs, and on
the shell when it does not. The game window also handles **F11** and
**Alt+Enter**, and forwards **Esc** to the shell so the same sequence runs from
either window. The toolbar's fullscreen button focuses the game window and
leaves the shell open behind it. In the fullscreen shell, **Esc** pauses a
running game and leaves fullscreen; the next **Esc** stops the game and shows
the library, and the next closes XGrid. With no game running, **Esc** leaves
fullscreen outside the library and closes XGrid from the library. On Windows the
active fullscreen shell covers the taskbar; switching to another window releases
it.

Start XGrid with `-f`, `-fullscreen` or `--fullscreen` and a disc or
`--autostart` to open the **game window** fullscreen with the shell windowed
behind it. With no console autostart, the switch opens the shell fullscreen.

## Screenshots and statistics

**F8** or **Shot** in the main toolbar saves a PNG to `<data>/screenshots/`.
The core captures its own picture and the shell requests it through the control
channel. `F8` also works in the core's own game window; the shell announces the
saved file. Only when no console is running does the shell capture its own
window. Use **Gallery** or **View → Screenshots** to browse the gallery page;
click a capture to open it or use **Refresh** to re-read the folder.

**Settings → Graphics → Diagnostics Overlay** (or **View → Diagnostics Overlay**)
draws a larger core-side panel with guest and output frame rates, the display
refresh rate, the active presentation and HDR modes, guest frame times and
p95/p99/1% low, present lateness, draw calls, cache counters, VRAM, the renderer,
audio statistics and the core process's host CPU and thread count. At Standard
detail it adds a frame-time graph; at Full detail it adds a frame-rate graph.

**Settings → Graphics → Stats Overlay** (or **View → Stats Overlay**) draws the
5DO-style performance panel at the top left: presented/target rate, guest rate,
display refresh and presentation/HDR mode, late presents, rolling p50/p95/p99
and maximum presented-frame time, dropped frames, cadence, guest and present
timing, audio counters, host CPU and a rolling frame-time graph with an amber
target line and red late frames. It keeps the newest 300 presented-frame
intervals; the stats graph is hidden at Compact detail.

If more than one is on, the stats panel takes precedence over diagnostics, and
diagnostics replaces the one-line FPS overlay. The one-line FPS overlay stays
compact until Detail is Full. **Overlay detail** chooses the amount of text and
graphs, and **Overlay corner**, **scale**, **opacity**, **update interval** and
**margin** place the panel. All of these apply live and are saved in the shell
settings. The **Input Display Overlay** shows live pad buttons, sticks and
triggers and does not appear in screenshots or recordings.

Core2 (xbased) draws the same FPS, diagnostics, stats and input overlays with
the same style controls through xbased's overlay layer. Its manifest lists
`overlay-diagnostics`, `overlay-stats`, `overlay-input` and `overlay-style`, and
its diagnostics panel shows the presentation cadence, frame-limit, audio, RAM,
title and frame counters Core2 tracks.

**F9** records the core picture to an MP4 video (MJPEG AVI without x264). The
picture path is the same as a screenshot: the core samples its composed frame
and writes the file. See [Video recording](Recording).

**Settings → Graphics → Frame-rate overlay** (also **View → FPS Overlay**) draws
present rate and average frame time. The same tab sets the presented frame-rate
limit and whether missed frames are skipped. All of these apply live in the
running core, and the overlays never appear in screenshots or recordings.

## Performance

- Lower **Internal resolution scale** first.
- Prefer **OpenGL** unless another backend is stable for your titles.
- Leave **Vertical sync** off unless you see tearing.
- Keep filters and the overlay in the core.

If the picture is black, check **Activity**, confirm the core is running, try
OpenGL at scale 1, and set **AV pack** to **HDTV**.

Full guide: [Display and filters](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/display.md).
