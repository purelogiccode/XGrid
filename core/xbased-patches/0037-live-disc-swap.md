# 0037 - Live disc swap and eject

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/irq.h`, `irq.c`,
  `core/core.h`, `core/core.c`, `core/mods.h`, `core/mods.c`,
  `core/ram_image.c`, `kernel/kernel.c`, `kernel/kernel.h`, `kernel/io.c`,
  `kernel/ex.c`
- Host integration: `core/xgrid2/xgrid2_disc_swap.c/.h`,
  `core/xgrid2/xgrid_main.c`, `core/xgrid2/CMakeLists.txt`,
  `scripts/build-native-xbased.ps1`, `scripts/build-native-xbased.sh`,
  `scripts/core2-smoke.ps1`
- Reason: Core2 opened one disc for the whole run and had no way to replace or
  eject it while a title was running. Multi-disc titles could not receive their
  next disc without restarting the core and losing the running game state, and
  the shell disabled live disc control because the manifest omitted
  `disc-swap`.

## Change

- Run host work on the guest CPU's pause point: `nc_pause_run_work()` takes a
  callback and waits for `nc_pause_work_take()` in `nc_kernel_pause_point()`,
  holding the machine paused while the callback runs and restoring the
  front-end pause state afterwards. The existing savestate pause work remains
  separate.
- Add `nc_core_disc_swap()` in `core.c`: validates an opened image before
  touching the running disc, stops the guest CPU at a kernel entry, quiesces
  device threads, drains in-flight disc reads and holds off the reader
  threads' folder-table walks (`nc_io_disc_swap_hold`/`resume`, a `walking`
  flag and hold check in `io.c`). It then closes the old disc, opens the new
  one in place (the kernel's `NcDisc` pointer stays valid), reapplies the
  title's `disc_as_own` marker and the mods manifest's file overlays
  (`nc_mods_install_disc`), re-binds the running XBE's disc entry, restarts
  the disc cache/RAM image, and calls `nc_io_disc_swapped()` so open guest
  disc files are re-found by path on the new disc or ended cleanly. An eject
  closes the disc and reports no media. A failed load leaves the old disc in
  place.
- Advance `HalReadSMCTrayState`'s change count (`nc_ex_tray_changed`) on every
  successful change and keep reporting `0x60`/`0x40` for media present or
  absent. Report SMC tray-eject register writes (command `0x0c`) through the
  disc probe hook as new kind `NC_DISC_PROBE_EJECT`, letting the host emit an
  explicit `DiscSwapRequest` value 1 like the primary core.
- Reset `nc_ram_image_detach()`'s result so the disc cache starts again for the
  replacement disc.
- Host: new `xgrid2_disc_swap` request slot (status/error/PENDING/COMPLETED/
  FAILED contract), main-loop service that opens the image, prepares the new
  disc's mods manifest, calls `nc_core_disc_swap` with the machine operation
  serialized against snapshot saves, updates `g_disc` on success, and emits a
  `DISC_INVALID` error event on failure. The `disc-swap` feature is added to
  the Core2 manifest; `scripts/core2-smoke.ps1` now reloads its disc live
  before the screenshot.

No change is made to the saved-state or guest-visible disc formats.
