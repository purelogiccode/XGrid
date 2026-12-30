# 0010 - Per-run console profile options

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/console_profile.c`,
  `core/xbased/native/core/console_profile.h`,
  `core/xbased/native/core/options.c`, `core/xbased/native/core/options.h`,
  `core/xbased/native/kernel/kernel.h`, `core/xbased/native/kernel/ex.c`
- Reason: xbased's EEPROM only exposed language, video flags and a combined
  audio/cable set through its core options. Core2 must map the shell's console
  profile (region, language, video standard, video/audio flags and DVD region)
  onto the EEPROM view without dropping xbased's automatic per-disc behavior or
  replacing fields the shell left on Auto.

## Change

- Added `native/core/console_profile.c/.h`, a dependency-free parser and
  resolver for the profile options:
  - `region=auto|north_america|japan|europe`
  - `videostd=auto|ntsc_m|ntsc_j|pal_i|pal_m`
  - `videoaspect=auto|normal|widescreen|letterbox`
  - `p480=0|1`, `p720=0|1`, `i1080=0|1`
  - `pal60=auto|0|1` (`auto` preserves the stored PAL-60 bit, keeping xbased's
    self-paced PAL title override when that stored bit is on)
  - `dvdregion=auto|free|region_1..region_8`
  - `consoleaudio=auto|stereo|mono|surround`
  - `ac3=auto|0|1`, `dts=auto|0|1`
- `options.c` parses the profile into `NcOptions.profile` and applies it with
  `nc_kernel_set_console_profile()` before boot; `ex.c` resolves the EEPROM view
  from the stored image plus only the requested fields:
  - explicit region/video-standard/audio/DVD values override the per-run view;
    auto options preserve the stored value where xbased has one, and a new
    EEPROM is seeded with the profile's explicit values;
  - video flags use a mask, so one flag's On/Off leaves the other stored bits
    alone (xbased's old `video=` option still replaces the whole word for its
    existing front end);
  - `consoleaudio`/`ac3`/`dts` take over the EEPROM audio flags from the legacy
    `audio=5.1`/`audio=stereo` option, so the host channel choice and the
    console profile no longer conflict;
  - an omitted option keeps xbased's existing behavior unchanged.
- The kernel log now reports the effective region, video standard, audio flags
  and DVD region with the EEPROM fields it already logged.
- No new dependencies or license changes.
