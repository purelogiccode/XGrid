# 0007 - Steel Battalion report input hook and state getter

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/usb.h`, `core/xbased/native/dev/xid.c`
- Reason: Core2 now decodes the shell's seven-word Steel Battalion state and feeds
  it through `nc_sbc_set()`. The 26-byte SBC report path bypassed the standard
  pad input hook, so guest polls of an SBC port could not be recorded or
  replaced for XGrid's `.xgin` input recording/replay and TAS bounded replay.
  The host also needs the effective front-end SBC state to seed a recording
  before the guest's next poll, including positions kept from a loaded state.

## Change

- Added `NcSbcInputHook` and `nc_xid_set_sbc_input_hook()` to `dev/usb.h`/`xid.c`.
- `make_sbc_report()` copies the port's state under the existing lock, then
  calls the installed hook on the guest poll thread before encoding the
  report. The hook may replace the state.
- Added `nc_sbc_get()` to read the effective front-end SBC state under the same
  lock, used by Core2 to seed input recordings for SBC ports.
- The standard pad hook in patch 0006 is unchanged. With no SBC hook installed
  the report path behaves as before.
- No new dependencies or license changes.
