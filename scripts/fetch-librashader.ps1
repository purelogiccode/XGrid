# Fetch the optional librashader runtime for the Windows core.
#
# The core loads librashader.dll beside XGridCore.exe when Vulkan shader
# presets are selected and falls back to the built-in filters when it is
# absent. The DLL is not committed to git: this script downloads the pinned
# official release, verifies its SHA-256, and extracts only librashader.dll
# into the core output directory so `scripts/package.ps1` can stage it.
#
# Usage:
#   pwsh -File scripts/fetch-librashader.ps1
#   pwsh -File scripts/fetch-librashader.ps1 -Destination core/dist
#
# Linux and macOS: build librashader from the pinned source revision and put
# librashader.so or librashader.dylib beside the core (or point
# XGRID_LIBRASHADER at it). See docs/guides/display.md.
param(
    [string]$Destination = 'core/dist',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dest = if ([IO.Path]::IsPathRooted($Destination)) {
    $Destination
} else {
    Join-Path $root $Destination
}

if (-not $IsWindows) {
    throw 'This script fetches the official Windows x64 librashader release; build librashader from source on Linux or macOS.'
}

$tag = 'librashader-v0.12.0'
$url = "https://github.com/SnowflakePowered/librashader/releases/download/$tag/librashader-x86_64-windows-v0.12.0-optimized.zip"
$expected = '521FE0F364BFA705883F9E99FB1733A3A24F0F403BCC5591B6B78F6CFF289183'
$dll = Join-Path $dest 'librashader.dll'

if (-not $Force -and (Test-Path -LiteralPath $dll)) {
    $existing = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    Write-Host "librashader.dll is already present ($existing)."
    exit 0
}

New-Item -ItemType Directory -Force $dest | Out-Null
$temp = Join-Path ([IO.Path]::GetTempPath()) ("xgrid-librashader-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $temp | Out-Null
try {
    $zip = Join-Path $temp 'librashader.zip'
    Write-Host "downloading $tag ..."
    Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        throw "librashader archive SHA-256 mismatch: got $actual, expected $expected"
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $archive.Entries | Where-Object { $_.FullName -eq 'librashader.dll' } | Select-Object -First 1
        if ($null -eq $entry) {
            throw 'the librashader archive does not contain librashader.dll'
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dll, $true)
    }
    finally {
        $archive.Dispose()
    }

    $dllHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    Write-Host "librashader $tag -> $dll ($dllHash)"
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}
