# Release notes

XGrid releases use semantic versions. The product version is defined once in
`Directory.Build.props`; every archive carries a `VERSION` file and the matching
notes.

| Version | Date | Summary |
| --- | --- | --- |
| [0.10.1](v0.10.1.md) | 2026-12-29 | Simple GitHub Releases updater without a signing key, working automatic update flow, Windows portable-archive auto-apply, review fixes and hosted Linux CI gates |
| [0.10.0](v0.10.0.md) | 2026-12-29 | Community mods, scripted cheats, extracted game folders, hard-drive save/download import and soundtracks, 5.1 surround and headset audio, new controller types, full EEPROM profile/video flags, CRT beam subframes and review fixes |
| [0.9.0](v0.9.0.md) | 2026-12-28 | Vulkan shader presets, presentation extras, stats overlay/cadence, expanded per-title graphics, staged update install prompt, SDL3 Windows pads, media/shell/core performance work and fixes |
| [0.8.1](v0.8.1.md) | 2026-12-23 | MCPX setup field, required-file launch checks, 640x480 and frame-skip defaults, dismissible donation banner and packaging fix |
| [0.8.0](v0.8.0.md) | 2026-12-21 | NV2A accuracy and fast-forward, TAS studio, hardware recording, memory/cheats workbench, offline hard-drive manager, four-console System Link, signed patch catalog and staged update apply/rollback |
| [0.7.0](v0.7.0.md) | 2026-12-15 | Library management, per-title control, Insignia mode, comfort features, signed updates, render-gallery regression gate |
| [0.6.0](v0.6.0.md) | 2026-12-09 | Developer mode and gdbstub, compatibility gallery, timed headless captures, Vulkan device-loss recovery |
| [0.5.0](v0.5.0.md) | 2026-12-07 | HDR/VRR presentation, separate-process core, faster rendering, performance preset and a safer FSR path |
| [0.4.0](v0.4.0.md) | 2026-12-01 | Memory cards, recording audio, verified update download |
| [0.3.0](v0.3.0.md) | 2026-11-29 | Windows installers for x64/ARM64, native Apple Silicon macOS application |
| [0.2.0](v0.2.0.md) | Native ARM64 | Native Windows and Linux ARM64 cores, Linux AppImages, `XGrid` executable name |
| [0.1.0](v0.1.0.md) | First alpha | Avalonia shell, XGrid core (xemu 0.8.139 lineage), real-time media, save states, Sega Chihiro |

## Reading the notes

- **Highlights** are the user-visible changes worth knowing before you update.
- **Known limitations** are still open in that build; the
  [Compatibility](../reference/compatibility.md) page tracks the current
  supported surface.
- **Downloads** lists the packages produced by the release tree. Windows has
  per-user installers and portable archives, Linux has archives and AppImages,
  and macOS Apple Silicon has a DMG with a native core.

## Release process

See [Releasing](../development/releasing.md) for the build, verification,
signing and publication process.
