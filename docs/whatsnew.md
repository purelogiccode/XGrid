# What's new in XGrid 0.5.0

XGrid 0.5.0 is the fifth alpha release. It moves the core into its own process on
every host, adds HDR and variable-refresh presentation, improves rendering and
capture, and makes the presentation filter chain easier to trust.

## Highlights

### HDR10, scRGB and VRR

Vulkan output can use HDR10 (BT.2020 PQ) or scRGB, with paper-white, peak-white
and clip/soft tone-mapping controls. Automatic paper white follows the Windows
desktop SDR white level. Explicit VSync, Mailbox, Immediate and VRR presentation
modes use `VK_KHR_present_wait` where the driver supports it. `STATS`, the
diagnostics overlay and the Activity page report the mode actually selected
after fallback.

SDR screenshots and recordings are unchanged.

### One core process on every host

The Windows in-process core DLL has been removed. The shell now launches one core
process per session on Windows, Linux and macOS. The core owns its game window,
swapchain and picture, and the shell drives it over an authenticated loopback
control channel for playback, save states, disc changes, memory units, recording,
input recording and diagnostics.

Expected startup and shutdown control-channel races no longer surface as
warnings, bug reports or unobserved task exceptions.

### Faster presentation

The OpenGL path now skips unchanged uniform uploads, applies only the
fixed-function draw-state groups that changed, binds only the texture stages a
shader samples, and renders compatible surface regions directly into textures.
The deterministic GL/Vulkan still scene remains byte-identical.

**Settings → Graphics → Maximum performance** selects 1x resolution, nearest
filtering, unlimited frames, no VSync, no HDR and no overlays, with Immediate
Vulkan presentation. The core can also run at high process priority.

### A safer presentation filter chain

FSR 1.0 renders EASU into a full-size intermediate texture and then runs RCAS.
If that target cannot be created, the core now presents the nearest single-pass
picture with a one-time warning instead of leaving a black window. Vulkan waits
for the device before resizing an FSR target and releases partially created
targets.

A headless filter check now exercises all 13 filters on OpenGL and Vulkan and
fails on a black or empty capture. See
[Quality gates](development/quality-gates.md).

### Capture and session handling

- Screenshots are available from the main toolbar **Shot** button and the `F8`
  key, and are announced and added to the gallery.
- Instant replay was removed. `F9` video recording remains.
- Guest cursors use a monochrome host-cursor path, avoiding a crash in SDL3's
  colour-cursor conversion on some titles.

## Upgrade notes

- Existing settings are read normally. Instant replay settings and shortcuts are
  ignored because the feature was removed.
- The Windows installer remains per-user and unsigned unless signing secrets are
  configured. The macOS application is ad-hoc signed and not notarized.
- HDR10/scRGB and VRR need a compatible Vulkan device and display. The core falls
  back to SDR or the next usable presentation mode when a mode is unavailable.

## Downloads

| Package | Runtime |
| --- | --- |
| `XGrid-Setup-win-x64.exe` | Windows 10/11 x64 installer |
| `XGrid-Setup-win-arm64.exe` | Windows 11 ARM64 installer |
| `XGrid-win-x64.zip` | Windows 10/11 x64 portable bundle |
| `XGrid-win-arm64.zip` | Windows 11 ARM64 portable bundle |
| `XGrid-linux-x64.tar.gz` | Linux x64 portable bundle |
| `XGrid-linux-arm64.tar.gz` | Linux ARM64 portable bundle |
| `XGrid-linux-x64.AppImage` | Linux x64 single-file application |
| `XGrid-linux-arm64.AppImage` | Linux ARM64 single-file application |
| `XGrid-osx-arm64.dmg` | macOS Apple Silicon application |
| `XGrid-osx-arm64.tar.gz` | macOS Apple Silicon portable bundle |

The portable Windows bundle and installer include `XGrid.Cli.exe` beside
`XGrid.exe`. The CLI shares the same core and version and remains the supported
surface for headless runs, media identity, benchmarks and scripts.

Read the full [0.5.0 release notes](release-notes/v0.5.0.md) for the complete
change list and known limitations.
