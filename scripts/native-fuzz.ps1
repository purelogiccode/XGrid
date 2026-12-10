# Run the long parser fuzz pass against an existing native build.
#
# The same tests run a short pass in scripts/native-test.*. This script is the
# nightly/manual long pass: 20,000 mutated media images and 2,000 mutated
# containers per target by default. A crash leaves the current input in the
# system temp folder; see docs/development/fuzzing.md.
#
# Usage:
#   pwsh -File scripts/native-fuzz.ps1
#   pwsh -File scripts/native-fuzz.ps1 -MediaIterations 100000 -Seed 0x1234

param(
    [string]$Build = '',
    [int]$MediaIterations = 20000,
    [int]$ContainerIterations = 2000,
    [string]$Seed = ''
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
    $env:PATH = "$msys\$toolchain\bin;$msys\usr\bin;$env:PATH"
}

$media = Join-Path $Build 'tests/unit/test-xgrid-fuzz.exe'
$containers = Join-Path $Build 'tests/unit/test-xgrid-fuzz-block.exe'
if (-not (Test-Path $media) -or -not (Test-Path $containers)) {
    throw "The fuzz tests are not built under $Build; run scripts/build-native-xemu.ps1 first."
}

$env:XGRID_FUZZ_ITERATIONS = [string]$MediaIterations
$env:XGRID_FUZZ_BLOCK_ITERATIONS = [string]$ContainerIterations
if (-not [string]::IsNullOrWhiteSpace($Seed)) {
    $env:XGRID_FUZZ_SEED = $Seed
    $env:XGRID_FUZZ_BLOCK_SEED = $Seed
}

try {
    & $media --tap -k
    if ($LASTEXITCODE -ne 0) {
        throw "The media fuzz pass failed with exit code $LASTEXITCODE."
    }

    & $containers --tap -k
    if ($LASTEXITCODE -ne 0) {
        throw "The container fuzz pass failed with exit code $LASTEXITCODE."
    }
} finally {
    Remove-Item Env:\XGRID_FUZZ_ITERATIONS, Env:\XGRID_FUZZ_BLOCK_ITERATIONS,
        Env:\XGRID_FUZZ_SEED, Env:\XGRID_FUZZ_BLOCK_SEED -ErrorAction SilentlyContinue
}
