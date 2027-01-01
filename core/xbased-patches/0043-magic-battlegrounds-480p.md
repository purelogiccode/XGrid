# 0043 - Magic: The Gathering - Battlegrounds 480p compatibility quirk

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/kernel/ex.c`
- Reason: Magic: The Gathering - Battlegrounds sets
  `X_D3DPRESENTFLAG_PROGRESSIVE` whenever the SMC reports an HDTV/component AV
  pack; its own `or eax, 8; je` test at `0x1a10e1` cannot take the zero branch.
  With 480p off in the EEPROM video flags the XDK D3D mode table has no
  progressive 640x480 mode, so `Direct3DCreateDevice` returns `0x80004005` and
  the title later dereferences the null device at `0x20541b`.

## Change

- For title ID `0x4947800E` (Magic: The Gathering - Battlegrounds demo/retail)
  when the AV pack is HDTV, the 480p flag is automatic/off in the stored
  EEPROM, and the launch did not explicitly set 480p (or legacy video flags),
  report the 480p flag in the firmware EEPROM video flags for this boot only.
  An explicit 480p on/off choice, other titles and other AV packs are
  unchanged.
- With the flag on, D3D exposes the progressive 640x480 mode, the title enters
  its legal/publisher intro and renders frames instead of crashing.

The title's own bug is not emulated as a console feature: a user selecting the
standard/composite AV pack keeps the non-progressive path. The XGrid shell
launch planner applies the same title-scoped 480p default for title ID
`0x4947800E` on HDTV, so the primary core also renders Magic through XGrid;
direct launches still need the explicit 480p override or standard AV pack.
