# 0006 - guest controller poll input hook

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/usb.h`, `core/xbased/native/dev/xid.c`
- Reason: Core2 implements XGrid's `.xgin` input recording/replay in
  `core/xgrid2/xgrid2_input.c`. Samples must be taken when the guest actually
  polls a controller and keyed by the presented guest frame, and replay must
  replace the pad state at that same poll so bounded replay, rerecording and
  TAS determinism checks line up with the primary core. Sampling only on the
  host's presentation loop would drift against guest frame timing.

## Change

- Added `NcPadInputHook` and `nc_xid_set_input_hook()` to `dev/usb.h`/`xid.c`.
- `make_report()` calls the installed hook on the guest poll thread with the
  player number and the assembled `NcPadState` (after any `NC_PAD_SCRIPT`
  state), before encoding the XID report. The hook may replace the state.
- XGridCore2 installs its hook once per run; when no hook is installed behavior
  is unchanged. The Steel Battalion report path is not hooked because XGrid's
  pad recording covers the standard four-pad stream.
- No new dependencies or license changes.
