# 0035 - Report guest disc-change probes to the XGrid host

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/kernel/kernel.h`,
  `core/xbased/native/kernel/io.c`, `core/xbased/native/kernel/ex.c`
- Host integration: `core/xgrid2/xgrid2_disc_probe.c/.h`,
  `core/xgrid2/xgrid_main.c`
- Reason: XGrid's multi-disc prompt needs a guest signal from Core2. A title
  waiting for the next disc either polls the virtual tray state
  (`HalReadSMCTrayState`/SMC command 0x03) or repeatedly opens a path that the
  current disc does not carry. These are HLE file and kernel entry points in
  xbased, so the host can observe them without changing guest-visible behavior.

## Change

- Add a process-wide `nc_io_set_disc_probe_hook` callback (and a small
  `nc_io_note_disc_probe` helper) in `io.c`.
- Notify the hook from `do_open` when a disc path is not found, and from the
  two virtual-tray-state read paths in `ex.c`. The callback runs on the guest
  CPU thread; the host's probe state machine rate-limits repeated misses and
  tray polls before emitting `XGRID_EVENT_CODE_DISC_SWAP_REQUEST` with value
  0 (probe). The primary core reports explicit eject requests with value 1.
- The hook is not part of the saved guest state and never changes the status
  or data returned to the guest.

No emulation results change; only the host can now observe a disc-swap probe.
