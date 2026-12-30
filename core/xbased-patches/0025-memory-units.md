# 0025 - Memory units in the eight controller slots

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/kernel/io.c`,
  `core/xbased/native/kernel/kernel.h`, `core/xbased/native/dev/usb.h`,
  `core/xbased/native/dev/usb_hub.c`, `core/xbased/native/dev/xmu.c`,
  `core/xbased/native/dev/ohci.c`, `core/xbased/tests/native/kernel/io_test.c`
- Reason: xbased had one folder-backed memory unit in player 1 and could not
  load the shell's 8 MiB FATX card images in any of the eight expansion slots.
  Core2's XMU attach/detach/status/path commands and live USB unit replacement
  needed per-slot folders and USB devices.

## Change

- `io.c`/`kernel.h`: added eight memory-unit partitions (`PART_MU + slot`,
  0..7, player-major A then B) with `nc_io_mu_attach(slot, dir)` and
  `nc_io_mu_detach(slot)`. `\Device\MU_n` resolves to the configured slot
  folder, falls back to the only configured slot when exactly one is present,
  and keeps the legacy `mu=1` (`NC_MU`) folder behaviour for the old option.
  Each configured slot has its own raw metadata head
  (`<slot folder>.raw`), used by `FSCTL_READ/WRITE_VOLUME_METADATA`; volume,
  disk-ioctl, state-drain and removable-media paths recognize all MU slots.
- `xmu.c`/`usb.h`: `nc_xmu_new(image_path)` loads an existing 8 MiB image into
  the USB mass-storage buffer (or formats an empty volume when NULL);
  `nc_xmu_put()` removes one unit from the run's list for live eject.
- `ohci.c`: keeps the host's per-slot image paths across runs, plugs each into
  its controller hub's expansion port (slot A: port 2 unless the Communicator
  holds it, slot B: port 3) at boot, and adds `nc_dev_ohci_set_mu(slot, path)`
  to plug/eject a unit at runtime. `mu=1` still plugs the legacy empty unit in
  player 1.
- `usb_hub.c`/`usb.h`: `nc_usb_hub_set(port, child)` updates only that hub
  port's connection status/change bits for runtime memory-unit hotplug.
- No new dependencies or license changes.
