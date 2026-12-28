# Build the XGrid core from the vendored, tracked tree (core/).
#
# The tree at core/ is the source of truth: xemu 0.8.139 plus the XGrid
# additions in core/xgrid-core and the patch record in core/xemu-patches.
# The output is core/dist/XGridCore.exe, which the shell launches as its core.
#
# Usage:
#   pwsh -File scripts/build-native-xemu.ps1
#   pwsh -File scripts/build-native-xemu.ps1 -NoLto
#   pwsh -File scripts/build-native-xemu.ps1 -QomCastDebug
param(
    [int]$Jobs = 12,
    [switch]$Clean,
    [switch]$Lto,
    [switch]$NoLto,
    [switch]$QomCastDebug,
    [switch]$NoVulkan,
    [ValidateSet('auto', 'x64', 'arm64')]
    [string]$Architecture = 'auto',
    [string]$MsysRoot = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tree = Join-Path $root 'core'
$log = Join-Path $root 'wt-data/xemu-build.log'
if (-not (Test-Path $tree)) {
    throw "Missing $tree; the vendored tree is part of this repository."
}

if ([string]::IsNullOrWhiteSpace($MsysRoot)) {
    # A CI runner can carry an unrelated C:\msys64 while the setup action
    # installs its own root elsewhere; MSYS2_ROOT names the one with the
    # toolchain.
    $MsysRoot = @(
        $env:MSYS2_ROOT,
        'C:\msys64',
        (Join-Path $env:USERPROFILE 'msys64')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Where-Object { Test-Path (Join-Path $_ 'usr/bin/bash.exe') } |
        Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($MsysRoot) -or -not (Test-Path (Join-Path $MsysRoot 'usr/bin/bash.exe'))) {
    throw "MSYS2 was not found; install it or pass -MsysRoot <path>"
}
$MsysRoot = (Resolve-Path $MsysRoot).Path
$msysBash = Join-Path $MsysRoot 'usr/bin/bash.exe'

# The Windows ARM64 build runs natively in the MSYS2 CLANGARM64 environment.
# x64 keeps the existing MINGW64 environment and its host-installed ninja/cmake.
$isArm64 = if ($Architecture -eq 'auto') {
    $env:PROCESSOR_ARCHITECTURE -eq 'ARM64'
}
else {
    $Architecture -eq 'arm64'
}
$msystem = if ($isArm64) { 'CLANGARM64' } else { 'MINGW64' }
$toolchainBin = if ($isArm64) { '/clangarm64/bin' } else { '/mingw64/bin' }
$dependencyPrefix = if ($isArm64) { '/clangarm64/bin/' } else { '/mingw64/bin/' }
# The development host keeps ninja and cmake outside MSYS2; a CI host installs
# them as MSYS2 packages instead. Prefer the local tools when they exist and
# fall back to PATH so the same script builds on both.
$hostNinja = Test-Path 'C:\ninja\ninja.exe'
$hostCmake = Test-Path 'C:\cmake\bin\cmake.exe'
$hostTools = ''
if (-not $isArm64 -and ($hostNinja -or $hostCmake)) {
    $hostParts = @()
    if ($hostNinja) { $hostParts += '/c/ninja' }
    if ($hostCmake) { $hostParts += '/c/cmake/bin' }
    $hostTools = ($hostParts -join ':') + ':'
}
$makeCommand = if ($isArm64) { 'ninja' } elseif ($hostNinja) { '/c/ninja/ninja.exe' } else { 'ninja' }
$arm64Flag = if ($isArm64) { '1' } else { '0' }

New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null

Write-Host "Building native XGrid core (MSYS2 $msystem)..."
Write-Host "  log: $log"
$buildStarted = Get-Date

# Convert D:\repo\CSharp_XGrid to /d/repo/CSharp_XGrid for the MSYS2 shell.
$drive = $root.Substring(0, 1).ToLowerInvariant()
$rest = $root.Substring(2).Replace('\', '/')
$rootPosix = "/$drive$rest"

$cleanStep = if ($Clean) { 'rm -rf build' } else { '' }
if ($Lto -and $NoLto) {
    throw 'Pass either -Lto or -NoLto, not both.'
}
# Vulkan is part of the release build. Use -NoVulkan for an OpenGL-only core.
$vulkanOption = if ($NoVulkan) { '-Dxgrid_vulkan=false' } else { '-Dxgrid_vulkan=true' }
# Release x64 cores default to link-time optimization: it shrinks the binary
# and removes cross-translation-unit overhead. Windows ARM64 keeps the proven
# non-LTO default unless -Lto is requested. Instrumentation builds use the
# Linux script, which keeps LTO off for sanitizer/coverage runs.
$useLto = if ($NoLto) {
    $false
} elseif ($Lto) {
    $true
} else {
    -not $isArm64
}
$ltoOption = if ($useLto) { '-Db_lto=true' } else { '-Db_lto=false' }
# Runtime QOM cast debugging stays enabled in debug and instrumented builds;
# release cores default to the unchecked fast path and can opt back in.
$qomCastOption = if ($QomCastDebug) {
    '-Dqom_cast_debug=true'
} else {
    '-Dqom_cast_debug=false'
}
$script = @"
export MSYSTEM=$msystem
# xemu's build.sh drives `make`; this host has ninja but no make, so provide a
# repo-local shim that forwards the same targets/options to ninja. The x64 host
# keeps ninja and cmake outside MSYS2; ARM64 uses the CLANGARM64 toolchain.
mkdir -p $rootPosix/wt-data/bin
printf '#!/bin/sh\nexec $makeCommand -C build "`$@"\n' > $rootPosix/wt-data/bin/make
chmod +x $rootPosix/wt-data/bin/make
export PATH=$rootPosix/wt-data/bin:${hostTools}${toolchainBin}:/usr/bin:`$PATH
cd $rootPosix/core
$cleanStep
echo "[xemu] configuring and building (full log: $rootPosix/wt-data/xemu-build.log)"
# QEMU's optional Rust components are not part of XGrid; keep them disabled so
# a Rust-less build host works and the option list stays stable. RDMA migration
# is not part of an Xbox core, so it is disabled to keep libibverbs/librdmacm
# out of the shipped binary.
./build.sh -j$Jobs --disable-werror --disable-docs --disable-guest-agent \
  --disable-vnc --disable-spice --disable-gtk --disable-sdl-image \
  --disable-libssh --disable-curses --disable-brlapi --disable-rust -Dzstd=enabled --enable-tools --disable-curl -Drenderdoc=enabled -Drdma=disabled $vulkanOption $ltoOption $qomCastOption 2>&1 \
  | tee $rootPosix/wt-data/xemu-build.log \
  | grep --line-buffered -E '^\[[0-9]+/[0-9]+\]|^Configuring|^Building|^Linking|^Compiling|^Generating|^Program |^\[xemu\]|^ERROR|^FAILED|error:|no work to do'
status=`${PIPESTATUS[0]}
# Stage the maintained core under its product name. xemu's build.sh still
# writes dist/xemu.exe for upstream compatibility; the shell launches only
# XGridCore.exe.
if [ `$status -eq 0 ]; then
  echo "[xgrid] staging XGridCore.exe and presets"
  cp -f build/qemu-system-i386w.exe dist/XGridCore.exe
  rm -f dist/xemu.exe
  if [ -d xgrid-core/presets ]; then
    rm -rf dist/presets
    cp -R xgrid-core/presets dist/presets
  fi
fi
# The media checks read snapshot lists and disc descriptors with the QEMU
# tools; they live in the object tree (copying them into dist would ship them
# in the release archive).
if [ `$status -eq 0 ]; then
  echo "[xemu] building qemu-img and qemu-io"
  ninja -C build qemu-img.exe qemu-io.exe >> $rootPosix/wt-data/xemu-build.log 2>&1 || status=`$?
fi
# The packaging step copies DLLs it finds under the MSYS2 toolchain; the slirp
# subproject builds its own, so ship it beside the executable.
cp -f build/subprojects/slirp/libslirp-0.dll dist/ 2>/dev/null || true
# The packaging step misses transitive dependencies (libcurl pulls brotli,
# idn2, nghttp2, pcre2, ...); copy the whole closure from the toolchain.
if [ "$arm64Flag" = "1" ]; then
  # MSYS2 ldd can hang on ARM64 PE files. llvm-objdump is native ARM64 and
  # reports the import table directly.
  copy_deps() {
    llvm-objdump -p "`$1" 2>/dev/null | awk '/DLL Name:/ {print `$3}' | while read -r dll; do
      cp -f "/clangarm64/bin/`$dll" dist/ 2>/dev/null || true
    done
  }
else
  copy_deps() {
    ldd "`$1" 2>/dev/null | awk '{print `$3}' | grep -E '$dependencyPrefix' | while read -r dll; do
      cp -f "`$dll" dist/ 2>/dev/null || true
    done
  }
fi
for pass in 1 2 3; do
  copy_deps build/qemu-system-i386w.exe
  for d in dist/*.dll; do
    copy_deps "`$d"
  done
done
echo "EXIT=`$status" >> $rootPosix/wt-data/xemu-build.log
exit `$status
"@
$scriptPath = Join-Path $root 'wt-data/build-xemu.sh'
Set-Content -Path $scriptPath -Value $script -NoNewline
& $msysBash -lc "bash '$rootPosix/wt-data/build-xemu.sh'"
if ($LASTEXITCODE -ne 0) {
    Write-Host "Native core build FAILED. Error lines:" -ForegroundColor Red
    Select-String -Path $log -Pattern 'error|Error|ERROR|FAILED|not found|No such|Traceback' |
        Select-Object -Last 40 | ForEach-Object { Write-Host $_.Line }
    Write-Host "Native core build FAILED. Last log lines:" -ForegroundColor Red
    Get-Content $log -Tail 40
    throw "Core build failed (see $log)."
}

$elapsed = (Get-Date) - $buildStarted
Write-Host ("Native core build finished in {0:N1} s." -f $elapsed.TotalSeconds)

$encoderDll = Get-ChildItem (Join-Path $tree 'dist/libx264-*.dll') -ErrorAction SilentlyContinue |
    Select-Object -First 1
if ($encoderDll) {
    Write-Host ("Recording: x264 software fallback ({0}); NVENC, AMF, QSV and VideoToolbox are probed at run time" -f $encoderDll.Name)
}
else {
    Write-Warning 'x264 was not found; recording falls back to MJPEG AVI.'
}

$exe = Join-Path $tree 'dist/XGridCore.exe'
if (-not (Test-Path $exe)) { throw "Build finished but $exe is missing." }

# The shell offers only the renderers this build can actually start. The core
# prints its explicit renderer table, so the manifest cannot drift from the
# compiled backends. The probe exits before SDL/GL.
$version = if (Test-Path (Join-Path $tree 'XEMU_VERSION')) {
    (Get-Content (Join-Path $tree 'XEMU_VERSION') -TotalCount 1).Trim()
}
else { '' }
$build = (git -C $root rev-parse HEAD 2>$null)
$renderers = @()
$rendererProbeOut = Join-Path $root 'wt-data/renderers.txt'
$rendererProbeErr = Join-Path $root 'wt-data/renderers-err.txt'
try {
    $probe = Start-Process -FilePath $exe -ArgumentList @('-renderers') -Wait -PassThru `
        -RedirectStandardOutput $rendererProbeOut -RedirectStandardError $rendererProbeErr
    if ($probe.ExitCode -eq 0 -and (Test-Path $rendererProbeOut)) {
        $renderers = @(Get-Content $rendererProbeOut |
            ForEach-Object { $_.Trim() } |
            Where-Object { $_.Length -gt 0 })
    }
}
catch {
    Write-Warning "Could not read the core renderers: $($_.Exception.Message)"
}
if ($renderers.Count -eq 0) {
    throw "The core did not report any renderers; check $rendererProbeErr."
}

# The shell offers only audio backends this binary actually registered. The
# probe exits before SDL/GL, so it is safe to run on a build host.
$audioDrivers = @()
$audioProbeOut = Join-Path $root 'wt-data/audio-drivers.txt'
$audioProbeErr = Join-Path $root 'wt-data/audio-drivers-err.txt'
try {
    $probe = Start-Process -FilePath $exe -ArgumentList @('-audio-drivers') -Wait -PassThru `
        -RedirectStandardOutput $audioProbeOut -RedirectStandardError $audioProbeErr
    if ($probe.ExitCode -eq 0 -and (Test-Path $audioProbeOut)) {
        $capture = $false
        foreach ($line in Get-Content $audioProbeOut) {
            if ($line -match '^Available audio drivers:') {
                $capture = $true
                continue
            }
            if ($capture -and $line.Trim().Length -gt 0) {
                $audioDrivers += $line.Trim()
            }
        }
    }
}
catch {
    Write-Warning "Could not read the core audio drivers: $($_.Exception.Message)"
}
if ($audioDrivers.Count -eq 0) {
    $audioDrivers = @('none', 'dsound', 'wav')
}

[ordered]@{
    core = 'xgrid'
    version = $version
    build = $(if ([string]::IsNullOrWhiteSpace($build)) { 'unknown' } else { $build })
    renderers = $renderers
    audioDrivers = $audioDrivers
} |
    ConvertTo-Json |
    Set-Content -Path (Join-Path $tree 'dist/xgrid-core.json') -Encoding utf8

Write-Output ("core: {0} ({1:N1} MB, renderers {2}, audio {3})" -f
    $exe, ((Get-Item $exe).Length / 1MB), ($renderers -join ', '), ($audioDrivers -join ', '))
