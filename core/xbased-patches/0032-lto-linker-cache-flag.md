# 0032 - Only pass the ThinLTO cache-dir flag to a linker that supports it

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/CMakeLists.txt`
- Host integration: `scripts/build-native-xbased.sh`
- Reason: Linux x86-64 Release builds configure with GNU ld by default, and
  `-Wl,--thinlto-cache-dir=...` is an lld-only option. CMake's IPO check
  reported ThinLTO support, then every host test and the Core2 link failed
  with `ld: unrecognized option '--thinlto-cache-dir'`. The link-time
  optimization itself works through Clang's LTO plugin, so only the optional
  cache directory needs a linker capability check.

## Change

- Probe the cache-dir linker flag with CMake's `CheckLinkerFlag` before adding
  it in Release builds on Apple and non-Apple hosts. Linkers that support it
  keep the build-local cache directory; other linkers use ThinLTO's default
  cache location instead of failing the link.

No emulation behavior changes. The tracked tree's Linux Release build and all
host tests run with ThinLTO enabled.
