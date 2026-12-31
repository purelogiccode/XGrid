# Building from source

XGrid has two products: the **Avalonia shell** (.NET) and the **native xemu
core** (C, meson/ninja).

## Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- PowerShell 7 (`pwsh`)
- Git
- **Windows core:** MSYS2 MINGW64 with GCC, meson, ninja, CMake, Python,
  pkg-config, GLib, pixman, zlib, zstd, lz4, SDL3 and libepoxy.
- **Linux core:** GCC/Clang, ninja, meson 1.5+, Python 3 with PyYAML, and the
  GLib/zlib/zstd/lz4/libepoxy/libusb/libpcap/libsamplerate/GMP/SDL3/X11
  development packages. SDL3 3.4.x is required.

## Build the shell

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
```

Warnings are errors; nullable is enabled; implicit usings are disabled.

## Build the core

Windows:

```powershell
pwsh -File scripts/build-native-xemu.ps1
```

Linux:

```bash
bash scripts/build-native-xemu.sh
```

Outputs:

```text
# Windows
core/dist/XGridCore.exe
core/dist/xgrid-core.json
core/dist/presets/
<runtime DLLs>

# Linux
core/dist/XGridCore
core/dist/xgrid-core.json
core/dist/LICENSE.txt
core/dist/presets/
```

The optional secondary xbased core (Core2) has its own build scripts:

```powershell
pwsh -File scripts/build-native-xbased.ps1 -HostTests
```

```bash
bash scripts/build-native-xbased.sh --host-tests
```

They build `XGridCore2` into `core/dist/xgrid2/` with its manifest, licenses and
shader presets from the tracked `core/xbased/` tree and pinned dependency
checkout. On Linux, pass `--clean` or `--no-lto` as needed.

Vulkan is built by default on Windows and Linux; pass `-NoVulkan` or
`--no-vulkan` for an OpenGL-only core. The macOS script builds OpenGL by
default and takes `--vulkan` when MoltenVK and the Vulkan loader are installed;
the macOS Vulkan path is experimental: component swizzles fall back to the
pixel shader. The still xgu 3D sample and Smashing Drive (USA) render through
Vulkan on macOS 26/MoltenVK 1.4.2; use OpenGL if a title fails.
Use `-Clean`/`--clean` for a clean rebuild.

## Run

```powershell
dotnet run --project src/XGrid.Frontend.Avalonia
```

The shell finds the primary core in this order: explicit **Core > Explicit
core binary path**, `XGRID_CORE`, `core/xgrid/`, `core/dist/` walking up, then
`data/xemu/`. Choose **Secondary** for `core/xgrid2/` or `core/dist/xgrid2/`,
or set `XGRID_CORE2`.

Both native build scripts copy the bundled `.slangp` presets into
`core/dist/presets/`. The optional Vulkan preset runtime is not committed.
Official Windows packages carry `librashader.dll` beside the core; source builds
can run `pwsh -File scripts/fetch-librashader.ps1` (add `-Rid win-arm64` for
ARM64) to download the pinned SHA-256-verified DLL into `core/dist/` before
packaging. On Linux and macOS build `librashader.so`/`librashader.dylib` from the
pinned librashader source and place it beside `XGridCore` or point
`XGRID_LIBRASHADER` at it. Without it the core falls back to the built-in
presentation filters.

## Development firmware

Put firmware and a scratch HDD in `data/xemu/` (git-ignored):

```text
data/xemu/
  Complex_4627.bin
  mcpx_1.0.bin
  eeprom.bin
  xbox_hdd.qcow2
```

## Tests and packages

```powershell
dotnet test XGrid.sln -c Release --nologo --no-build
dotnet format XGrid.sln --no-restore --verify-no-changes
pwsh -File scripts/package.ps1
pwsh -File scripts/package-verify.ps1
```

The tests need no firmware or game media. See [Testing](Testing) and
[Quality gates](https://github.com/purelogiccode/XGrid/blob/master/docs/development/quality-gates.md).

Full guide: [Building from source](https://github.com/purelogiccode/XGrid/blob/master/docs/development/building.md).
