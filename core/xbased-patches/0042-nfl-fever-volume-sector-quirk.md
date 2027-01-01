# 0042 - NFL Fever 2004 SyncSets cache volume quirk

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/kernel/io.c`
- Reason: NFL Fever 2004's SyncSets setup checks `D:\`'s
  `FileFsSizeInformation.BytesPerSector` against 512 to choose its cache roots.
  `NtQueryVolumeInformationFile` reported 2048 for the emulated game disc,
  leaving the SyncSets cache paths on the read-only `D:\art` tree. The title
  then skipped materializing `art\dvd\*.dvd.ff` packs to `Z:\art`, failed to
  open `art\ui\PackageHierarchy.dat`, and crashed reading the unopened file at
  `0x2f2fb5`.

## Change

- For title ID `0x4D53004D` (NFL Fever 2004), report the disc volume with
  `BytesPerSector = 512` and `SectorsPerAllocationUnit = 4`, keeping the
  same 2048-byte allocation unit and 7 GiB total size. Other titles keep the
  disc's 2048-byte sectors.
- With the title ID set, the game materializes the `.dvd.ff` packs into its
  cache partitions and boots through the intro at about 56 fps.

No saved-state layout or other title's volume information changes.
