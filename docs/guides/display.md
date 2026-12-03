# Display and filters

The core owns the emulator's picture. It renders and presents with its own
swapchain; the Avalonia shell provides the window, layout and controls but never
receives, copies, filters or redraws a frame.

## How the picture is presented

### Windows

The core creates its own window; XGrid finds it and reparents it into the game
view, whether the core is in-process or a separate process.

- The core paints directly into that child surface. The shell performs no
  per-frame work.
- The core window is created hidden and shown only after the reparent, so it does
  not flash as a second top-level window.
- The embedded Xbox child is created `WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`, so
  the shell window keeps keyboard focus, mapped pad input stays live and clicking
  the picture cannot swallow the Space fast-forward shortcut. A Chihiro picture
  keeps direct focus because the cabinet reads its keyboard, mouse and gamepad
  from the core itself.

### Linux

On Linux X11 the core's SDL window is reparented into the game view, so the
picture, filters and overlay appear in place. Wayland cannot reparent a foreign
surface; the core keeps its own window there. The shell keeps the library,
settings, log and screenshots.

The macOS app uses the same separate-process SDL window.
Headless Linux runs use the POSIX shared-memory display sink, so the core still
renders off-screen with no visible window.

### Headless

Headless runs publish frames into a named shared section for frame counting.
They do not present a picture. See
[Command line and headless](headless.md).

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

Vulkan direct presentation is **experimental**. Headless runs use it to
publish frames to the shared-section sink, and screenshots read the Vulkan
image back. The standalone window and the embedded Windows shell are not
product paths yet: the standalone swapchain can lose the device on the test
host, and the embedded shell stays on OpenGL. No frame reaches the CPU on the
live OpenGL path; the Vulkan readback is used only for headless output and
screenshots.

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
sharpens it in a second GPU pass, so the picture never leaves the core.
Nearest, bilinear, sharp bilinear, CAS and the CRT profiles are cheap; bicubic
and Lanczos do 16 texture fetches per fragment, and FSR does 12 taps plus a
five-tap sharpen. The filter is a core setting; the core's **Texture
filtering** setting is separate.

## Core rendering settings

These belong to the emulator and affect the picture before the final blit:

- **Renderer** - OpenGL, Vulkan (when compiled) or Null.
- **Internal resolution scale** — 1, 2, 3, 4, 5, 6 or 8 times the guest
  resolution. Higher scales cost GPU time and memory.
- **Texture filtering** — linear or nearest.
- **Window startup size** — the core's window size before embedding.
- **Vertical sync** — off by default for low latency.
- **Frame-rate limit** — how often the core presents the latest guest frame.
  **Unlimited** is the historical pace; **60 fps** is a fixed real-time target.
  The guest clock is unchanged.
- **Skip missed frames** — when a frame-rate limit is set and the host is late,
  drop the missed presentations instead of showing them in a burst.
- **Start fullscreen** and **Exclusive fullscreen**.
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
- **Overscan crop** removes up to 20% from every picture edge, simulating a
  television that hides the outer frame.

An in-process core applies changes live; a separate core process reads them at
launch. Screenshots and recordings use the same final-blit shader, so they
include the colour adjustments and overscan crop. Integer scaling affects the
windowed presentation only.

## Fullscreen

- **F11** toggles fullscreen; the toolbar's **Fullscreen** button enters it.
  The shell chrome (menu, toolbar, header, transport strip, log dock and status
  bar) is hidden, and the console picture fills the screen.
- In fullscreen, **Esc** pauses a running game and returns to the windowed
  shell. The next **Esc** stops the console and shows the library; the next
  closes XGrid.
- With no game running, **Esc** leaves fullscreen outside the library and closes
  XGrid from the library.
- A console that cannot pause leaves fullscreen on the first press; the next
  press stops the console and shows the library.
- On Windows the active fullscreen shell covers the taskbar. Switching to
  another window releases it, so dialogs and other applications stay reachable.

The shell fullscreen mode is separate from the core's **Start fullscreen**
setting. Use `F11` when you only want to leave fullscreen during play.

## Screenshots

**F8** (or **View → Save Screenshot**) saves a PNG of the console picture to
`<data>/screenshots/`.

- The core writes the capture itself (`xemu-YYYY-MM-DD-HH-MM-SS.png`): through
  the ABI with in-process hosting, and through the control channel when the core
  runs as its own process. The embedded picture is included without the shell
  reading frames.
- Only when no console is running does the shell capture its own window
  (`screenshot-YYYYMMDD-HHMMSS.png`).

Open the folder with **View → Open screenshots folder**. See
[Screenshots](screenshots.md) for file names and sharing notes.

Open **View → Screenshots** to browse captures in the dedicated gallery page.
Click a picture to open it, use **Refresh** to re-read the folder, or **Open
folder** to browse the PNGs.

**F9** records the core picture to an MP4 video (MJPEG AVI without x264) and
**Ctrl+F9** saves the last moments from the replay buffer. The core samples the
same composed texture; the shell never receives frames. See
[Video recording and instant replay](recording.md).

## Pause, frame step and fast-forward

- **P** (or **Emulation → Pause / Resume**) stops the machine on the next frame
  boundary and keeps the last picture on screen with a **Paused** badge.
- **F10** advances exactly one frame while paused.
- **Space** toggles 4× fast-forward while a game runs. It works in both hosting
  modes: in-process through the core ABI, and a separate process through the
  control channel, with the core window's registered speed message as a
  fallback. The embedded Xbox picture does not take keyboard focus, so Space
  always reaches the shell.

Pause and frame step work in both hosting modes through the core control
channel. See [Playing games](playing-games.md).

## FPS, diagnostics and pacing

The core has no user interface and draws no overlay. The live counters are
shown by the shell in **Activity**: guest and output rates, guest frame times
with p95/p99 and a 1% low, present lateness, draw calls, VRAM, the renderer, the
audio mode, format, queued frames and underruns, texture uploads, surface
download/upload traffic and surface-to-texture fallbacks. The
**Frame-rate overlay** and **Diagnostics Overlay** settings remain accepted for
compatibility with older cores but no longer draw anything.

**Frame-rate limit** caps presented frames per second. **Unlimited** keeps the
core's historical behavior of presenting as often as the host allows; the fixed
choices (30, 60, 90, 120, 144 and 240 fps) limit presentation only. The emulated
machine keeps its own clock, so game speed and audio are unchanged. Fast-forward
scales the limit with the speed multiplier, so a 60 fps choice presents up to
240 fps at 4×.

**Skip missed frames** changes what happens when the host cannot keep up with
the chosen limit. With skipping off, the core catches up by presenting the late
frames back-to-back. With skipping on, it drops the missed deadlines and resumes
at the next interval, trading smoothness for a lighter, more even render load.
The option has no effect while the limit is **Unlimited**.

The shell only selects these values; pacing and skipping run in the core's
render loop. In-process hosting applies a change live. With a separate core
process, the initial values come from the launch environment, so a change takes
effect on the next launch.

## Performance notes

- The core's own window is embedded directly; the shell adds no per-frame work.
- Prefer **OpenGL** unless your build reports Vulkan and that backend is stable
  for your titles.
- Lower **Internal resolution scale** first when frames are slow.
- Set a **Frame-rate limit** of 60 and turn on **Skip missed frames** when a title
  cannot hold its full speed and the extra presentations only add load.
- Leave **Vertical sync** off unless you see tearing.
- Keep filters and the overlay in the core.
- Use an SSD for the HDD image if save states or dashboard loads feel slow.

## If the picture is black or frozen

1. Check the **Activity** log for a renderer or launch error.
2. Confirm the core is running and the status bar says **Running**.
3. On Linux, look for the core's own window.
4. Try OpenGL and a scale of 1.
5. Set **Settings → Graphics → AV pack** to **HDTV**. VGA is a valid Xbox
   output, but some titles do not produce a picture with it.
6. Check that the included XGrid core is being used; a stock upstream xemu build
   has no embedding or headless display sink.
7. See [Troubleshooting](../reference/troubleshooting.md).
