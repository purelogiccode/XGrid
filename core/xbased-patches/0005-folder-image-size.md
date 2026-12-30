# 0005 - expose the folder image size

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/fold_image.h`,
  `core/xbased/native/core/fold_image.c`
- Reason: Core2's machine-less media service needs the synthesized XDVDFS
  image size for a game folder so `MEDIA PROBE` and `MEDIA BROWSE` can report
  `streamSize` and bound every read. `fold_image.c` already computes the size
  in `Fold::size` but the public header had no accessor.

## Change

- Added `uint64_t nc_fold_size(int fd)`, returning the synthesized image size
  for a registered folder descriptor and `0` for any other descriptor.
- No behavior changes to existing readers and no new dependencies or license
  changes.
