# Shader presets

These RetroArch slang presets run through
[librashader](https://github.com/SnowflakePowered/librashader) (MPL-2.0) in the
HLE GPU presentation path. They come from libretro's
[slang-shaders](https://github.com/libretro/slang-shaders), kept with every
file they read at the same paths. Each shader keeps its authors' license in its
own header.

| Setting | Preset | Authors | License |
| --- | --- | --- | --- |
| CRT Guest Advanced | `crt/crt-guest-advanced.slangp` | guest(r), with Dr. Venom | GPL-2.0-or-later |
| CRT Lottes | `crt/crt-lottes.slangp` | Timothy Lottes | Public domain |
| CRT Geom | `crt/crt-geom.slangp` | cgwg, Themaister and DOLLS | GPL-2.0-or-later |
| CRT beam simulator | `subframe-bfi/crt-beam-simulator.slangp` | Mark Rejhon ([Blur Busters](https://blurbusters.com)) and Timothy Lottes | MIT |
| NTSC composite, NTSC S-Video, RF | `ntsc/.../decoupled-guest-advanced-ntsc *.slangp` | guest(r), Azurfel, on Themaister's NTSC shader | GPL-2.0-or-later (guest's passes) |
| PAL composite | `pal/.../decoupled-guest-advanced-pal 2-Composite.slangp` | guest(r), Azurfel | GPL-2.0-or-later (guest's passes) |

The NTSC and PAL signal passes themselves (`ntsc-pass*.slang`,
`pal-pass*.slang`) carry no license notice of their own.

The CRT beam simulator draws each frame over 2 to 4 refreshes, so it needs a
display at 120, 180 or 240 Hz (100, 150 or 200 Hz for 50 Hz games), or full
screen at a multiple of 60 Hz, with G-Sync and FreeSync off.
