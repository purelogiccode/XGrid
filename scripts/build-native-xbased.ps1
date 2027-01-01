# Build the XGrid fallback core (xbased 1.4.10) from the tracked tree in core/xbased.
#
# The tree at core/xbased is a pinned import of xbased 1.4.10 (GPL-3.0-or-later)
# with xbased's dashboard and front-end UI removed. The XGrid host around it is
# core/xgrid2. The output is
# core/dist/xgrid2/XGridCore2.exe, a separate program from XGridCore.exe.
#
# Usage:
#   pwsh -File scripts/build-native-xbased.ps1
#   pwsh -File scripts/build-native-xbased.ps1 -Clean
#   pwsh -File scripts/build-native-xbased.ps1 -HostTests
param(
    [int]$Jobs = 0,
    [switch]$Clean,
    [switch]$NoLto,
    [switch]$HostTests,
    [string]$MsysRoot = '',
    [string]$DepsDir = '',
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$hostSource = Join-Path $root 'core/xgrid2'
$xbasedSource = Join-Path $root 'core/xbased'
$buildDir = Join-Path $root 'wt-data/xgrid-xbased-build'
if ([string]::IsNullOrWhiteSpace($DepsDir)) { $DepsDir = Join-Path $root 'wt-data/xbased-deps' }
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $root 'core/dist/xgrid2' }

if (-not (Test-Path (Join-Path $xbasedSource 'native/CMakeLists.txt'))) {
    throw "Missing $xbasedSource; the xbased source import is part of this repository."
}

if ([string]::IsNullOrWhiteSpace($MsysRoot)) {
    $MsysRoot = @(
        $env:MSYS2_ROOT,
        'C:\msys64',
        (Join-Path $env:USERPROFILE 'msys64')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Where-Object { Test-Path (Join-Path $_ 'usr/bin/bash.exe') } |
        Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($MsysRoot) -or -not (Test-Path (Join-Path $MsysRoot 'usr/bin/bash.exe'))) {
    throw 'MSYS2 was not found; install it or pass -MsysRoot <path>'
}
$MsysRoot = (Resolve-Path $MsysRoot).Path
$msysBash = Join-Path $MsysRoot 'usr/bin/bash.exe'
$clangBin = Join-Path $MsysRoot 'clang64/bin'
$clangRoot = Join-Path $MsysRoot 'clang64'
if (-not (Test-Path (Join-Path $clangBin 'clang.exe'))) {
    throw "The MSYS2 CLANG64 toolchain is missing ($clangBin). Install mingw-w64-clang-x86_64-{clang,lld,compiler-rt,libc++,zlib,winpthreads} in an MSYS2 CLANG64 shell."
}

function Find-Tool([string]$name, [string[]]$candidates) {
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) { return (Resolve-Path $candidate).Path }
    }
    $found = Get-Command $name -ErrorAction SilentlyContinue
    if ($found) { return $found.Source }
    return $null
}
$clang64Cmake = Join-Path $clangBin 'cmake.exe'
$cmake = Find-Tool 'cmake' @($clang64Cmake, 'C:\cmake\bin\cmake.exe')
if (-not $cmake) { throw 'cmake was not found (install mingw-w64-clang-x86_64-cmake or cmake).' }
$ninja = Find-Tool 'ninja' @((Join-Path $clangBin 'ninja.exe'), 'C:\ninja\ninja.exe')
if (-not $ninja) { throw 'ninja was not found (install mingw-w64-clang-x86_64-ninja or ninja).' }

function Convert-ToPosix([string]$path) {
    $full = [System.IO.Path]::GetFullPath($path).Replace('\', '/')
    if ($full -match '^([A-Za-z]):/(.*)$') { return '/' + $Matches[1].ToLowerInvariant() + '/' + $Matches[2] }
    return $full
}

New-Item -ItemType Directory -Force $DepsDir | Out-Null
$depsFull = (Resolve-Path $DepsDir).Path

# librashader (the CRT/signal presets). fetch_deps.sh downloads its release
# with unzip, which a default MSYS2 install may not have; fetch it here when
# missing so the dependency script sees it up to date.
$libraDir = Join-Path $depsFull 'librashader'
$libraDll = Join-Path $libraDir 'librashader.dll'
$libraMarker = Join-Path $libraDir '.librashader-v0.12.0'
if (-not (Test-Path $libraDll) -or -not (Test-Path $libraMarker)) {
    $url = 'https://github.com/SnowflakePowered/librashader/releases/download/librashader-v0.12.0/librashader-x86_64-windows-v0.12.0-optimized.zip'
    $expected = '521fe0f364bfa705883f9e99fb1733a3a24f0f403bcc5591b6b78f6cff289183'
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('librashader-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $tmp | Out-Null
    try {
        Write-Host 'Fetching librashader 0.12.0 (presets runtime)...'
        $zip = Join-Path $tmp 'librashader.zip'
        Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
        $hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
        if ($hash -ne $expected) { throw "librashader download hash mismatch: $hash" }
        Expand-Archive -Path $zip -DestinationPath $tmp -Force
        $dll = Get-ChildItem -Path $tmp -Recurse -Filter 'librashader.dll' | Select-Object -First 1
        if (-not $dll) { throw 'librashader.dll was not found in the release archive' }
        New-Item -ItemType Directory -Force $libraDir | Out-Null
        Copy-Item $dll.FullName $libraDll -Force
        Set-Content -Path $libraMarker -Value '' -NoNewline
    }
    finally {
        Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
    }
}

Write-Host "Fetching xbased third-party sources into $depsFull ..."
& $msysBash -lc "bash '$(Convert-ToPosix (Join-Path $xbasedSource 'tools/fetch_deps.sh'))' '$(Convert-ToPosix $depsFull)'"
if ($LASTEXITCODE -ne 0) { throw "xbased dependency fetch failed ($LASTEXITCODE)" }

if ($Clean -and (Test-Path $buildDir)) { Remove-Item -Recurse -Force $buildDir }
$cacheFile = Join-Path $buildDir 'CMakeCache.txt'
if (Test-Path $cacheFile) {
    $homeEntry = Select-String -Path $cacheFile -Pattern '^CMAKE_HOME_DIRECTORY:INTERNAL=(.+)$' | Select-Object -First 1
    if ($homeEntry) {
        $cachedSource = $homeEntry.Matches[0].Groups[1].Value.Trim().TrimEnd('\', '/').Replace('\', '/')
        $expectedSource = [System.IO.Path]::GetFullPath($hostSource).TrimEnd('\', '/').Replace('\', '/')
        if (-not [string]::Equals($cachedSource, $expectedSource, [System.StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -Recurse -Force $buildDir
        }
    }
}
New-Item -ItemType Directory -Force $buildDir | Out-Null

$env:PATH = "$clangBin;$env:PATH"
$configure = @(
    '-S', $hostSource,
    '-B', $buildDir,
    '-G', 'Ninja',
    '-DCMAKE_BUILD_TYPE=Release',
    '-DCMAKE_C_COMPILER=clang',
    '-DCMAKE_CXX_COMPILER=clang++',
    "-DCMAKE_MAKE_PROGRAM=$ninja",
    "-DCMAKE_PREFIX_PATH=$($clangRoot.Replace('\', '/'))",
    "-DNC_DEPS=$($depsFull.Replace('\', '/'))"
)
if ($NoLto) { $configure += '-DXBASED_LTO=OFF' }
Write-Host "Configuring XGridCore2..."
& $cmake @configure
if ($LASTEXITCODE -ne 0) { throw "cmake configure failed ($LASTEXITCODE)" }

$build = @('-C', $buildDir, 'XGridCore2')
if ($HostTests) { $build += @('XGridCore2HostTests', 'udptest', 'xbdmtest', 'zartest', 'xcheattest', 'texpacktest') }
if ($Jobs -gt 0) { $build += @('-j', $Jobs.ToString()) }
Write-Host 'Building XGridCore2...'
& $ninja @build
if ($LASTEXITCODE -ne 0) { throw "ninja failed ($LASTEXITCODE)" }

$exe = Join-Path $buildDir 'XGridCore2.exe'
if (-not (Test-Path $exe)) { throw "The build did not produce $exe" }

if ($HostTests) {
    $hostTestsExe = Join-Path $buildDir 'XGridCore2HostTests.exe'
    if (-not (Test-Path $hostTestsExe)) { throw "The build did not produce $hostTestsExe" }
    Write-Host 'Running XGridCore2HostTests...'
    & $hostTestsExe
    if ($LASTEXITCODE -ne 0) { throw "XGridCore2HostTests failed ($LASTEXITCODE)" }
    $udpTestExe = Join-Path $buildDir 'xbased/udptest.exe'
    if (-not (Test-Path $udpTestExe)) { throw "The build did not produce $udpTestExe" }
    Write-Host 'Running udptest...'
    & $udpTestExe
    if ($LASTEXITCODE -ne 0) { throw "udptest failed ($LASTEXITCODE)" }
    $xbdmTestExe = Join-Path $buildDir 'xbased/xbdmtest.exe'
    if (-not (Test-Path $xbdmTestExe)) { throw "The build did not produce $xbdmTestExe" }
    Write-Host 'Running xbdmtest...'
    & $xbdmTestExe
    if ($LASTEXITCODE -ne 0) { throw "xbdmtest failed ($LASTEXITCODE)" }
    $zarTestExe = Join-Path $buildDir 'xbased/zartest.exe'
    if (-not (Test-Path $zarTestExe)) { throw "The build did not produce $zarTestExe" }
    Write-Host 'Running zartest...'
    & $zarTestExe
    if ($LASTEXITCODE -ne 0) { throw "zartest failed ($LASTEXITCODE)" }
    $xcheatTestExe = Join-Path $buildDir 'xbased/xcheattest.exe'
    if (-not (Test-Path $xcheatTestExe)) { throw "The build did not produce $xcheatTestExe" }
    Write-Host 'Running xcheattest...'
    & $xcheatTestExe
    if ($LASTEXITCODE -ne 0) { throw "xcheattest failed ($LASTEXITCODE)" }
    $texpackTestExe = Join-Path $buildDir 'xbased/texpacktest.exe'
    if (-not (Test-Path $texpackTestExe)) { throw "The build did not produce $texpackTestExe" }
    Write-Host 'Running texpacktest...'
    & $texpackTestExe
    if ($LASTEXITCODE -ne 0) { throw "texpacktest failed ($LASTEXITCODE)" }
}

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
Copy-Item $exe (Join-Path $OutputDirectory 'XGridCore2.exe') -Force
if (Test-Path $libraDll) { Copy-Item $libraDll (Join-Path $OutputDirectory 'librashader.dll') -Force }
$shadersSource = Join-Path $xbasedSource 'shaders'
if (Test-Path $shadersSource) {
    $shadersTarget = Join-Path $OutputDirectory 'shaders'
    if (Test-Path $shadersTarget) { Remove-Item -Recurse -Force $shadersTarget }
    Copy-Item $shadersSource $shadersTarget -Recurse -Force
}

$commit = ''
try { $commit = (& git -C $root rev-parse --short HEAD 2>$null).Trim() } catch { }
$manifest = [ordered]@{
    core = 'xbased'
    version = '1.4.10'
    build = $commit
    renderers = @('VULKAN')
    audioDrivers = @('sdl')
    features = @(
        'playback', 'present', 'input', 'stats', 'stats-basic',
        'events', 'diagnostics', 'screenshots', 'controller-kinds', 'network-nat',
        'network-lan-udp', 'network-port-forward', 'network-system-link',
        'headless',
        'save-states', 'guest-memory', 'cheats', 'mods', 'trainers',
        'texture-packs',
        'input-recording', 'tas', 'frame-hash', 'audio-wav',
        'audio-voice-workers', 'audio-device', 'audio-reopen', 'audio-volume', 'recording',
        'frame-rate-limit', 'frame-skip', 'media', 'vulkan-device',
        'shader-runtime', 'present-mode-advanced', 'present-aspect-fit', 'exclusive-fullscreen', 'exclusive-fullscreen-live',
        'overlay-diagnostics', 'overlay-stats', 'overlay-input', 'overlay-style',
        'console-profile', 'hdr', 'memory-units', 'cpu-clock', 'media-readahead',
        'disc-swap', 'dashboard'
    )
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $OutputDirectory 'xgrid-core.json') -Encoding utf8
Copy-Item (Join-Path $xbasedSource 'COPYING') (Join-Path $OutputDirectory 'COPYING') -Force
Copy-Item (Join-Path $xbasedSource 'LICENSE') (Join-Path $OutputDirectory 'LICENSE') -Force

Write-Host "Fallback core ready: $(Join-Path $OutputDirectory 'XGridCore2.exe')"
