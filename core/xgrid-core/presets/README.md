# Bundled shader presets

These presets are copied from libretro's
[slang-shaders](https://github.com/libretro/slang-shaders) at commit
`16d0b66f03744185bdeb674e068f7702047942e6` (2026-12-27), at the same paths.
They are consumed by XGrid's optional Vulkan `librashader` presentation path.
The runtime library itself is not in this repository.

| Preset | Files | Authors | License |
| --- | --- | --- | --- |
| `crt/crt-guest-advanced.slangp` | `crt/shaders/guest/advanced/*`, LUT PNGs | guest(r), with Dr. Venom | GPL-2.0-or-later (each pass header); LUT data part of the preset |
| `crt/crt-lottes.slangp` | `crt/shaders/crt-lottes.slang` | Timothy Lottes | Public domain (header) |
| `crt/crt-geom.slangp` | `crt/shaders/crt-geom.slang` | cgwg, Themaister, DOLLS | GPL-2.0-or-later (header) |
| `subframe-bfi/crt-beam-simulator.slangp` | `subframe-bfi/shaders/crt-beam-simulator.slang` | Mark Rejhon (Blur Busters), Timothy Lottes | MIT (header) |

`crt/shaders/guest/advanced/stock.slang` is an original XGrid passthrough pass
replacing the upstream helper, which carried no license header. It is
GPL-2.0-or-later.

The NTSC composite/S-Video/RF and PAL presets are not bundled: their signal
pass files have no license notice of their own, so their provenance is not
verified for redistribution.

The CRT beam simulator writes one frame over several display refreshes. On
the Vulkan presentation path XGrid schedules subframes when the display
refresh is a whole multiple (2 to 8 times, within 1%) of the console's 50 or
60 Hz refresh at normal speed. It passes `total_subframes` and
`current_subframe` to librashader, keeps the frame's preset input for
rescans, and restarts a still frame's scan at the next console vblank. Other
displays receive one subframe and the shader falls back to passthrough.
