# 0029 - ZArchive reader for Core2

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/zar_image.c`,
  `core/xbased/native/core/zar_image.h`,
  `core/xbased/native/core/xdvdfs.c`,
  `core/xbased/native/CMakeLists.txt`,
  `core/xbased/tests/native/stubs.c`,
  `core/xbased/tests/native/core/zar_test.c`,
  `core/xbased/tools/native/host-tests.sh`
- Host integration: `core/xgrid2/xgrid2_media_path.c`,
  `core/xgrid2/xgrid-core-compat/{qemu/osdep.h,qemu/bswap.h,qemu/thread.h,qapi/error.h,xgrid_qemu_compat.c}`,
  `scripts/build-native-xbased.ps1`
- Reason: xbased had no ZArchive reader, so Core2 could not boot a `.zar`
  disc and Core2's machine-less media service returned an unsupported error for
  ZArchive while the primary core read it natively.

## Change

- `core/xbased/native/core/zar_image.c/.h` registers an open disc descriptor as
  a ZArchive and exposes `nc_zar_attach`, `nc_zar_detach`, `nc_zar_is`,
  `nc_zar_read` and `nc_zar_size`.
- The shared XGrid reader and synthesizer
  (`core/xgrid-core/block/xgrid-zar-image.c`, `xgrid-xdvdfs-image.c`,
  `xgrid-iso.c`, `xgrid-decode-cache.c`, GPL-2.0-or-later and compatible with
  GPL-3.0-or-later) are compiled into `xbased_native` with the minimal
  QEMU/GLib compatibility headers in `core/xgrid2/xgrid-core-compat/`. The zstd
  decoder is the fetched `libchdr/deps/zstd-1.5.7` library already required for
  CHD. When that target is absent, `zar_image.c` compiles a stub and no ZArchive
  is accepted.
- `xdvdfs.c` tries `nc_zar_attach` after CHD, reads through `nc_zar_read` in
  `file_read`, `nc_disc_image_read/size`, the partition probe and `nc_disc_close`;
  RAM-image loading is skipped for ZArchive like folder images. The opened
  archive therefore feeds the guest disc, mods, save-state identity, headless
  runs and `xgrid2_media_path.c`'s `MEDIA PROBE`/`MEDIA BROWSE` responses with
  the same entry-form ISO or synthesized XDVDFS volume as the primary core.
- `tests/native/core/zar_test.c` writes synthetic entry-form and file-tree
  archives, checks byte-for-byte reads and XDVDFS descriptor/root entries
  through `nc_zar_*`, and checks invalid/missing archives are refused. The CMake
  `zartest` target and `tests/native/stubs.c`'s ZArchive stubs are wired into
  `scripts/build-native-xbased.ps1 -HostTests` and `host-tests.sh`.

No firmware or game data is included; all test images are synthetic. The
shared reader sources stay unchanged and keep their GPL-2.0-or-later notices;
the binary linking them with xbased remains GPL-3.0-or-later.
