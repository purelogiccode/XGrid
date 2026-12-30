# Record or verify the MSYS2 MINGW64 packages that build and ship the Windows core.
#
# The Windows release links SDL3, GLib, OpenSSL, zlib, zstd, LZ4, x264 and their
# transitive DLLs from the host MSYS2 installation. Recording the package set
# makes the shipped binary closure reviewable; the Meson fallback pins do not
# describe it.
#
# Usage:
#   pwsh -File scripts/msys2-lock.ps1              # compare installed MINGW64 packages
#   pwsh -File scripts/msys2-lock.ps1 -Write       # refresh the lock after review
#   pwsh -File scripts/msys2-lock.ps1 -Core2       # compare installed CLANG64 packages
#   pwsh -File scripts/msys2-lock.ps1 -Core2 -Write
#
# Run this on the Windows build host, not on a Linux CI runner.
param(
    [switch]$Write,
    [switch]$Core2,
    [string]$Pacman = '',
    [string]$Lock = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$defaultLock = if ($Core2) { 'core/xbased-clang64-packages.lock' } else { 'core/msys2-packages.lock' }
$lockPath = if ([string]::IsNullOrWhiteSpace($Lock)) {
    Join-Path $root $defaultLock
}
elseif ([System.IO.Path]::IsPathRooted($Lock)) {
    $Lock
}
else {
    Join-Path $root $Lock
}
$toolchain = if ($Core2) { 'CLANG64' } else { 'MINGW64' }
$product = if ($Core2) { 'Core2 (xbased) build' } else { 'Windows XGrid core' }
$verifyCommand = if ($Core2) { 'pwsh -File scripts/msys2-lock.ps1 -Core2' } else { 'pwsh -File scripts/msys2-lock.ps1' }

$pacmanPath = if (-not [string]::IsNullOrWhiteSpace($Pacman)) {
    $Pacman
}
elseif (Test-Path 'C:\msys64\usr\bin\pacman.exe') {
    'C:\msys64\usr\bin\pacman.exe'
}
else {
    $command = Get-Command pacman -ErrorAction SilentlyContinue
    if ($command) { $command.Source } else { '' }
}
if (-not $pacmanPath -or -not (Test-Path $pacmanPath)) {
    throw 'pacman was not found; install MSYS2 or pass -Pacman <path>.'
}

# Build tools and the direct runtime libraries that the Windows core links or
# redistributes. Transitive packages (nghttp2, idn2, brotli, ...) ship too, so
# they are recorded as well.
$packagesPrimary = @(
    'mingw-w64-x86_64-brotli'
    'mingw-w64-x86_64-cmake'
    'mingw-w64-x86_64-curl'
    'mingw-w64-x86_64-gcc'
    'mingw-w64-x86_64-gcc-libs'
    'mingw-w64-x86_64-gettext-runtime'
    'mingw-w64-x86_64-glib2'
    'mingw-w64-x86_64-gmp'
    'mingw-w64-x86_64-libepoxy'
    'mingw-w64-x86_64-libiconv'
    'mingw-w64-x86_64-libidn2'
    'mingw-w64-x86_64-libpsl'
    'mingw-w64-x86_64-libsamplerate'
    'mingw-w64-x86_64-libssh2'
    'mingw-w64-x86_64-libusb'
    'mingw-w64-x86_64-libunistring'
    'mingw-w64-x86_64-libwinpthread'
    'mingw-w64-x86_64-libx264'
    'mingw-w64-x86_64-lz4'
    'mingw-w64-x86_64-meson'
    'mingw-w64-x86_64-nghttp2'
    'mingw-w64-x86_64-nghttp3'
    'mingw-w64-x86_64-ngtcp2'
    'mingw-w64-x86_64-ninja'
    'mingw-w64-x86_64-openssl'
    'mingw-w64-x86_64-pcre2'
    'mingw-w64-x86_64-pixman'
    'mingw-w64-x86_64-pkgconf'
    'mingw-w64-x86_64-python'
    'mingw-w64-x86_64-sdl3'
    'mingw-w64-x86_64-winpthreads'
    'mingw-w64-x86_64-xxhash'
    'mingw-w64-x86_64-zlib'
    'mingw-w64-x86_64-zstd'
)

# The CLANG64 toolchain and CMake closure that builds Core2; xbased vendors
# its SDL3 and libs, so the C/C++ toolchain, ninja and CMake's zlib/runtime
# dependencies are the host packages it relies on.
$packagesCore2 = @(
    'mingw-w64-clang-x86_64-brotli'
    'mingw-w64-clang-x86_64-bzip2'
    'mingw-w64-clang-x86_64-ca-certificates'
    'mingw-w64-clang-x86_64-clang'
    'mingw-w64-clang-x86_64-clang-libs'
    'mingw-w64-clang-x86_64-cmake'
    'mingw-w64-clang-x86_64-compiler-rt'
    'mingw-w64-clang-x86_64-cppdap'
    'mingw-w64-clang-x86_64-crt'
    'mingw-w64-clang-x86_64-curl'
    'mingw-w64-clang-x86_64-expat'
    'mingw-w64-clang-x86_64-gettext-runtime'
    'mingw-w64-clang-x86_64-gmp'
    'mingw-w64-clang-x86_64-gnutls'
    'mingw-w64-clang-x86_64-headers'
    'mingw-w64-clang-x86_64-jsoncpp'
    'mingw-w64-clang-x86_64-libarchive'
    'mingw-w64-clang-x86_64-libb2'
    'mingw-w64-clang-x86_64-libc++'
    'mingw-w64-clang-x86_64-libc++-runtime'
    'mingw-w64-clang-x86_64-libffi'
    'mingw-w64-clang-x86_64-libiconv'
    'mingw-w64-clang-x86_64-libidn2'
    'mingw-w64-clang-x86_64-libpsl'
    'mingw-w64-clang-x86_64-libssh2'
    'mingw-w64-clang-x86_64-libtasn1'
    'mingw-w64-clang-x86_64-libunistring'
    'mingw-w64-clang-x86_64-libunwind'
    'mingw-w64-clang-x86_64-libuv'
    'mingw-w64-clang-x86_64-libwinpthread'
    'mingw-w64-clang-x86_64-libxml2'
    'mingw-w64-clang-x86_64-lld'
    'mingw-w64-clang-x86_64-llvm-libs'
    'mingw-w64-clang-x86_64-llvm-tools'
    'mingw-w64-clang-x86_64-lz4'
    'mingw-w64-clang-x86_64-nettle'
    'mingw-w64-clang-x86_64-nghttp2'
    'mingw-w64-clang-x86_64-nghttp3'
    'mingw-w64-clang-x86_64-ngtcp2'
    'mingw-w64-clang-x86_64-ninja'
    'mingw-w64-clang-x86_64-openssl'
    'mingw-w64-clang-x86_64-p11-kit'
    'mingw-w64-clang-x86_64-pcre2'
    'mingw-w64-clang-x86_64-pkgconf'
    'mingw-w64-clang-x86_64-rhash'
    'mingw-w64-clang-x86_64-wineditline'
    'mingw-w64-clang-x86_64-winpthreads'
    'mingw-w64-clang-x86_64-xz'
    'mingw-w64-clang-x86_64-zlib'
    'mingw-w64-clang-x86_64-zstd'
)

$packages = if ($Core2) { $packagesCore2 } else { $packagesPrimary }
$packages = $packages | Sort-Object -Unique

$query = & $pacmanPath -Q 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "pacman -Q failed (exit $LASTEXITCODE):`n$($query -join "`n")"
}

$installed = @{}
foreach ($line in $query) {
    if ($line -match '^(\S+)\s+(\S+)$') {
        $installed[$Matches[1]] = $Matches[2]
    }
}

if ($Write) {
    $missing = @($packages | Where-Object { -not $installed.ContainsKey($_) })
    if ($missing.Count -gt 0) {
        throw "cannot write the lock; install these MSYS2 packages first: $($missing -join ', ')"
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("# MSYS2 $toolchain package lock for the $product.")
    $lines.Add('# Generated ' + (Get-Date -Format 'yyyy-MM-dd') + ' by scripts/msys2-lock.ps1 -Write.')
    $lines.Add('# This is the build-host package set; it is not a Meson dependency lock.')
    $lines.Add("# Verify with: $verifyCommand")
    $lines.Add('# Format: <package> <version>')
    foreach ($name in $packages) {
        $lines.Add("$name $($installed[$name])")
    }

    $directory = Split-Path -Parent $lockPath
    if ($directory) { New-Item -ItemType Directory -Force $directory | Out-Null }
    [System.IO.File]::WriteAllText(
        $lockPath,
        ($lines -join "`n") + "`n",
        [System.Text.UTF8Encoding]::new($false))
    Write-Host ("Wrote {0} packages to {1}" -f $packages.Count, $lockPath)
    exit 0
}

if (-not (Test-Path $lockPath)) {
    $writeCommand = if ($Core2) { 'pwsh -File scripts/msys2-lock.ps1 -Core2 -Write' } else { 'pwsh -File scripts/msys2-lock.ps1 -Write' }
    throw "missing $lockPath; run '$writeCommand' on the build host."
}

$expected = @{}
$problems = [System.Collections.Generic.List[string]]::new()
foreach ($line in Get-Content $lockPath) {
    $text = $line.Trim()
    if (-not $text -or $text.StartsWith('#')) { continue }
    if ($text -match '^(\S+)\s+(\S+)$') {
        $expected[$Matches[1]] = $Matches[2]
    }
    else {
        $problems.Add("unparsable lock line: $line")
    }
}

foreach ($name in $packages) {
    if (-not $expected.ContainsKey($name)) {
        $problems.Add("lock does not record $name")
    }
    elseif (-not $installed.ContainsKey($name)) {
        $problems.Add("missing installed package $name")
    }
    elseif ($expected[$name] -ne $installed[$name]) {
        $problems.Add("$name is $($installed[$name]) but the lock records $($expected[$name])")
    }
}
foreach ($name in $expected.Keys) {
    if ($packages -notcontains $name) {
        $problems.Add("lock records $name, which is not in the package list")
    }
}

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) {
        Write-Host "FAIL: $problem"
    }
    Write-Host 'Refresh the lock with -Write only after reviewing the package changes.'
    exit 1
}

Write-Host ("MSYS2 $toolchain lock OK: {0} packages match {1}" -f $packages.Count, $lockPath)
