# Verifies the core writes a crash report when it dies unexpectedly.
#
# Runs the standalone core with XGRID_CRASH_TEST=1, which faults before the
# machine starts, so the check needs no firmware, game, GPU or audio endpoint.
# Windows must produce a minidump plus a text summary; Linux and macOS must
# produce the backtrace summary.
#
# Usage:
#   pwsh -File scripts/crash-report-check.ps1
#   pwsh -File scripts/crash-report-check.ps1 -Exe core/dist/XGridCore.exe
param(
    [string]$Exe = '',
    [string]$WorkDir = 'wt-data/crash-report'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = if ($IsWindows) { Join-Path $root 'core/dist/XGridCore.exe' } else { Join-Path $root 'core/dist/XGridCore' }
}
elseif (-not [System.IO.Path]::IsPathRooted($Exe)) {
    $Exe = Join-Path $root $Exe
}
if (-not (Test-Path $Exe)) {
    throw "Missing core: $Exe. Build it first with scripts/build-native-xemu.ps1."
}

$work = if ([System.IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
if (Test-Path $work) {
    Remove-Item -Recurse -Force $work
}
$dumps = Join-Path $work 'dumps'
New-Item -ItemType Directory -Force $dumps | Out-Null

$start = [System.Diagnostics.ProcessStartInfo]::new()
$start.FileName = $Exe
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.Environment['XGRID_CRASH_DIR'] = $dumps
$start.Environment['XGRID_CRASH_TEST'] = '1'
$start.WorkingDirectory = $work

Write-Host "core: $Exe"
$process = [System.Diagnostics.Process]::Start($start)
$stdoutTask = $process.StandardOutput.ReadToEndAsync()
$stderrTask = $process.StandardError.ReadToEndAsync()
$process.WaitForExit()
$null = $stdoutTask.Result

if ($process.ExitCode -eq 0) {
    throw 'The core exited cleanly with XGRID_CRASH_TEST set.'
}

$reports = @(Get-ChildItem $dumps -File)
if ($reports.Count -eq 0) {
    Write-Output $stderrTask.Result
    throw "The core exited with $($process.ExitCode) and left no report in $dumps."
}

$summary = $reports | Where-Object Extension -eq '.txt' | Select-Object -First 1
if ($null -eq $summary) {
    throw 'The core wrote no crash summary.'
}
if ((Get-Content $summary.FullName -Raw) -notmatch 'xgrid-core crash') {
    throw "The crash summary has no header: $($summary.FullName)"
}

$dump = $reports | Where-Object Extension -eq '.dmp' | Select-Object -First 1
if ($IsWindows -and $null -eq $dump) {
    throw 'Windows did not write a minidump.'
}

if ($null -ne $dump) {
    Write-Host ("minidump: {0} ({1} bytes)" -f $dump.FullName, $dump.Length)
}
Write-Host "summary: $($summary.FullName)"

$event = $reports | Where-Object Extension -eq '.json' | Select-Object -First 1
if ($null -eq $event) {
    throw 'The core wrote no crash event JSON.'
}
$payload = Get-Content $event.FullName -Raw | ConvertFrom-Json
if ($payload.type -ne 3 -or $payload.level -ne 2) {
    throw "The crash event has the wrong type or level: $($event.FullName)"
}
if ([string]::IsNullOrWhiteSpace($payload.message)) {
    throw "The crash event has no message: $($event.FullName)"
}
Write-Host ("event: {0} ({1})" -f $event.FullName, $payload.message)

Write-Output ("CRASH REPORT OK: exit {0}, {1} report(s)." -f $process.ExitCode, $reports.Count)
exit 0
