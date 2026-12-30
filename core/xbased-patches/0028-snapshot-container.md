# 0028 - Versioned compressed snapshot container

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/state/state.c`,
  `core/xbased/native/state/state.h`, `core/xbased/native/state/save.c`,
  `core/xbased/native/CMakeLists.txt`,
  `core/xbased/tools/native/host-tests.sh`,
  `core/xbased/tests/native/state/cache_test.c`
- Reason: Core2 `.hxs` state files stored raw sections, so they did not
  compress and had no whole-payload integrity check. XGrid's save-state
  compatibility item asks for compression and an integrity hash on a versioned
  container shared with the primary core.

## Change

- Shared `core/xgrid-core/snapshot/xgrid-snapshot-format.c/.h` (GPL-2.0-or-later)
  defines the versioned XGrid snapshot container: 64-byte header (magic
  `XGSNAP01`, version 1, zlib flag, original and stored sizes, SHA-256 of the
  uncompressed payload) followed by a zlib stream. `xgrid-snapshot-format.c` is
  compiled into `xbased_native` and into the standalone host tests that link
  `native/state/state.c`.
- `state.c`: `nc_state_image_write` encodes the head and section bodies into
  the container before the existing temp-file + fsync + rename write.
- `map_file` decodes and SHA-256-verifies a container before parsing; legacy raw
  `.hxs` files still map unchanged. Mapping helpers release heap-decoded buffers
  or unmapped files through `unmap_file`. Corruption surfaces a readable reason
  through `nc_state_map_error()`, used by `read_state`, `read_section` and
  `nc_state_compat` ("the state is damaged: ...") instead of a generic refusal.
- Host test `cache_test.c` builds a state through `nc_state_build`, writes it,
  checks the compressed container magic and size, reads/verifies it, writes
  the decoded raw payload as an older-build `.hxs` and checks that it still
  reads, then flips a container payload byte and checks that mapping and
  verification refuse it with the damage reason.

No new third-party dependencies (zlib and SHA-256 are existing/locally
implemented) or license changes.
