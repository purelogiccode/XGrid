# 0027 - Configurable disc read-ahead

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/disc_cache.c`,
  `core/xbased/native/core/disc_cache.h`,
  `core/xbased/tests/native/stubs.c`,
  `core/xbased/tests/native/disc/disc_cache_test.c`
- Reason: Core2's disc cache always read ahead with a fixed 16 MiB window, so
  the shell's **Disc read-ahead** setting (0 off, 1-4) was hidden for Core2 and
  could not be tuned per launch.

## Change

- `disc_cache.h/.c`: add `nc_disc_cache_set_readahead(unsigned blocks)` and
  `nc_disc_cache_readahead()`. Levels clamp to 0-4 with default 2 (the existing
  16 MiB behavior). Level 0 disables the background read-ahead worker and
  leaves reads caching only; levels 1-4 set the read-ahead window to 8, 16, 24
  or 32 MiB, still bounded by a quarter of the cache budget as before.
- `open` logs the active ahead window (or that nothing is read ahead) and skips
  creating the worker when disabled; `follow` stops scheduling read-ahead when
  the window is zero; `close` clears the worker flag after joining.
- `tests/native/stubs.c` supplies no-op stubs for the new API; the native
  `disc_cache_test` checks the default, every level, clamping, the disabled
  path (no bytes read ahead) and restores the default.

No new third-party dependencies or license changes.
