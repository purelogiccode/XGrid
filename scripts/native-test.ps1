# Run the XGrid native unit and Xbox tests against an existing build tree.
#
# The build itself is scripts/build-native-xemu.ps1. This script is shared by
# the Windows CI job and local development so the test list is defined once.
#
# Usage:
#   pwsh -File scripts/native-test.ps1
#   pwsh -File scripts/native-test.ps1 -Build core/build

param(
    [string]$Build = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Build)) {
    $Build = if ($env:XGRID_NATIVE_BUILD) {
        $env:XGRID_NATIVE_BUILD
    } else {
        Join-Path $root 'core/build'
    }
}
if (-not (Test-Path (Join-Path $Build 'build.ninja'))) {
    throw "Missing native build at $Build; run scripts/build-native-xemu.ps1 first."
}

$tests = @(
    'test-xgrid-command'
    'test-xgrid-control-parse'
    'test-xgrid-context'
    'test-xgrid-diagnostics'
    'test-xgrid-events'
    'test-xgrid-graphs'
    'test-xgrid-stats-overlay'
    'test-xgrid-renderdoc'
    'test-xgrid-speed'
    'test-xgrid-mailbox'
    'test-xgrid-frame'
    'test-xgrid-host-input'
    'test-xgrid-input-latency'
    'test-xgrid-cpu-pace'
    'test-xgrid-snapshot'
    'test-xgrid-xid'
    'test-xgrid-lightgun'
    'test-xgrid-lifecycle'
    'test-xgrid-settings'
    'test-xgrid-media'
    'test-xgrid-folder'
    'test-xgrid-media-cache'
    'test-xgrid-decode-cache'
    'test-xgrid-dvd-auth'
    'test-xgrid-eeprom'
    'test-xgrid-video-timing'
    'test-xgrid-pvideo'
    'test-xgrid-p3-approx'
    'test-xgrid-pgraph'
    'test-xgrid-vk-overrides'
    'test-xgrid-xblc'
    'test-xgrid-voice-list'
    'test-xgrid-dsp-run'
    'test-xgrid-mixeng'
    'test-xgrid-subframe'
    'test-xgrid-cheats'
    'test-xgrid-mods'
    'test-xgrid-media-worker'
    'test-xgrid-fuzz'
    'test-xgrid-fuzz-block'
    'test-xgrid-shaders'
    'test-xgrid-shader-cache'
    'test-xgrid-record-avi'
    'test-xgrid-record-mp4'
    'test-xgrid-record-queue'
)

if ($IsWindows) {
    $msys = $env:MSYS2_ROOT
    if ([string]::IsNullOrWhiteSpace($msys)) {
        $msys = @(
            'C:\msys64',
            (Join-Path $env:USERPROFILE 'msys64')
        ) | Where-Object { Test-Path (Join-Path $_ 'usr/bin/bash.exe') } |
            Select-Object -First 1
    }
    if ([string]::IsNullOrWhiteSpace($msys)) {
        throw 'MSYS2 was not found; set MSYS2_ROOT or install to C:\msys64.'
    }

    $toolchain = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') {
        'clangarm64'
    } else {
        'mingw64'
    }
    $env:MSYSTEM = if ($toolchain -eq 'clangarm64') { 'CLANGARM64' } else { 'MINGW64' }
    $env:PATH = "$msys\$toolchain\bin;$msys\usr\bin;$env:PATH"

    $meson = Join-Path $Build 'pyvenv/bin/meson.exe'
    if (-not (Test-Path $meson)) {
        $meson = Join-Path $msys "$toolchain/bin/meson.exe"
    }
    if (-not (Test-Path $meson)) {
        throw "meson was not found under $msys."
    }
} else {
    $meson = 'meson'
}

# Optional tests, such as the MP4 recorder when x264 is absent, are not in the
# build. Select only the names Meson knows about instead of failing the gate.
$available = & $meson test -C $Build --list |
    ForEach-Object { ($_ -split ':')[-1] }
$selected = @($tests | Where-Object { $available -contains $_ })
if ($selected.Count -eq 0) {
    throw 'None of the XGrid native tests were configured.'
}

& $meson test -C $Build --print-errorlogs @selected
if ($LASTEXITCODE -ne 0) {
    throw "The XGrid native unit tests failed with exit code $LASTEXITCODE."
}

& $meson test -C $Build --print-errorlogs --suite xbox
if ($LASTEXITCODE -ne 0) {
    throw "The Xbox native tests failed with exit code $LASTEXITCODE."
}
