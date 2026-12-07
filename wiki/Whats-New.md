# What's new in XGrid 0.5.0

XGrid 0.5.0 is the fifth alpha release. The core now runs in its own process on
every host, Vulkan gains HDR and variable-refresh presentation, rendering and
capture are faster, and the presentation filter chain is safer.

## Highlights

- **HDR10, scRGB and VRR** — Vulkan output with paper-white, peak-white and
  clip/soft tone-mapping controls. VSync, Mailbox, Immediate and VRR presentation
  modes are selectable, and the mode actually selected after fallback is shown in
  `STATS` and the Activity page.
- **One core process on every host** — the Windows in-process DLL is gone. The
  shell launches a separate core with its own game window and drives it over an
  authenticated loopback control channel for playback, save states, discs,
  memory units, recording, input recording and diagnostics.
- **Faster presentation** — the OpenGL path skips unchanged uniforms, applies
  only changed draw-state groups, binds only sampled texture stages and renders
  compatible surface regions directly into textures.
- **Maximum-performance preset** — 1x resolution, nearest filtering, unlimited
  frames, no VSync, no HDR and no overlays, with Immediate Vulkan presentation.
  An optional high-priority core is available.
- **Safer FSR** — if the FSR intermediate target cannot be created, the core
  presents the nearest single-pass picture with a warning instead of a black
  window. Vulkan waits for the device before resizing an FSR target.
- **Capture and session fixes** — the main toolbar **Shot** button and `F8`
  capture the core picture; expected control-channel races no longer produce
  warnings; instant replay was removed and `F9` recording remains.

## Downloads

The Windows portable bundle and installer include `XGrid.Cli.exe` beside
`XGrid.exe`. The CLI uses the same core and version and is the supported surface
for headless runs, media browsing, benchmarks and scripts.

See the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md)
and the [0.5.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.5.0.md).
