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
| `signal/ntsc-composite.slangp` | `signal/shaders/ntsc-simple.slang` | DariusG | GPL-2.0-or-later (header) |
| `signal/ntsc-svideo.slangp` | `signal/shaders/ntsc-simple.slang` | DariusG | GPL-2.0-or-later (header) |
| `signal/ntsc-rf.slangp` | `signal/shaders/ntsc-simple.slang` | DariusG | GPL-2.0-or-later (header) |
| `signal/pal-composite.slangp` | `signal/shaders/ntsc-simple.slang` | DariusG | GPL-2.0-or-later (header) |

`crt/shaders/guest/advanced/stock.slang` is an original XGrid passthrough pass
replacing the upstream helper, which carried no license header. It is
GPL-2.0-or-later.

The signal presets use DariusG's `ntsc-simple` shader from
`ntsc/shaders/ntsc-simple/ntsc_simple.slang`. Its header explicitly releases it
under GPL-2.0-or-later. The four presets are single-pass viewport presets that
set the shader's `u_cable` (0 RF, 1 composite, 2 S-Video), `u_pal` and `u_mode`
parameters; the luma/chroma bandwidth and chroma gain parameters stay at the
shader's defaults and can be tuned with **Shader preset parameters**
 (`l_bw`, `c_bw`, `u_gain`). NTSC runs with `u_mode=0` (`nes256`, about 213
cycles per 640-px line) and PAL runs with `u_mode=1` so the shader's line phase
alternation is active. The upstream preset's 2x `stock.slang` prepass is not
used: the core's presentation prepass already feeds the console-resolution
image, and the 2x prepass would double the shader's line frequency. The
`ntsc/` and `pal/` decoupled-guest presets are not bundled because their signal
pass files have no license notice of their own, so their provenance is not
verified for redistribution.

The CRT beam simulator writes one frame over several display refreshes. On
the Vulkan presentation path XGrid schedules subframes when the display
refresh is a whole multiple (2 to 8 times, within 1%) of the console's 50 or
60 Hz refresh at normal speed. It passes `total_subframes` and
`current_subframe` to librashader, keeps the frame's preset input for
rescans, and restarts a still frame's scan at the next console vblank. Other
displays receive one subframe and the shader falls back to passthrough.
