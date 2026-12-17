# Compatibility

XGrid is alpha software. The 0.3.0 release was boot-tested with ten retail
titles on Windows x64 and Linux x64; the ARM64 and macOS columns were extended
to all ten titles on 0.6.0:

- Windows x64: **10/10**
- Windows ARM64: **10/10**
- Linux x64: **10/10**
- Linux ARM64: **10/10**
- macOS Apple Silicon: **10/10**

The [render gallery](https://purelogiccode.github.io/XGrid/compatibility.html)
shows the local CHD library with a screenshot and a render/not-render result for
each tested disc. It is a render smoke test, not a playability rating: a render
can be a publisher logo, title screen, menu or FMV, and the gallery separates
did-not-launch, black-frame and no-capture outcomes. The current gallery covers
1,057 CHDs: 1,031 render and 26 not render. The 954-title baseline is unchanged
apart from two fixes; the single apparent regression is BIOS-dependent (Star
Wars - The Clone Wars + Tetris Worlds renders with the 4627 debug BIOS and is
black with the retail BIOS).

The Windows tests also covered `START`/`A` input, and save-state slot 1
save/load passed on both Windows architectures. The ARM64 and macOS runs also
probed `START`/`A` input and saved and loaded a slot through the control
channel. Every host uses the separate-process core and reaches save states,
pause/step, speed, disc changes, video/input recording and guest memory through
the local control channel.

The full table, host details and reproduction commands are in
[Compatibility matrix](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility-matrix.md).

Known platform limits:

- Windows ARM64 was tested with Mesa llvmpipe because the Azure test VM has no
  hardware OpenGL 4.0 driver. Real ARM64 hardware may differ.
- The Linux matrix ran under WSL2/llvmpipe (x64) and Xvfb/llvmpipe (ARM64).
- The 0.6.0 macOS run used the portable archive with the Homebrew runtime
  libraries installed on the host. The release packaging now bundles those
  libraries into both the DMG and the portable archive.
- A macOS host without SDL3 needs the 0.6.0 startup fix (deferred gamepad
  probe); older builds could fail during shell startup.
- The matrix covers boot and a rendered publisher/title frame, not every scene
  or FMV.
- The seven black render-gallery titles are also black in upstream xemu
  0.8.140; they are upstream limitations, not XGrid regressions. Pro Fishing
  Challenge is black in XGrid after the DSP crash fix, but crashes upstream at
  the same DSP instruction.
- The core includes the adopted xemu 0.8.141 NV2A fixes: OpenGL/Vulkan logic
  operations, YB16YA16 textures, degenerate-primitive suppression,
  vertex-shader context constants, and Vulkan occlusion-query,
  compute-workgroup and uniform-copy fixes. Vulkan logic operations require the
  device feature; a host without it keeps the previous blend path.
- No firmware, HDD image or game data is distributed with XGrid.

See [Troubleshooting](Troubleshooting) and
[Upstream differences](Upstream-Differences) for core-level notes.
