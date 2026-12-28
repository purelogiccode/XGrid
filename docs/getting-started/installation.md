# Installation

XGrid ships a per-user Windows installer and portable archives. The installer
needs no administrator rights and writes below `%LOCALAPPDATA%`; the archives
need no .NET runtime and can live wherever you like.

## Download

Get the archive for your platform from the
[releases page](https://github.com/purelogiccode/XGrid/releases). If no packaged
archive is published yet, build the tree with
[Building from source](../development/building.md).

| Archive | Platform | Contains |
| --- | --- | --- |
| `XGrid-Setup-win-x64.exe` | Windows 10/11 x64 | Per-user installer with the shell and core |
| `XGrid-Setup-win-arm64.exe` | Windows 11 ARM64 | Per-user installer with the shell and core |
| `XGrid-win-x64.zip` | Windows 10/11 x64 | Portable shell, validation CLI **and** the emulator core |
| `XGrid-win-arm64.zip` | Windows 11 ARM64 | Portable shell, validation CLI **and** the emulator core |
| `XGrid-linux-x64.tar.gz` | Linux x64 | Shell, validation CLI **and** the standalone core |
| `XGrid-linux-arm64.tar.gz` | Linux ARM64 | Shell, validation CLI **and** the standalone core |
| `XGrid-linux-x64.AppImage` | Linux x64 | Single-file application with the shell, CLI and core |
| `XGrid-linux-arm64.AppImage` | Linux ARM64 | Single-file application with the shell, CLI and core |
| `XGrid-osx-arm64.dmg` | macOS Apple Silicon | Application bundle with the native shell, CLI and core |
| `XGrid-osx-arm64.tar.gz` | macOS Apple Silicon | Portable bundle with the shell, CLI, core and bundled runtime dylibs |

The archives are self-contained: you do not need to install .NET, and the macOS
bundle carries the core's Homebrew runtime libraries under `core/xgrid/libs`, so
Homebrew is not required. Each one carries `XGrid.Cli` beside the `XGrid`
frontend.

Every release tree also contains the license set, a `VERSION` file,
`RELEASE-NOTES.md`, per-RID `SHA256SUMS-<rid>.txt`, a combined
`SHA256SUMS.txt` and `package-manifest.json`.

> **Platform note.** Windows x64 and ARM64 have the full shell integration. The
> Linux archives/AppImages and the macOS app bundle the standalone core, which
> presents and reads input through SDL in its own window. Save states,
> pause/step, speed, live disc swap, video/input recording and guest memory work
> through the local control channel.

## Verify the download

Windows PowerShell:

```powershell
Get-FileHash .\XGrid-win-x64.zip -Algorithm SHA256
Get-Content .\SHA256SUMS-win-x64.txt
```

Linux:

```bash
sha256sum -c SHA256SUMS-linux-x64.txt
# or verify an AppImage directly
sha256sum XGrid-linux-x64.AppImage
```

Compare the value with the official release page or the checksum file published
beside the archive. Do not run archives from a mirror you do not trust.

## Install and run

1. **Windows installer:** run `XGrid-Setup-<arch>.exe`. It installs under
   `%LOCALAPPDATA%\Programs\XGrid`, adds Start Menu and optional desktop
   shortcuts, and keeps user data when uninstalled. The setup is unsigned by
   default, so SmartScreen may warn; the release notes state when Windows
   Authenticode signing is enabled.
2. **Windows portable:** extract the zip and run `XGrid.exe`.
3. **Linux:** extract the tar.gz and run `./XGrid`, or run
   `chmod +x XGrid-linux-*.AppImage` and launch the AppImage.
4. **macOS:** open `XGrid-osx-arm64.dmg`, drag XGrid to Applications, then
   right-click **Open** on first launch (the app is ad-hoc signed, not
   notarized). If needed, run `xattr -cr /Applications/XGrid.app`.
5. On first run, XGrid creates its data folder, an empty configuration file and
   the generated core working directory.

### Linux runtime packages

The Linux tar.gz core is built against the host's system libraries rather than
bundling them. The AppImage bundles the core's non-system libraries, but still
uses the host OpenGL driver, X11/Wayland client libraries and audio stack.
Typical runtime packages include SDL3, GLib, libepoxy, zstd, lz4, x264 and the
usual X11/Wayland client libraries. Builds made without x264 record MJPEG AVI
instead of MP4.

Release Linux x64 cores and AppImages are built on Ubuntu 22.04 (glibc 2.35)
and Linux ARM64 cores and AppImages on Ubuntu 24.04 (glibc 2.39); use a
distribution with that glibc version or newer. The core is built without QEMU's
RDMA migration support, so `libibverbs` and `librdmacm` are not required.

### macOS

The DMG and portable archive contain a native Apple Silicon shell and core with
their Homebrew runtime dylibs bundled. The core opens its own SDL window, and
save states, pause/step, speed, live disc swap, memory units, recording and guest
memory work through the same local control channel as on Windows and Linux. The
core is OpenGL/NULL by default; Vulkan through MoltenVK is experimental and
opt-in. macOS Intel is not produced. The optional librashader runtime is not
bundled with the macOS package.

## Data folder

| Platform | Default data folder |
| --- | --- |
| Windows | `%APPDATA%\XGrid\` |
| Linux | `~/.config/XGrid/` (the platform application-data folder) |
| macOS | `~/Library/Application Support/XGrid/` |

Set `XGRID_FRONTEND_DATA_DIR` to use a portable or test-specific folder, or pass
`--data-dir <path>` for a single session. The application folder is never
modified at runtime.

Logs live separately under the per-user local application-data folder:

| Platform | Default log folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\XGrid\logs` |
| Linux | `~/.local/share/XGrid/logs` |
| macOS | the platform local application-data folder under `XGrid/logs` |

## First launch warnings

The binaries are **not code-signed or notarized by default**. The release notes
state when a Windows build carries an Authenticode signature.

- **Windows SmartScreen** may show “Windows protected your PC”. Choose
  **More info → Run anyway** only after verifying the archive checksum.
- **macOS Gatekeeper** sees an ad-hoc-signed, non-notarized application.
  Right-click **Open** the first time, or run `xattr -cr /Applications/XGrid.app`.

## Updating

1. Keep your data folder (`settings.json`, `covers/`, `screenshots/`,
   `recordings/`) and your firmware/HDD images wherever you store them.
2. Replace the application folder with the new release.
3. Start XGrid. Your settings and save states remain.

See [Updating](updating.md) for the automatic check, rollback and portable installs.

Save states live inside the HDD image (or the Chihiro snapshot store), not in
the application folder. Replacing the application does not remove them.

## Uninstalling

On Windows, use **Settings → Apps → XGrid** or the Start Menu uninstaller. The
uninstaller removes the application and leaves settings, firmware, HDD images,
games, screenshots and recordings. On Linux and macOS, delete the application
folder; delete the data folder only if you also want to remove settings, covers,
screenshots and recordings.

## Next step

Continue to [First boot](first-boot.md).
