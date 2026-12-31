# Display and filters

The core owns the emulator's picture. It renders and presents with its own
swapchain in a separate game window; the Avalonia shell provides the window
manager, layout and controls but never receives, copies, filters or redraws a
frame.

## How the picture is presented

XGrid follows the RPCS3 model: the shell is the manager, and launching a game
opens the core's own top-level **game window**, titled **Console**, above the
frontend window. The shell does not host, embed or reparent the picture.

- The core creates and owns the window, its swapchain and the final blit. The
  shell performs no per-frame work and never receives a frame.
- The shell focuses the game window on launch and keeps it above the frontend
  window while both are visible (an owned window on Windows, a transient window
  on X11). The library, settings, log, screenshots and save-state controls stay
  in the main window.
- Because the window is a normal top-level window, both backends present
  natively: Vulkan through its own swapchain, OpenGL through the GL/DXGI
  swapchain. There is no child-window or cross-API bridge.
- Xbox pads are still published by the shell through the portable input sink;
  the keyboard and the core's own shortcuts are handled by the game window. A
  Chihiro cabinet reads its keyboard, mouse and gamepad from the core directly.
- Closing the game window stops the console. **Stop** in the shell does the same.
- Headless runs publish frames into a named shared section for frame counting
  and do not open a window.

There is no child-window path: child-window swapchains cannot present Vulkan
reliably, so the core's window is always a normal top-level window.

### Renderer backends

The presentation path is the same for every backend: the renderer publishes a
frame surface through the core's frame sink, and the sink filters and presents
it. The shell still receives no frame.

- **OpenGL** publishes a GL texture. On Windows the sink presents it through a
  D3D11/DXGI swapchain (`ui/win32-dxgi-present.cc`); elsewhere it uses the GL
  swapchain.
- **Vulkan** publishes its display image directly and runs the same filter
  shader in its own Vulkan command buffers and swapchain
  (`ui/xemu-vk-present.cc`). The image is read back for screenshots and for the
  headless shared-memory sink; no GL texture is involved.
- **NULL** has no picture; the shell shows the stopped state.

Vulkan presentation is now a real Vulkan path: the game window owns a Vulkan
swapchain, the filter/colour/geometry pass runs in Vulkan, and the picture never
touches the CPU. The sink creates the surface from the SDL window on Win32, X11,
Wayland and macOS (MoltenVK Metal). A Vulkan launch creates no OpenGL context;
VGA/2D frames are converted and uploaded into the Vulkan display image, while
the 3D path stays zero-copy. With vsync off the swapchain uses `IMMEDIATE`
(falling back to `MAILBOX`), so the picture is not capped at the display
refresh. The **Presentation mode** setting can request VSync (`FIFO`), Mailbox,
Immediate or VRR explicitly; **Auto** follows the Vertical sync toggle. Core2
supports the same choices when its manifest lists `present-mode-advanced`; an
unsupported mode falls back through mailbox, immediate and FIFO. VRR uses
immediate presentation and leaves the refresh variation to the GPU driver and
Windows; `VK_KHR_present_wait`, when available, keeps two frames in flight so
the core does not run ahead of the display. The image is read back only for
screenshots, recording and headless output; headless runs deliver
it through the shared-section sink.
If the Vulkan device cannot be initialized or is lost later, the shell
relaunches the title with OpenGL instead of leaving a failed launch. macOS
MoltenVK is experimental: the Metal surface and VGA/2D frame present, fan draws
are converted to indexed triangle lists, and texture component swizzles run in
the pixel shader where the driver cannot remap image views. The still xgu 3D
sample and Smashing Drive (USA) render through Vulkan on macOS 26/MoltenVK
1.4.2; select OpenGL if a title fails on the MoltenVK path.

## Presentation filters

Filters are implemented in the core's final blit shader; the shell only selects
one.

| Filter | Effect |
| --- | --- |
| **Nearest (sharp)** | Nearest-neighbor sampling. Crisp pixels, cheapest. |
| **Bilinear (smooth)** | Bilinear upscale. Softer edges. |
| **Scanlines** | Nearest sampling plus a hard every-other-row light reduction. |
| **CRT mask** | Smooth CRT beam and aperture-grille R/G/B triad. |
| **Sharp bilinear** | Crisp source-pixel edges with a little bilinear smoothing. |
| **CRT curved** | The CRT beam/grille plus barrel curvature and corner vignette. |
| **Bicubic (smooth)** | Four-tap Catmull-Rom scaling for a softer, high-quality picture. |
| **Lanczos (crisp)** | Four-tap Lanczos-2 scaling with more edge definition. |
| **Scale2x (pixel art)** | Five-tap edge-aware scaling for crisp pixel-art edges. |
| **CRT slot mask** | CRT beam with a staggered slot mask. |
| **CRT shadow mask** | CRT beam with a diagonal RGB dot mask. |
| **CAS (sharpen)** | Five-tap contrast-adaptive sharpening. |
| **FSR 1.0 (EASU+RCAS)** | Twelve-tap edge-adaptive upscale followed by RCAS sharpening. |

Every filter is selected by the shell but **executed by the core's GPU final
blit**. Nearest and bilinear change the GPU sampler; the masks and scalers run
as a fragment shader. The shell never receives, copies or filters a frame.
The mask filters use source-resolution coordinates, so the scanline/grille
pattern stays stable at any window size. The scalers sample the source texture
with four taps per axis. Scale2x uses the five-neighbour EPX rule and CAS five taps.
FSR 1.0 is the exception: EASU writes a full-size intermediate texture and RCAS
sharpens it in a second GPU pass, so the picture never leaves the core. If the
intermediate target cannot be created, the core presents the source through the
nearest single-pass path instead of leaving a black window. Nearest, bilinear,
sharp bilinear, CAS and the CRT profiles are cheap; bicubic
and Lanczos do 16 texture fetches per fragment, and FSR does 12 taps plus a
five-tap sharpen. The filter is a core setting; the core's **Texture
filtering** setting is separate.

## Shader presets

On the Vulkan path, **Shader preset** selects a libretro/Vulkan `.slangp` shader
preset instead of the selected built-in presentation filter. The preset runs in
the core through the optional [librashader](https://github.com/SnowflakePowered/librashader)
runtime (MPL-2.0). The runtime is not linked or committed to the repository:
both cores load it from **Settings → Graphics → Shader runtime**
(`XGRID_LIBRASHADER`), from beside the core (`librashader.dll`,
`librashader.so` or `librashader.dylib`), or through the platform library
search. An explicit override must resolve to an existing regular file; an
invalid path falls through to the beside-the-core and platform search. Core2
uses the same override when its manifest lists `shader-runtime`. Official
Windows packages ship `librashader.dll` beside `XGridCore.exe` and
`XGridCore2.exe`; source builds can run `pwsh -File scripts/fetch-librashader.ps1`
(pass `-Rid win-arm64` for the ARM64 build) to download the pinned Windows
release with SHA-256 verification into `core/dist/`. On Linux and macOS, build
librashader from source and place the library beside `XGridCore` / `XGridCore2`
(or select it in **Shader runtime**).

The core prepass converts the display image through the Xbox DAC palette, active
crop and signed overscan into a console-resolution RGBA8 target; librashader runs
the preset's passes into a picture-rect target; the final core pass applies the
user colour adjustments, HDR output and core-drawn overlays. While a preset chain
is active it replaces the built-in presentation filter, FXAA, downsampling and
FSR. The shell only chooses the preset and parameters and never receives or
processes a frame.

The CRT beam simulator receives librashader subframes on the Vulkan path. When
its preset is active, the display refresh is a whole multiple (2 to 8 times,
within 1%) of the console's 50 or 60 Hz refresh, and the emulator is at normal
speed, the core presents one subframe per display refresh with
`total_subframes` and `current_subframe`, keeps the frame's preset input for
the scan and rescans a still frame at the next console vblank. Presentation
follows the display refresh while the beam runs, even if a lower frame-rate
limit is configured. Other displays, fast-forward and non-Vulkan renderers
feed one subframe and the shader falls back to passthrough. Subframes are
presentation-only, like the preset chain itself. Core2 supports the same
beam-simulator subframes and fallback on its xbased Vulkan presenter.

Relative names are resolved in the current directory, beside the core (including
its `presets/` folder) and in `shaders/` under the core settings base path.
Absolute paths are used directly. Eight presets are bundled under
`core/xgrid-core/presets/` and copied beside the core (Core2 maps the four
`signal/` names to its shipped xbased NTSC/PAL signal-chain presets, with CRT
and beam presets in its tube chain):

| Bundled preset | Look |
| --- | --- |
| `crt/crt-lottes.slangp` | Timothy Lottes CRT scanline and mask shader. |
| `crt/crt-guest-advanced.slangp` | Adjustable guest CRT with mask, bloom and LUT controls. |
| `crt/crt-geom.slangp` | Curved CRT geometry with scanlines and aperture mask. |
| `subframe-bfi/crt-beam-simulator.slangp` | Blur Busters beam simulator. A display refresh that is 2 to 8 times the console's 50 or 60 Hz refresh (for example 120 or 240 Hz for 60 Hz games) gets one subframe per refresh; other displays receive one subframe and fall back to passthrough. |
| `signal/ntsc-composite.slangp` | NTSC composite video signal: luma/chroma bandwidth limiting, dot crawl and cross-colour. |
| `signal/ntsc-svideo.slangp` | NTSC S-Video: separated luma and chroma with less cross-colour. |
| `signal/ntsc-rf.slangp` | NTSC RF/antenna signal: composite plus RF carrier drift and jitter. |
| `signal/pal-composite.slangp` | PAL composite video signal with line phase alternation. |

The four `signal/` presets use DariusG's GPL-2.0-or-later `ntsc-simple` shader
as one viewport pass. They select the shader's cable model (RF, composite or
S-Video) and PAL mode; the shader parameters `l_bw` (luma bandwidth), `c_bw`
(chroma bandwidth) and `u_gain` (chroma gain) remain available in **Shader
preset parameters**, for example `l_bw=3.0;u_gain=1.2`. NTSC presets use
`u_mode=0` (about 213 cycles per 640-pixel line); PAL composite uses `u_mode=1`
so the shader alternates line phase between neighbouring lines. The signal
presets are single-pass over the core's console-resolution presentation target
and run at full window resolution.

**Shader preset parameters** is a semicolon-separated `name=value` list matching
the active preset's declared parameters (for example
`shadowMask=1.5;maskstr=0.5` or `hardScan=-8;shadowBrightness=1.2`). Spaces
around names and values are ignored; an empty value resets every parameter to
the preset's defaults. Unknown names and non-numeric values are ignored.

The same choices are available in the core's runtime settings and control
channel:

- TOML `[display.quality]`: `shader_preset` and `shader_preset_params` (the shell
  omits them when empty).
- Environment: `XGRID_PRESET` and `XGRID_PRESET_PARAMS`.
- Runtime settings: `present.preset` and `present.preset-params`.
- Control lines: `DISPLAY PRESET [base64 path]` and
  `DISPLAY PRESET-PARAMS [base64 params]`; without a value they disable the
  preset / reset the parameters on the command layer.
- `CONFIG SET present.preset=<value>` sets the command layer and
  `CONFIG RESET present.preset` clears it back to the environment, TOML or
  default; `present.preset-params` works the same way. An empty `DISPLAY PRESET`
  or `DISPLAY PRESET-PARAMS` sets an empty value on the command layer (disabling
  the preset or restoring the preset defaults), while `CONFIG RESET` removes that
  layer. Core2 supports the same settings commands; its launch options seed the
  base configuration layer and environment variables apply above it.

The limits are 511 UTF-8 bytes for a preset path and 4095 UTF-8 bytes for the
parameter list. A per-title override can explicitly disable a global preset
(**Off**) or clear its global parameters to the preset defaults (**Defaults**)
while an empty field without the checkbox inherits the global choice. If the
runtime is missing, the path is not found or the chain
cannot be built, the core logs a warning, posts a notification and falls back to
the selected built-in filter until the path changes. Other backends (OpenGL and
Null) ignore the preset and keep the built-in filter. Shader presets are
presentation-only: screenshots and recordings capture the core's display image
without the preset chain.

## Core rendering settings

These belong to the emulator and affect the picture before the final blit:

- **Renderer** - Auto, OpenGL, Vulkan (when compiled) or Null. Auto picks
  Vulkan when the selected core reports it and otherwise uses OpenGL.
- **Preferred Vulkan GPU** - exact physical device name from the core log;
  empty selects the first compatible Vulkan GPU. Core2 supports this when its
  manifest lists `vulkan-device`.
- **Shader runtime** - optional librashader library path; empty looks beside
  the core and then on the platform library path. Core2 supports this when its
  manifest lists `shader-runtime`.
- **Internal resolution scale** - 1, 2, 3, 4, 5, 6 or 8 times the guest
  resolution. Higher scales cost GPU time and memory.
- **Texture filtering** - linear or nearest.
- **Anisotropic filtering** - host override from 0 (guest request only) or
  2, 4, 8 and 16 times. For mipmapped, linear-filtered guest textures the
  host value raises the effective anisotropy to at least that level; the
  guest's own larger request is kept and the GPU's limit caps the result.
  The override is applied in both OpenGL and Vulkan texture bindings.
- **Presentation FXAA** - edge-directed anti-aliasing in the core's final
  presentation shader. It smooths jagged source edges without touching the
  guest picture, works alongside the built-in scalers, CRT profiles and CAS,
  and is a no-op for FSR (whose EASU/RCAS path already filters edges).
- **Downsampling** - Off, 1x, 2x or 4x. When the internal resolution is
  higher than the chosen target (`640x480` times 1, 2 or 4), the core first
  averages the internal frame down to that GPU target with a box filter and
  then scales it to the window. This keeps smoother edges and the original
  look while the final blit still does all the presentation. It costs one
  extra GPU pass and only applies when the internal scale is above the
  target. While a shader preset is active, its own console-resolution prepass
  handles downsampling instead.
- **Shader preset** and **Shader preset parameters** - Vulkan only. Select a
  `.slangp` preset by absolute path, path relative to the core, or bundled name,
  and optionally tune its declared parameters. See [Shader presets](#shader-presets).
- **Window startup size** - the core game window's startup size (`640x480` by default).
- **Vertical sync** — off by default for low latency.
- **Presentation mode** - Vulkan only: Auto follows Vertical sync; VSync, Mailbox,
  Immediate and VRR are explicit choices. VRR is driver-paced and falls back to
  immediate or mailbox when the surface does not offer it. When
  `VK_KHR_present_wait` is available, the core keeps two frames in flight and
  waits for the display before rendering the next one; a bounded timeout falls
  back to the driver's pacing. For VRR, leave the frame-rate limit Unlimited or
  at the display's maximum; a lower cap fixes the cadence and defeats the
  variable refresh. Vertical sync controls the auto mode (FIFO when on,
  immediate/mailbox fallback when off). On Core2 the shell applies a mode or
  Vertical sync change to the running core live through `CONFIG SET
  present.mode` (advanced explicit modes need the `present-mode-advanced`
  manifest feature); the primary core applies them on the next launch. The
  Activity page and headless reports show the mode the core actually selected
  after fallback.
- **HDR output** - Vulkan only and off by default. On a display that supports
  HDR, enable Windows HDR first, then select **HDR output**. **HDR format**
  chooses 10-bit HDR10 (BT.2020 PQ) or 16-bit scRGB (linear, 80-nit reference
  white); scRGB falls back to HDR10 and then SDR when the surface lacks the
  format. **Paper white** maps ordinary SDR white into the HDR range.
  **Auto (match display)** follows the desktop SDR white level reported by
  Windows, falling back to 200 nits; a fixed value overrides it. **Peak white**
  sets the highlight ceiling. **Tone-map** chooses **Clip at
  peak** (highlights clip at the ceiling) or **Soft roll-off** (highlights
  compress smoothly below it, leaving ordinary SDR white unchanged). If neither
  HDR format is available, or Windows HDR is off for the game window's display,
  the core logs the fallback and stays on SDR. The Settings page reports whether
  the current display supports HDR, whether Windows HDR is enabled and, when
  Windows reports it, the desktop SDR white level.
  Screenshots and recordings read the SDR display image, so they are unchanged.
  Core2 supports the same HDR controls when its manifest lists `hdr`. It
  selects HDR10 or scRGB with the same scRGB -> HDR10 -> SDR fallback, encodes
  an SDR window image (including filters, presets and overlays) in the final
  presenter pass, and keeps screenshots, recordings, frame hashes and headless
  captures on the SDR image. On Core2, changing HDR output, format, white
  points or tone-map while a title runs applies live through `CONFIG SET
  present.hdr*` when the manifest lists `hdr`; the primary core applies them on
  the next launch. A manifest without `hdr` hides the controls and the launch
  plan disables HDR for that launch.
- **Frame-rate limit** - how often the core presents the latest guest frame.
  **Auto** is the default for new settings; it follows the active display
  refresh and re-resolves when the display or fullscreen mode changes, falling
  back to 60 fps while the refresh is unknown. **Unlimited** presents new guest
  frames as fast as the host allows; **60 fps** is a fixed real-time target.
  An unchanged picture is not re-presented: the core waits for a new guest
  frame, surface update or capture/overlay refresh, so an idle screen stays
  idle. The counters-only headless benchmark sink keeps the historical
  continuous presentation pace for throughput comparisons.
  At normal speed the guest clock is unchanged; fast-forward scales both the
  guest virtual clock and the limit. The core also draws a speed badge
  (`Fast-forward x4`/`x8` and a brief `Normal speed (1x)` on return). Core2
  supports the same limit through the manifest feature `frame-rate-limit`;
  its host paces its own Vulkan presentation while the guest keeps its clock.
- **Skip missed frames** — on by default; when an effective frame-rate limit is
  set and the host is late, drop the missed presentations instead of showing
  them in a burst. Core2 supports this through the manifest feature
  `frame-skip`.
- **Start fullscreen** and **Exclusive fullscreen**. Exclusive fullscreen
  switches to the display's largest mode whenever the core enters fullscreen
  (startup, F11, Alt+Enter or the fullscreen command) and falls back to
  borderless fullscreen if the mode is unavailable. Core2 supports it when its
  manifest lists `exclusive-fullscreen` and applies changes live for the next
  fullscreen entry when it lists `exclusive-fullscreen-live`.
- **Aspect ratio** — auto, native, 4:3 or 16:9.
- **Fit mode** — scale, center or stretch.
- **AV pack** — the video output reported to the guest.

When the core reports that Vulkan is not compiled in, XGrid removes Vulkan from
the renderer list and coerces a saved Vulkan choice to OpenGL with a warning in
the Activity log. Each title
has its own `xemu/shader-cache/<title>/` folder for OpenGL and Vulkan
shaders and pipeline caches; the first session compiles and later sessions reuse
the files.

## Colour and geometry

These are core final-blit settings. They run on the GPU after the Xbox DAC
palette, so the shell still never receives, copies or filters a frame.

- **Brightness**, **contrast** and **saturation** are percentages from -100 to
  100. 0 is neutral; -100 saturation is greyscale.
- **Gamma** is a percentage from 50 to 300. 100 is neutral; higher values
  brighten midtones.
- **Integer scaling** uses the largest whole multiple of the aspect-corrected
  picture that fits and centres it with black borders. It overrides stretch fit;
  if the window is smaller than one whole multiple, the normal fractional fit is
  used.
- **Overscan** - a signed percentage from -20 to 20. Positive values hide
  that percentage of every picture edge like a TV; negative values add an
  underscan border of that percentage instead.
- **Per-edge cropping** - left and right crop up to 96 console pixels; top
  and bottom crop up to 72. The remaining region fills its place without
  being stretched, and the picture placement uses the cropped aspect ratio.
- **Presentation FXAA** - optional edge smoothing applied by the core shader.
- **Downsampling** - optional 1x, 2x or 4x box downsample target before the
  final scale.
- **Anisotropic filtering** - optional host override applied to guest
  textures by the renderer.

Colour and geometry changes apply live; the shell sends the values over the
control channel. Core2 also applies aspect ratio and fit mode changes live
through `DISPLAY ASPECT` when its manifest lists `present-aspect-fit`; the
primary core applies them on the next launch. Screenshots and recordings use the same final-blit shader, so
they include the colour adjustments, FXAA/downsampling, per-edge crop and
signed overscan. Integer scaling affects the windowed presentation only. Vulkan
shader presets are presentation-only and are not part of screenshots or
recordings.

## Frame-rate, diagnostics and stats overlays

All three overlays are core features. The core rasterises the panel and
composites it over its own picture; the shell only selects the options. No frame
reaches Avalonia and the overlay is never written into a screenshot or
recording.

- **Frame-rate overlay** prints the presented frame rate and average present
  time.
- **Diagnostics overlay** prints the guest flip rate and frame time, presented
  rate, p95/p99 and 1% low, present lateness, display refresh, Vulkan present
  mode and HDR mode, draw calls, VRAM, renderer, audio counters, cache counters,
  frame count and the core process's host CPU and thread count.
- **Stats overlay** is the 5DO-style performance panel, drawn at the top left of
  the picture by default. It prints presented/target frame rate, guest rate,
  display refresh and presentation/HDR mode, late-present count; p50/p95/p99
  and maximum presented-frame time, dropped-frame count and mean cadence over a
  rolling 300-frame window; guest frame time, presented interval, audio mode and
  underruns and host CPU; and a rolling presented-frame-time graph with an amber
  target line and red late-frame segments. An interval counts as dropped when it
  exceeds 1.5 times the target period. The toggle applies live through
  `DISPLAY STATS-OVERLAY` and `present.stats-overlay`, and the shell's **View**
  menu and **Settings → Graphics** page only call it on or off.

**Overlay detail** controls how much is drawn:

| Detail | Diagnostics overlay | Stats overlay | Diagnostics graphs |
| --- | --- | --- | --- |
| **Compact** | Headline counters only | Three text lines | None |
| **Standard** | Every counter | Three text lines and frame-time graph | Frame-time graph |
| **Full** | Every counter | Three text lines and frame-time graph | Frame-time and frame-rate graphs |

The one-line frame-rate overlay stays a single line at Compact and Standard;
**Full** adds the graphs. The diagnostics frame-time graph samples the guest
frame time with a 16.7 ms guide; its frame-rate graph samples the presented
rate. The stats graph samples presented-frame intervals over the newest 300
frames. The diagnostics graphs keep the latest 120 samples.

**Overlay corner**, **scale**, **opacity**, **update interval** and **margin**
control the panel. Scale **Automatic** follows the game window height; a fixed
1x to 4x keeps the text size stable. The update interval is the minimum time
between panel rebuilds (100-2000 ms), so a slow interval costs almost nothing
while the counters still update. All six options apply live through the control
channel and are stored in `settings.json`; they are also accepted by the core's
`DISPLAY OVERLAY-*` control lines and the `present.overlay-*` runtime settings.

## Fullscreen

- With a game running, **F11**, the toolbar's **Fullscreen** button and
  **Emulation → Fullscreen** toggle the **core's own game window**. The shell
  sends a fullscreen command through the control channel, and the core changes
  its window and swapchain. The shell stays open behind the game window, and
  the game window takes focus so the keyboard drives the console.
- The game window handles **F11** and **Alt+Enter** itself, and forwards **Esc**
  to the shell so the pause/stop/close sequence below runs from either window.
- With no game running, the same controls toggle the shell window instead and
  hide the shell chrome (menu, toolbar, header, transport strip, log dock and
  status bar).
- In the fullscreen shell, **Esc** pauses a running game and returns to the
  windowed shell. The next **Esc** stops the console and shows the library; the
  next closes XGrid.
- With no game running and the shell fullscreen, **Esc** leaves fullscreen
  outside the library and closes XGrid from the library.
- A console that cannot pause leaves fullscreen on the first press; the next
  press stops the console and shows the library.
- On Windows the active fullscreen shell covers the taskbar. Switching to
  another window releases it, so dialogs and other applications stay reachable.

The shell fullscreen mode is separate from the core's **Start fullscreen** and
**Exclusive fullscreen** settings. Use `F11` when you only want to leave
fullscreen during play.

Starting XGrid with `-f`, `-fullscreen` or `--fullscreen` and a disc or
`--autostart` opens the **game window** fullscreen and keeps the shell windowed
behind it, so the game takes the foreground. With no console autostart, the same
switch opens the shell fullscreen. The switch is a session override of **Start
fullscreen** and is not saved.

## Screenshots

**F8**, **Shot** in the main toolbar, or **View → Save Screenshot** saves a PNG
of the console picture to `<data>/screenshots/`.

- The core writes the capture itself (`xemu-YYYY-MM-DD-HH-MM-SS.png`) through
  the control channel. The game window's picture is captured without the shell
  reading frames.
- `F8` is also handled inside the core's own game window. The shell announces
  the saved file when the core reports it.
- Only when no console is running does the shell capture its own window
  (`screenshot-YYYYMMDD-HHMMSS.png`).

Open the folder with **View → Open screenshots folder**. See
[Screenshots](screenshots.md) for file names and sharing notes.

Open **View → Screenshots** to browse captures in the dedicated gallery page.
Click a picture to open it, right-click for **Open folder**, **Open** and
**Delete**, use **Refresh** to re-read the folder, or **Open folder** to browse
the PNGs.

**F9** records the core picture to an MP4 video (MJPEG AVI without x264). The
core samples the same composed texture; the shell never receives frames. See
[Video recording](recording.md).

## Pause, frame step and fast-forward

- **P** (or **Emulation → Pause / Resume**) stops the machine on the next frame
  boundary and keeps the last picture on screen with a **Paused** badge.
- **F10** advances exactly one frame while paused.
- **Space** cycles fast-forward **4x → 8x → normal** while a game runs. The
  shell sends the change through the control channel, with the core window's
  registered speed message as a fallback. The game window handles the core's
  keyboard shortcuts; the shell keeps its own menu and controller shortcuts. The
  core draws a speed badge (`Fast-forward x4`, `x8` or another control-channel
  multiplier, then a short `Normal speed (1x)` notice on return) over its own
  picture.

Pause and frame step work through the control channel through the core control
channel. See [Playing games](playing-games.md).

## FPS, diagnostics, stats and pacing

The core draws the **Frame-rate overlay**, **Diagnostics Overlay**, **Stats
Overlay** and **Input Display Overlay** itself, over its own picture, when
**Settings → Graphics** or the **View** menu enables them. All are presentation
features selected through the control channel; the shell never reads or draws a
frame. The overlays are composited after every presentation filter, are not
recorded, and do not appear in screenshots.

On Core2 (xbased), the same four overlays and all six style options are drawn
through xbased's own overlay layer. Core2 advertises `overlay-diagnostics`,
`overlay-stats`, `overlay-input` and `overlay-style` in its manifest; its
diagnostics panel reports the counters Core2 tracks (presented cadence, frame
limits, audio, RAM, title and frame counters) rather than the primary core's
shader-cache and host-usage rows. Core2 reads the overlay toggles and style from
the launch environment (`XGRID_*_OVERLAY`, `XGRID_OVERLAY_*`) and applies live
`DISPLAY DIAGNOSTIC`, `DISPLAY STATS-OVERLAY`, `DISPLAY INPUT-OVERLAY` and
`DISPLAY OVERLAY-*` changes.

- **Frame-rate overlay** shows the presented frame rate and the average present
  frame time.
- **Diagnostics Overlay** adds configured and resolved frame-rate limits, guest
  and output rates, guest frame times with p95/p99 and a 1% low, present
  lateness, draw calls, shader/pipeline cache hits, misses, compile times and
  evictions, VRAM, the renderer, the audio mode, format, buffer length, engine
  or callback period, queued frames and underruns, texture uploads, surface download/upload
  traffic and surface-to-texture fallbacks.
- **Stats Overlay** is the 5DO-style performance panel at the top left: presented
  and target rate, guest rate, display refresh and presentation/HDR mode, late
  presents, rolling p50/p95/p99/max present-frame time, dropped frames, cadence,
  guest and present timing, audio counters, host CPU and a rolling frame-time
  graph with a target line and red late frames.

All toggles apply live through the control channel. The shell's **Activity** page
shows the same counters as text, including dedicated cache and audio lines.

The core also draws a compact speed badge on its own picture, independent of
the overlay toggles: **Fast-forward x4** (or **x8** and other multipliers
selected over the control channel) while fast-forward runs, and **Normal speed
(1x)** for a couple of seconds after returning to real time. It uses the same
corner, scale, opacity and margin as the core overlays and is never recorded or
written into a screenshot.

**Frame-rate limit** caps presented frames per second. **Auto** is the default
for new settings; it resolves to the active display refresh (rounded to the
nearest whole Hz) and re-resolves on display or fullscreen changes. It falls
back to 60 fps while the display does not report a refresh rate, and the
resolved cap appears in Activity and the diagnostics overlay. **Unlimited**
presents as
often as the host allows; the fixed choices (30, 60, 90, 120, 144 and 240 fps)
limit presentation only. At normal speed the emulated machine keeps its own
clock, so a frame-rate limit changes presentation rate, not game speed or
audio. Fast-forward scales the guest virtual clock and the presentation limit
with the speed multiplier, so a 60 fps choice presents up to 240 fps at 4×.

**Skip missed frames** changes what happens when the host cannot keep up with a
resolved limit. With skipping off, the core catches up by presenting the late
frames back-to-back. With skipping on, it drops the missed deadlines and resumes
at the next interval, trading smoothness for a lighter, more even render load.
The option has no effect while the limit is **Unlimited**; Auto resolves to an
effective cap (60 fps when the refresh is unknown), so skipping still applies.

The shell only selects these values; pacing and skipping run in the core's
render loop. Changes apply live through the control channel.

## Performance notes

- The core's own game window presents directly; the shell adds no per-frame work.
- Prefer **OpenGL** unless your build reports Vulkan and that backend is stable
  for your titles.
- Lower **Internal resolution scale** first when frames are slow.
- A Vulkan shader preset adds a prepass plus every pass in the preset; try a
  simpler preset or the built-in filters if frame time rises.
- Set a **Frame-rate limit** of 60 and turn on **Skip missed frames** when a title
  cannot hold its full speed and the extra presentations only add load.
- Leave **Vertical sync** off unless you see tearing.
- Keep filters and the overlay in the core.
- Use an SSD for the HDD image if save states or dashboard loads feel slow.

## If the picture is black or frozen

1. Check the **Activity** log for a renderer or launch error.
2. Confirm the core is running and the status bar says **Running**.
3. On Linux, look for the core's own window titled `Console`.
4. Try OpenGL and a scale of 1.
5. Set **Settings → Graphics → AV pack** to **HDTV**. VGA is a valid Xbox
   output, but some titles do not produce a picture with it.
6. Check that the included XGrid core is being used; a stock upstream xemu build
   has no XGrid frame sink or headless display sink.
7. See [Troubleshooting](../reference/troubleshooting.md).
