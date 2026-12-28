# Fetch the optional librashader runtime for a Windows core.
#
# The core loads librashader.dll beside XGridCore.exe when Vulkan shader
# presets are selected and falls back to the built-in filters when it is
# absent. The DLL is not committed to git: this script downloads the pinned
# official release for the requested Windows architecture, verifies its
# SHA-256, and extracts only librashader.dll into the core output directory so
# `scripts/package.ps1` can stage it. The official Windows release builds run
# this script; source builds need it only when they want the optional presets.
#
# Usage:
#   pwsh -File scripts/fetch-librashader.ps1
#   pwsh -File scripts/fetch-librashader.ps1 -Rid win-arm64
#   pwsh -File scripts/fetch-librashader.ps1 -Destination core/dist
#
# Linux and macOS: build librashader from the pinned source revision and put
# librashader.so or librashader.dylib beside the core (or point
# XGRID_LIBRASHADER at it). See docs/guides/display.md.
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Rid = 'win-x64',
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

$runningOnWindows = $PSVersionTable.PSVersion.Major -lt 6 -or $IsWindows
if (-not $runningOnWindows) {
    throw 'This script fetches the official Windows librashader release; build librashader from source on Linux or macOS.'
}

$tag = 'librashader-v0.12.0'
$artifacts = @{
    'win-x64' = @{
        File = 'librashader-x86_64-windows-v0.12.0-optimized.zip'
        Sha256 = '521FE0F364BFA705883F9E99FB1733A3A24F0F403BCC5591B6B78F6CFF289183'
        DllSha256 = '1890F647C7FBE52D4CC591526DB24367CACA284996855C4565C6003C7E46F8CC'
    }
    'win-arm64' = @{
        File = 'librashader-aarch64-windows-v0.12.0-optimized.zip'
        Sha256 = 'ACEA3871D7C1CF345AE9DA47378B399D89A1E05496160A652103BA5B7B5EB775'
        DllSha256 = '51DF606E1EB71D197BFC7B4C1095B0C995821BB4C49E81E9EE769FF7B9D969A7'
    }
}
$artifact = $artifacts[$Rid]
$url = "https://github.com/SnowflakePowered/librashader/releases/download/$tag/$($artifact.File)"
$expected = $artifact.Sha256
$dll = Join-Path $dest 'librashader.dll'

if (-not $Force -and (Test-Path -LiteralPath $dll)) {
    $existing = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    if ($existing -eq $artifact.DllSha256) {
        Write-Host "librashader.dll is already present ($existing)."
        exit 0
    }
    Write-Host "librashader.dll does not match the pinned $Rid artifact ($existing); replacing it."
    Remove-Item -LiteralPath $dll -Force
}

New-Item -ItemType Directory -Force $dest | Out-Null
$temp = Join-Path ([IO.Path]::GetTempPath()) ("xgrid-librashader-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $temp | Out-Null
try {
    $zip = Join-Path $temp 'librashader.zip'
    Write-Host "downloading $tag $Rid ..."
    Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        throw "librashader archive SHA-256 mismatch: got $actual, expected $expected"
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $archive.Entries |
            Where-Object { $_.FullName -eq 'librashader.dll' } |
            Select-Object -First 1
        if ($null -eq $entry) {
            throw 'the librashader archive does not contain librashader.dll'
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dll, $true)
    }
    finally {
        $archive.Dispose()
    }

    $dllHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    if ($dllHash -ne $artifact.DllSha256) {
        Remove-Item -LiteralPath $dll -Force -ErrorAction SilentlyContinue
        throw "librashader.dll SHA-256 mismatch: got $dllHash, expected $($artifact.DllSha256)"
    }
    Write-Host "librashader $tag ($Rid) -> $dll ($dllHash)"
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}
