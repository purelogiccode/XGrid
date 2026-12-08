# Compatibility

XGrid is alpha software. The 0.3.0 release was boot-tested with ten retail
titles and the packaged bundles:

- Windows x64: **10/10**
- Windows ARM64: **3/3** (the tested subset)
- Linux x64: **10/10**
- Linux ARM64: **3/3** (the tested subset)
- macOS Apple Silicon: **3/3** (the tested subset)

The [render gallery](https://purelogiccode.github.io/XGrid/compatibility.html)
shows the local CHD library with a screenshot and a render/not-render result for
each tested disc. It is a render smoke test, not a playability rating: a render
can be a publisher logo, title screen, menu or FMV, and the gallery separates
did-not-launch, black-frame and no-capture outcomes.

The Windows tests also covered `START`/`A` input, and save-state slot 1
save/load passed on both Windows architectures. Every host uses the
separate-process core and reaches save states, pause/step, speed, disc changes,
video/input recording and guest memory through the local control channel.

The full table, host details and reproduction commands are in
[Compatibility matrix](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/compatibility-matrix.md).

Known platform limits:

- Windows ARM64 was tested with Mesa llvmpipe because the Azure test VM has no
  hardware OpenGL 4.0 driver. Real ARM64 hardware may differ.
- The Linux matrix ran under WSL2/llvmpipe (x64) and Xvfb/llvmpipe (ARM64).
- The matrix covers boot and a rendered publisher/title frame, not every scene
  or FMV.
- No firmware, HDD image or game data is distributed with XGrid.

See [Troubleshooting](Troubleshooting) and
[Upstream differences](Upstream-Differences) for core-level notes.
