# 0030 - Trainer loader host test

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/tests/native/core/xcheat_test.c`,
  `core/xbased/native/CMakeLists.txt`, `core/xbased/tools/native/host-tests.sh`
- Host integration: `scripts/build-native-xbased.ps1 -HostTests`
- Reason: XGrid now exposes Xbox scene trainer files (`.etm`/`.xbtf`) in the
  shell and passes them to Core2 through xbased's existing `xcheat=` loader.
  xbased's tree had no focused test for the loader's file parsing, `.xbtf`
  unscrambling and option metadata.

## Change

- Add `tests/native/core/xcheat_test.c`, a standalone host test that builds
  synthetic `.etm` and `.xbtf` trainer files (including a scrambled `.xbtf`)
  and checks `nc_xcheat_load` metadata, `nc_xcheat_for_title` matching, damaged
  file rejection and `nc_xcheat_set` cleanup.
- Add the CMake `xcheattest` target and run it from
  `scripts/build-native-xbased.ps1 -HostTests`; add the same test as
  `native/xcheat_test` in `tools/native/host-tests.sh`.

No xbased core behavior changes. The loader implementation itself stays as
upstream 1.4.10; all test fixtures are synthetic.
