# Platform embedding roadmap

The core owns the picture on every platform. The shell never draws, copies,
filters or overlays a frame. What changes per platform is only **how the core's
surface is attached to the Avalonia window**.

## Current status

| Target | Presentation | Status |
| --- | --- | --- |
| Windows x64 | Core window reparented into the game view (Win32 child HWND) | Implemented |
| Windows ARM64 | Same Win32 path | Native ARM64 core and `win-arm64` packaging are in place |
| Linux x64/ARM64, X11 | Core window reparented with X11 (`XReparentWindow`) into the Avalonia native child | Implemented and validated on linuxgpu (attach, resize, fullscreen, focus, filters, FPS overlay, core-side screenshots) |
| Linux x64/ARM64, Wayland | Core creates a `wl_subsurface` under the Avalonia surface (or a DMA-BUF texture bridge) | Not implemented; core opens its own window |
| macOS Apple Silicon | Core's `NSView` added as a subview of the Avalonia host view | Not implemented; needs in-process core hosting (an `NSView` cannot cross processes) |

Until a platform backend lands, the core's SDL window is the picture at that
platform. This is a supported mode, not a fallback to the Avalonia canvas.

The Windows host resizes with `SWP_NOCOPYBITS` and asks for a repaint with
`InvalidateRect`. It must not call `RedrawWindow` during attach: that call can
send paint messages to the core thread and block while a game is initialising,
leaving the game view black even though the core is running.

The shell finds the core window by its `XGridCore` title using a bounded
`SendMessageTimeout`. It never calls `GetWindowText` on a window in its own
process (that sends `WM_GETTEXT` and waits on the core's boot thread) and never
holds the session lock while looking for or attaching the window. Attach and
detach run from the 250 ms liveness poll and from the UI only as a geometry
update; a busy core must never block the UI.

## Rules

- No platform may add a `WriteableBitmap`/`Image` frame canvas, a shell frame
  sink, or a per-frame Avalonia redraw. See `AGENTS.md` product rule 2.
- The core's filter and overlay are platform-independent and must stay in the
  core. Embedding must not take ownership of pixels.
- The display sink stays headless-only (frame counting for benchmarks).

## Work items

### Windows ARM64

1. Build the core with the MSYS2 `clangarm64` toolchain (or an ARM64 MSYS2
   environment) and publish `xemu/dist` for ARM64.
2. Add `win-arm64` to the packaging matrix.
3. Verify the in-process DLL ABI and the child-window reparent path on ARM64.

### Linux X11

1. [x] Create an X11 child window on Avalonia's native parent handle.
2. [x] Reparent the core window with `XReparentWindow`, then resize, map and
   unmap it through `libX11`.
3. [x] Find the core window by its `XGridCore` title through `XQueryTree` and
   `XFetchName`; never copy a frame.
4. [x] Force `SDL_VIDEODRIVER=x11` for the core when the shell embeds, and keep
   the desktop session on the separate-window path when it is Wayland.
5. [x] Keep keyboard focus on the shell while the picture is active: Xbox pads
   and the keyboard travel through the portable input sink. Give focus to the
   reparented core window only for a Chihiro launch, which reads SDL input
   directly. `XSetInputFocus` is followed by `XSync` and an `XGetInputFocus`
   check because the map is asynchronous.
6. [x] Give the core window an empty X11 input shape for Xbox launches, so a
   click on the picture cannot let SDL grab the keyboard. This mirrors the
   Windows `WS_EX_TRANSPARENT` style; a Chihiro keeps the normal input shape.

### Linux Wayland

A foreign `wl_surface` cannot be reparented into another client. One of these is
required:

- **Subsurface** — the core creates its SDL window with a Wayland subsurface role
  under the shell's `wl_surface`. This needs the shell to pass its `wl_display`
  and `wl_surface` (or a file descriptor) to the core and needs SDL3 support for
  the subsurface role.
- **Texture bridge** — the core exports DMA-BUF frames and the shell composites
  them with a native draw operation. Avalonia has no public DMA-BUF surface API,
  so this means a custom platform integration.

The subsurface route keeps the core in charge of presentation and is the
recommended path.

### macOS Apple Silicon

An `NSView` belongs to the process that created it, so a separate core process
cannot add its view under Avalonia's host. macOS needs the in-process route
first: build the core as a dylib (as on Windows), load it through the ABI and
attach the SDL view inside the same process.

1. Build and export the core library on macOS; validate the ABI and save states.
2. Expose the Avalonia host `NSView` through `NativeControlHost` and add the
   core's view as a subview with explicit frame updates.
3. Keep keyboard focus on the shell and retain the pad sink.

## Verification

Linux X11 (2026-12-01, `linuxgpu`, Mesa Intel HD 4000, 1920x1080): the shell
attached the `XGridCore` window as a child of its native host, the picture
rendered in the game view, windowed and fullscreen resizes propagated, and the
X input focus was on the core window so SDL receives the keyboard. A CRT filter
and the FPS overlay rendered inside the embedded picture, and **F8** captured
the core picture (640x480 PNG) through the control channel rather than the
shell canvas. With no console running, **F8** fell back to a whole-window
capture. Save states over the control channel were exercised on the same host:
save, load and save again completed without restarting the shell, and the GL
picture resumed after the load. Both audio DSP states passed; with the DSP
enabled this slow host presented at about 1-2 FPS but kept progressing, and the
save requests still completed.

Each backend must pass the same acceptance checks:

- The game picture updates with no Avalonia invalidation between frames.
- The shell CPU usage stays flat while the core presents.
- Resize, fullscreen and page navigation do not destroy the core surface.
- Filters and the FPS overlay are visible and selectable from the shell.
- Screenshots include the native picture on that platform.

## Related pages

- [Architecture](../reference/architecture.md) — picture ownership and hosting.
- [Display and filters](../guides/display.md) — current user-facing behavior.
