# 0031 - Texture pack replacements and host tests

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/pb/pbres.c`,
  `core/xbased/native/CMakeLists.txt`, `core/xbased/tools/native/host-tests.sh`,
  `core/xbased/tests/native/core/texpack_test.c`
- Host integration: `core/xgrid2/xgrid2_cli.c`, `core/xgrid2/xgrid_main.c`,
  `scripts/build-native-xbased.ps1`
- Reason: XGrid exposes opt-in per-title PNG/DDS replacement texture packs on
  both cores. The shared XGrid module in `core/xgrid-core/textures/` decodes
  eligible Xbox guest textures to canonical RGBA8, hashes them, loads PNG/DDS
  replacements and generates mip chains. Core2 needs to substitute the decoded
  texture in xbased's HLE push-buffer upload path and advertise the capability
  through its manifest.

## Change

- In `hw/xbox/hle/pb/pbres.c`, after a 2D swizzled texture is decoded into the
  HLE draw arena, hash level 0 through the shared XGrid module and optionally
  dump it. When an enabled pack contains a replacement, allocate the
  replacement's RGBA8 level chain in the arena and emit it as an `A8B8G8R8`
  `HleCmdTex` with the replacement dimensions instead of the guest texture.
  Linear, border, cube, volume, depth, YUV and unsupported formats are left
  untouched; with no packs or dump directory configured the hook returns before
  decoding or hashing.
- Add the shared module, vendored stb_image decoder and stb_image_write
  implementation to `xbased_native` in `native/CMakeLists.txt`, plus the
  standalone `texpacktest` host test and its build-script/host-test runner
  entries.
- `XGridCore2` accepts standalone `--texture-packs FILE` and
  `--texture-dump-dir DIR` options (the shell normally sets
  `XGRID_TEXTURE_PACKS_FILE` / `XGRID_TEXTURE_DUMP_DIR` directly). The build
  script manifest advertises `texture-packs`.

All changes are XGrid integration around xbased's existing texture upload
pipeline; no xbased emulation logic is otherwise changed. The new tests use
synthetic formats and images only.
