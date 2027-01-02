# Building from source

XGrid has two build products:

1. the **Avalonia shell** (managed .NET); and
2. the **XGrid core** (native C, built with meson/ninja).

The release build combines them. The core builds on Windows with MSYS2 and
natively on Linux and Apple Silicon macOS; the shell builds on Windows, Linux
and macOS.

## Prerequisites

### Shell

- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- PowerShell 7 (`pwsh`)
- Git

### Core (Windows)

- PowerShell 7 (`pwsh`).
- **MSYS2** with the toolchain for the target. On x64 use MINGW64; on Windows
  ARM64 use CLANGARM64 from the same MSYS2 installation. The default install
  path is `C:\msys64`.
- x64 packages: GCC, meson, ninja, CMake, Python, pkg-config, GLib, pixman,
  zlib, zstd, lz4, SDL3, libepoxy and libx264.
- ARM64 packages: `mingw-w64-clang-aarch64-clang` and the CLANGARM64 variants of
  meson's dependencies (GLib, zlib, zstd, lz4, SDL3, libepoxy, libusb,
  libpcap, libsamplerate, GMP, libx264). Install `mingw-w64-clang-aarch64-meson`,
  `mingw-w64-clang-aarch64-python`, `mingw-w64-clang-aarch64-python-yaml`,
  `mingw-w64-clang-aarch64-cmake`, the CLANGARM64 `vulkan-headers` and
  `vulkan-loader` packages when Vulkan is wanted, and the MSYS
  `diffutils`/`ninja` packages.
- The script finds `C:\msys64` (or `%USERPROFILE%\msys64`) and uses
  `/mingw64` on x64 or `/clangarm64` on ARM64. Pass `-MsysRoot` when MSYS2 lives
  elsewhere.

The core vendors libchdr and libCCI and uses system zlib/zstd/lz4. A clean QEMU
tree may still let meson fetch its own subprojects on the first build. x264 is
optional: when pkg-config finds it the core writes H.264 MP4, otherwise it falls
back to MJPEG AVI.

The Windows runtime package set is recorded in `core/msys2-packages.lock`.
After updating MSYS2, verify it with `pwsh -File scripts/msys2-lock.ps1`; refresh
the lock with `-Write` only after reviewing the package changes. See
[Native dependencies](dependencies.md).

### Core (Linux)

- A C/C++ toolchain, `make`, `ninja`, `pkg-config`, CMake and Python 3.
- meson 1.5 or newer. Distribution packages are often older (Ubuntu 22.04 ships
  0.61), so use a virtual environment when in doubt.
- Python modules: PyYAML, plus `tomli` on Python older than 3.11.
- Development headers: GLib, zlib, zstd, lz4, libepoxy, libusb, libpcap,
  libsamplerate, GMP, SDL3, libx264, the Vulkan loader and the X11/Wayland
  client libraries.

On Ubuntu 22.04 the tested package set is:

```bash
sudo apt install build-essential ninja-build pkg-config cmake \
  python3-venv python3-pip libglib2.0-dev libpixman-1-dev libepoxy-dev \
  libssl-dev libcurl4-openssl-dev libslirp-dev libzstd-dev zlib1g-dev \
  liblz4-dev \
  libusb-1.0-0-dev libpcap-dev libasound2-dev libpulse-dev libx11-dev \
  libxext-dev libxrandr-dev libxi-dev libxcursor-dev libxfixes-dev \
  libxss-dev libxtst-dev libxkbcommon-dev libdrm-dev libgbm-dev \
  libsamplerate0-dev libgmp-dev libx264-dev libvulkan-dev \
  libwayland-dev wayland-protocols libdecor-0-dev
```

The core needs SDL3 3.4.x. Ubuntu 22.04 does not package it, so build it once:

```bash
cmake -S SDL3-3.4.22 -B SDL3-build -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX=/usr/local -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF \
  -DSDL_WAYLAND=OFF -DSDL_KMSDRM=OFF -DSDL_X11=ON
sudo cmake --build SDL3-build --target install -j"$(nproc)"
```

Enable `SDL_WAYLAND` instead of `SDL_X11` if your desktop has no X11/XWayland.
Install meson and the Python modules the build scripts import:

```bash
sudo python3 -m venv /opt/xgrid-venv
sudo /opt/xgrid-venv/bin/pip install --upgrade pip 'meson>=1.5' pyyaml tomli
export PATH=/opt/xgrid-venv/bin:$PATH
```

## Build the shell

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
```

Warnings are errors. The solution also builds the managed oracle and test
projects; they are validation infrastructure, not the product.

## Build the core

### Windows

```powershell
pwsh -File scripts/build-native-xemu.ps1
```

The script:

- enters the MINGW64 environment;
- runs xemu's `build.sh` with a local `make`→`ninja` shim;
- builds `XGridCore.exe` with the RenderDoc in-application API helper compiled in
  (inert unless `XGRID_RENDERDOC_FRAMES` is set at launch);
- builds `qemu-img`/`qemu-io` for media checks;
- copies runtime DLLs and the bundled shader presets into `core/dist/`;
- writes `core/dist/xgrid-core.json` with the compiled renderers, audio
  drivers and source commit.

The optional Vulkan shader-preset runtime is not committed. Official Windows
release builds run `pwsh -File scripts/fetch-librashader.ps1 -Rid <rid>` to
download the pinned `librashader.dll` (SHA-256 verified) into `core/dist/`, and
the packages carry it beside `XGridCore.exe`. A local source build can run the
same script for `win-x64` or `win-arm64` before `scripts/package.ps1`; without
it the core keeps every built-in filter and reports that the preset needs the
runtime.

Release x64 builds default to LTO and the release QOM cast fast path
(`-Dqom_cast_debug=false`). Pass `-NoLto` to skip LTO for a faster link, or
`-QomCastDebug` to restore runtime QOM cast validation. Windows ARM64 keeps the
non-LTO default unless `-Lto` is passed. Assertions and the core hardening flags
stay enabled in every profile; see [Quality gates](quality-gates.md).

A clean rebuild:

```powershell
pwsh -File scripts/build-native-xemu.ps1 -Clean
```

On Windows ARM64 the same script builds a native ARM64 core in CLANGARM64:

```powershell
pwsh -File scripts/build-native-xemu.ps1 -Architecture arm64 -Jobs 2
```

MSYS2's Unix tools run under x64 emulation on Windows ARM64; the compiler,
libraries and produced binaries are native ARM64.

The Windows script opts into Vulkan. A bare Meson configure defaults
`xgrid_vulkan` off; pass `-Dxgrid_vulkan=true` if you build manually. For an
OpenGL-only core, pass `-NoVulkan` (smaller binary and faster build). The first
Vulkan build fetches the `glslang`, `volk` and `SPIRV-Reflect` subprojects and
takes longer.

The core has no Direct3D backend: OpenGL and Vulkan are the renderers on every
platform, so the Windows build has one GPU path to validate, not two.

The build is also wired into the solution anchor:

```powershell
dotnet build XGrid.sln -c Release -p:BuildXemuCore=true
```

A normal solution build only builds the empty anchor, so it stays fast.

CI builds the same tree under MSYS2 on Windows x64 (MINGW64) and Windows ARM64
(CLANGARM64) and runs the `-audio-drivers` probe. The script finds MSYS2's
`ninja` and `cmake` when the host has no `C:\ninja` and `C:\cmake` (the CI
layout), and still prefers the local tools on the development host.

A firmware-free smoke check verifies a fresh build:

```powershell
pwsh -File scripts/core-smoke.ps1
```

It probes the audio drivers and starts the machine with the NULL renderer
until the core reports that it is ready. See
[Quality gates](quality-gates.md#native-core-smoke).

### Linux

```bash
bash scripts/build-native-xemu.sh
```

The script checks the toolchain, runs xemu's `build.sh` with the XGrid media
drivers, builds `qemu-img`/`qemu-io` for the media checks, and writes the
renderer/audio manifest and copies the bundled presets beside the core. The
optional `librashader.so`/`librashader.dylib` runtime is loaded when placed
beside the core or named by `XGRID_LIBRASHADER`; it is not downloaded or linked.
Use `-j N` to set the job count and
`--clean` for a clean rebuild. Vulkan is enabled when the loader and headers are
present; pass `--no-vulkan` for an OpenGL-only core. The Vulkan presenter
supports X11 and Wayland when `wayland-client` is installed at build time.
Release builds default to LTO and `-Dqom_cast_debug=false`; pass `--no-lto` or
`--qom-cast-debug` to restore the conservative profile. `--sanitize`, `--tsan`
and `--coverage` keep LTO off and runtime QOM cast debugging on unless `--lto`
is passed explicitly.

The build disables QEMU's RDMA migration support (`-Drdma=disabled`) because an
Xbox core does not use it; this keeps `libibverbs` and `librdmacm` out of the
binary. Release media builds run on Ubuntu 22.04 for Linux x64 (glibc 2.35) and
Ubuntu 24.04 for Linux ARM64 (glibc 2.39); `native-media.yml` pins those runner
images and includes the runner OS release in the SDL3 cache key so a library
built on a newer distribution is never linked into an older baseline.

The Linux build is the standalone core. The shell launches it as a separate
process on every host. The core keeps its own top-level game window on every
host, and host pad input uses the portable shared input sink where supported.
`--headless` uses the POSIX display sink. The recipe is tested on Ubuntu 22.04
with SDL3 3.4.22, also under WSL2/WSLg.

### Core output

Windows:

```text
core/dist/
  XGridCore.exe
  xgrid-core.json
  librashader.dll        (official Windows packages; optional in source builds)
  presets/               bundled shader presets
  <runtime DLLs>
```

Linux:

```text
core/dist/
  XGridCore
  xgrid-core.json
  LICENSE.txt
  librashader.so         (optional, built separately)
  presets/               bundled shader presets
```

`qemu-img` and `qemu-io` are built in `core/build/` for the media checks; they
are not part of the packaged core.

### Fallback core (xbased)

The optional fallback core is the **xbased 1.4.10** emulator core, imported
under `core/xbased/` with xbased's dashboard and front-end UI removed
(GPL-3.0-or-later; see `core/xbased/XGRID-PROVENANCE.md` and
`core/xbased-patches/`). Its XGrid host and presentation layer live in
`core/xgrid2/`, and it builds as a separate program, `XGridCore2.exe`:

```powershell
pwsh -File scripts/build-native-xbased.ps1
```

It outputs:

```text
core/dist/xgrid2/
  XGridCore2.exe
  xgrid-core.json
  librashader.dll
  COPYING
  LICENSE
  shaders/
```

At runtime the packaged fallback core lives in `core/xgrid2/` beside the main
core in `core/xgrid/`; its game window is titled `Console2`. `scripts/package.ps1`
ships `core/xgrid2/` in every bundle whose staged core directory carries that
`xgrid2/` output and `scripts/package-verify.ps1` checks its manifest identity,
licenses, runtime library and bundled shader presets. Core2 loads the optional
librashader runtime from `XGRID_LIBRASHADER`, beside `XGridCore2.exe` or the
platform library search; it is not linked into the core.

The build needs MSYS2's **CLANG64** toolchain: the `mingw-w64-clang-x86_64-`
packages `clang`, `lld`, `compiler-rt`, `libc++`, `zlib`, `winpthreads`,
`cmake` and `ninja` (plus MSYS `git` for the dependency fetch). The tested host
package closure is recorded in `core/xbased-clang64-packages.lock`; verify or
refresh it after updating MSYS2:

```powershell
pwsh -File scripts/msys2-lock.ps1 -Core2
pwsh -File scripts/msys2-lock.ps1 -Core2 -Write
```

`core/xbased/tools/fetch_deps.sh` clones the pinned xbased third-party sources
(SDL3, Zydis, libslirp, xxHash, volk, glslang, SPIRV-Reflect, Vulkan-Headers,
nv2a_vsh_cpu, libchdr, gdox, libusb, libsmb2) at their exact commits into
`wt-data/xbased-deps`, and the build script fetches librashader 0.12.0
(`librashader.dll`) once from its release archive with a SHA-256 check. Existing
matching checkouts are reused; pass `-Clean` to rebuild from scratch and
`-NoLto` for a faster non-LTO build while iterating. The host has no dashboard
or menus: it opens
its own `Console2` window, reads the XGrid input section, exposes the loopback
control channel (`HELLO`, `PING`, playback, statistics/events/diagnostics,
PNG screenshots, audio query and the supported picture options; unsupported
commands return `ERR -2`) and draws every pixel itself. The tracked
`core/xbased/` tree has no xbased executable target or UI code; only the core
libraries, core tests and dependency fetcher remain. Set **Settings > Emulator >
Core** to **HLE (High Level Emulation Core)**, or choose **Explicit core binary path**
at `XGridCore2.exe`, to launch it from the shell; its manifest
(`core: "xbased"`) selects Core2's launch contract, which needs a disc image or
game folder, or boots the Xbox dashboard from its own HDD folder when the
manifest lists `dashboard`, and no xemu firmware/HDD image.

The host protocol parser has a dependency-free test target; `-HostTests` builds
and runs it after the build, or run it explicitly:

```powershell
pwsh -File scripts/build-native-xbased.ps1 -HostTests
& 'C:\msys64\clang64\bin\ninja.exe' -C wt-data\xgrid-xbased-build XGridCore2HostTests
.\wt-data\xgrid-xbased-build\XGridCore2HostTests.exe
```

On Linux x86-64 (and macOS with the same POSIX host) the fallback core builds
with the system CMake, Ninja and clang toolchain against the same pinned
dependency checkout:

```bash
bash scripts/build-native-xbased.sh
bash scripts/build-native-xbased.sh --host-tests
```

The script fetches the pinned xbased third-party sources into
`wt-data/xbased-deps`, configures `core/xgrid2` and writes
`core/dist/xgrid2/XGridCore2` with its manifest, licenses and shader presets.
Pass `--clean` to rebuild from scratch, `--no-lto` for a faster non-LTO build,
`--no-librashader` to skip the optional Cargo build, `--deps DIR` for another
dependency folder, and `--host-tests` to also build and run
`XGridCore2HostTests`, `udptest`, `xbdmtest`, `zartest`, `xcheattest` and
`texpacktest`.
The host test target links libm on POSIX and covers the line and HTTP control
listeners, the XGDI v5 shared-input mapping and seqlock paths, and the media
service and protocol parsers. When Cargo is available and librashader is not
skipped, the dependency fetch also builds the optional
`librashader.so`/`librashader.dylib` beside the core; otherwise the built-in
presentation filters remain available.

The xbased core's own HLE host tests build with the same CLANG64 toolchain and
dependency checkout:

```powershell
$env:PATH = "C:\msys64\clang64\bin;$env:PATH"
cmake -S core/xbased/tests/hle -B wt-data/xbased-hle-tests -G Ninja `
  -DCMAKE_BUILD_TYPE=Release -DCMAKE_C_COMPILER=clang `
  "-DNC_DEPS=$((Get-Location).Path.Replace('\', '/'))/wt-data/xbased-deps"
ninja -C wt-data/xbased-hle-tests
ctest --test-dir wt-data/xbased-hle-tests --output-on-failure
```

On Linux the same CMake project builds with the dependency checkout and the
system Clang:

```bash
cmake -S core/xbased/tests/hle -B wt-data/xbased-hle-tests -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DCMAKE_C_COMPILER=clang \
  "-DNC_DEPS=$PWD/wt-data/xbased-deps"
ninja -C wt-data/xbased-hle-tests
ctest --test-dir wt-data/xbased-hle-tests --output-on-failure -j 4
```

The GPU smoke launch starts the built core against a bootable disc, waits for
the loopback control channel, takes a screenshot and quits cleanly:

```powershell
pwsh -File scripts/core2-smoke.ps1 -Disc "E:\path\to\disc.iso"
```

CI runs the Windows CLANG64 build, manifest/CLI checks and both test suites in
`native-core2-windows`, the Linux build script, manifest/CLI checks and both
host test suites in `native-core2-linux` (manual and nightly dispatch), and the
GPU smoke in `native-core2-windows-smoke` when `XGRID_RENDER_PARITY_DISC` is
configured. The Linux HLE tests build on Linux with the same
`core/xbased/tests/hle` CMake project; patch 0033 links the C math library on
POSIX, and patch 0032 only passes the ThinLTO cache-directory option to linkers
that support it. The `native-media.yml` release workflow builds and stages
Core2 for Windows x64 and Linux x64 (including `librashader.dll`/`librashader.so`)
beside those primary cores so the release archives include `core/xgrid2/`.

## Run the shell

```powershell
dotnet run --project src/XGrid.Frontend.Avalonia
```

`XemuPaths` looks for the core in this order:

1. the explicit **Core > Explicit core binary path** setting;
2. `XGRID_CORE`;
3. `core/xgrid/` beside the application (packaged layout);
4. `core/dist/` found by walking up from the application or current directory;
5. `data/xemu/` found the same way (development layout).

Firmware left empty in Settings resolves beside the found core, then in
`data/xemu/`.

## Development firmware

For local development, put firmware and a scratch HDD in `data/xemu/`:

```text
data/xemu/
  Complex_4627.bin
  mcpx_1.0.bin
  eeprom.bin
  xbox_hdd.qcow2
```

`data/` is git-ignored and must never contain committed firmware or games. The
shell still lets you choose explicit paths in Settings; explicit paths win.

## Tests and formatting

```powershell
dotnet test XGrid.sln -c Release --nologo --no-build
dotnet format XGrid.sln --no-restore --verify-no-changes
```

The test suite is self-contained and needs no firmware or game media. See
[Quality gates](quality-gates.md) and [Testing](testing.md).

## Package a release

```powershell
pwsh -File scripts/package.ps1
pwsh -File scripts/package-verify.ps1
```

The Windows, Linux and macOS bundles must contain `core/xgrid/`; build the core
on its own host or stage per-RID builds with `-CoreRoot`, or pass `-SkipCore`
for a development-only bundle. Every bundle also carries `XGrid.Cli`. See [Releasing](releasing.md).

## Linux and macOS notes

- The Avalonia shell builds normally with the .NET SDK on both platforms.
- On Linux, build the core with `bash scripts/build-native-xemu.sh`. The shell
  finds `core/dist/XGridCore` automatically, or point it there with
  `XGRID_CORE` or **Core > Explicit core binary path**.
- The `linux-x64` and `linux-arm64` release archives carry the Linux core under
  `core/xgrid/`. The shell runs it as a separate process with its own window.
  Build on the matching architecture; the script has no cross-compiler mode.
- `scripts/build-linux-appimage.sh` turns a published Linux frontend directory
  into an AppImage. It needs `appimagetool`; pass `APPIMAGETOOL` or `--tool`.
  Build the x64 AppImage on x64 and the ARM64 AppImage on ARM64.
- The Windows display sink is Windows-only. The core opens its own top-level
  window on every host; the shell does not reparent it. Host pads travel through
  the portable shared-section input sink on Windows, Linux and macOS (SDL3 on
  every host, including DirectInput/HID PlayStation pads, with native XInput
  fallback on Windows); a Chihiro launch reads cabinet controls in the core.
  The shell still owns the library, settings and diagnostics.
  Pause/step, speed, save states, disc changes, screenshots, recording, input
  recording and guest memory use the loopback control channel on every host.
  Headless runs use the POSIX display sink on Linux and macOS.
- On Apple Silicon, build the native core with
  `bash scripts/build-native-xemu-macos.sh`. It installs nothing itself;
  install the Homebrew dependencies first:

  ```bash
  brew install meson ninja pkg-config glib pixman zstd lz4 libepoxy libusb \
      libpcap libsamplerate gmp sdl3 x264
  bash scripts/build-native-xemu-macos.sh
  ```

  Add `molten-vk vulkan-loader` to the Homebrew list and pass `--vulkan` to
  build the Vulkan renderer on macOS. It is experimental: the Metal surface and
  VGA/2D frame present, fan draws are converted to indexed triangle lists and
  texture component swizzles run in the pixel shader when MoltenVK cannot remap
  image views. The still xgu 3D sample and Smashing Drive (USA) render through
  Vulkan on macOS 26 with MoltenVK 1.4.2; select OpenGL for a title that fails on
  the MoltenVK path. OpenGL remains the supported default.

  The script writes `core/dist/XGridCore`, `xgrid-core.json` and `LICENSE.txt`.
  `scripts/stage-release-bundle.sh` (or `scripts/bundle-macos-dylibs.sh`)
  bundles the Homebrew runtime dylibs into `core/xgrid/libs`, rewrites the
  install names and ad-hoc signs the Mach-O files. `scripts/build-macos-dmg.sh`
  reuses that staged bundle (or bundles a raw core), assembles `XGrid.app`,
  signs it ad-hoc and writes `XGrid-osx-arm64.dmg`. macOS Intel is not built.

## Troubleshooting the build

| Symptom | Fix |
| --- | --- |
| `MSYS2 not found` / bash path error | Install MSYS2 at `C:\msys64` or update the script path. |
| `meson: command not found` / meson too old | Install meson 1.5+ with `pip install 'meson>=1.5'` and put it on `PATH`. |
| `No package 'sdl3' found` | Build SDL3 3.4.x from source or install its development package. |
| `Dependency "x264" not found` | Install the x264 development package for MP4 recording, or accept the MJPEG AVI fallback. On MSYS2 install `mingw-w64-x86_64-libx264`; the `x264` frontend package pulls FFmpeg. |
| `Dependency "samplerate" not found` | Install `libsamplerate0-dev`. |
| `Dependency "gmp" not found` | Install `libgmp-dev`. |
| `ModuleNotFoundError: No module named 'yaml'` | Install PyYAML into the Python that runs meson. |
| Vulkan not listed after build | The core was built with `-NoVulkan`/`--no-vulkan`, the macOS build did not pass `--vulkan`, or the Vulkan dependencies/subprojects could not be fetched. Re-run with Vulkan enabled; OpenGL still builds. |
| Shell cannot find the core | Set **Core > Explicit core binary path**, choose Secondary for Core2, or set `XGRID_CORE`. |

## Related pages

- [Repository layout](repository-layout.md)
- [The native core](core.md)
- [Quality gates](quality-gates.md)
- [Releasing](releasing.md)
