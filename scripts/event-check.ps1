# Verifies the shell consumes the core event stream end to end.
#
# Runs the shell headless against the standalone core with a real disc, then
# requires the Activity output to carry the core's start and stop events. The
# check needs firmware, an HDD image and one game image, so it is a development
# and release-host check rather than a hosted-CI gate.
#
# Usage:
#   pwsh -File scripts/event-check.ps1
#   pwsh -File scripts/event-check.ps1 -Disc 'D:\Games\Halo.iso' -Seconds 12
param(
    [string]$Disc = 'D:\Samples\XBOXReady\007 - Agent Under Fire (USA).iso',
    [int]$Seconds = 8,
    [string]$DataDir = 'wt-data/event-check',
    [string]$Core = '',
    [string]$Shell = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Resolve-RepoPath([string]$path, [string]$label) {
    $resolved = if ([System.IO.Path]::IsPathRooted($path)) { $path } else { Join-Path $root $path }
    if (-not (Test-Path $resolved)) {
        throw "Missing ${label}: $resolved"
    }
    return (Resolve-Path $resolved).Path
}

if ([string]::IsNullOrWhiteSpace($Shell)) {
    $Shell = Join-Path $root 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe'
}
if ([string]::IsNullOrWhiteSpace($Core)) {
    $Core = Join-Path $root 'xemu/dist/XGridCore.exe'
}

$shellPath = Resolve-RepoPath $Shell 'shell'
$corePath = Resolve-RepoPath $Core 'core'
$discPath = Resolve-RepoPath $Disc 'disc'
$bios = Resolve-RepoPath 'data/xemu/Complex_4627.bin' 'BIOS'
$mcpx = Resolve-RepoPath 'data/xemu/mcpx_1.0.bin' 'MCPX ROM'
$eeprom = Resolve-RepoPath 'data/xemu/eeprom.bin' 'EEPROM'
$hdd = Resolve-RepoPath 'data/xemu/xbox_hdd.qcow2' 'HDD image'

$work = if ([System.IO.Path]::IsPathRooted($DataDir)) { $DataDir } else { Join-Path $root $DataDir }
if (Test-Path $work) {
    Remove-Item -Recurse -Force $work
}
New-Item -ItemType Directory -Force $work | Out-Null

$stdout = Join-Path $work 'out.txt'
$stderr = Join-Path $work 'err.txt'
$summary = Join-Path $work 'run.json'

Write-Host "shell: $shellPath"
Write-Host "core:  $corePath"
$arguments = @(
    '--headless', '--seconds', $Seconds,
    '--renderer', 'OPENGL',
    '--disc', $discPath,
    '--data-dir', $work,
    '--core', $corePath,
    '--bios', $bios,
    '--mcpx', $mcpx,
    '--eeprom', $eeprom,
    '--hdd', $hdd,
    '--summary', $summary
)

$process = Start-Process -FilePath $shellPath -ArgumentList $arguments `
    -WorkingDirectory $work -PassThru -RedirectStandardOutput $stdout `
    -RedirectStandardError $stderr
$process.WaitForExit(120000) | Out-Null
if (-not $process.HasExited) {
    $process.Kill()
    throw 'The headless shell did not finish within two minutes.'
}

if ($process.ExitCode -ne 0) {
    Get-Content $stderr -ErrorAction SilentlyContinue | Select-Object -Last 20 | Write-Output
    throw "The headless shell exited with $($process.ExitCode)."
}

$lines = @(Get-Content $stdout -ErrorAction SilentlyContinue)
$required = @('[core:core] starting', '[core:core] stopped')
$missing = @($required | Where-Object {
    $needle = $_
    -not ($lines | Where-Object { $_.Contains($needle, [System.StringComparison]::Ordinal) })
})
if ($missing.Count -gt 0) {
    $lines | Select-Object -Last 20 | Write-Output
    throw "The shell did not log the core events: $($missing -join ', ')"
}

$frames = ($lines | Where-Object { $_ -match 'frames=(\d+)' } | Select-Object -First 1)
Write-Host ($lines | Where-Object { $_ -match '\[core:' } | Select-Object -First 2)
if ($frames) {
    Write-Host $frames
}
Write-Output "EVENT CHECK OK: start/stop events reached the shell."
exit 0
