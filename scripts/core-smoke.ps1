# Firmware-free smoke check for a built XGrid core.
#
# Runs the `-audio-drivers` probe and, unless -AudioDriversOnly is passed,
# starts the Xbox machine with the NULL renderer and no firmware until the core
# reports "machine ready". It needs no game, no HDD and no guest firmware, so it
# runs on a build host or CI runner.
#
# The NULL run still opens the SDL window and an OpenGL 4.0 context, because
# presentation is part of the core's normal startup. A runner without OpenGL
# must pass -AudioDriversOnly; the full release check runs on a GPU host.
#
# Usage:
#   pwsh -File scripts/core-smoke.ps1
#   pwsh -File scripts/core-smoke.ps1 -AudioDriversOnly
#   pwsh -File scripts/core-smoke.ps1 -Exe core/dist/XGridCore -TimeoutSeconds 60
param(
    [string]$Exe = '',
    [switch]$AudioDriversOnly,
    [int]$TimeoutSeconds = 90,
    [string]$WorkDir = 'wt-data/core-smoke'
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
    throw "Missing core: $Exe. Build it first with scripts/build-native-xemu.ps1 or scripts/build-native-xemu.sh."
}

$work = if ([System.IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
New-Item -ItemType Directory -Force $work | Out-Null

Write-Host "core: $Exe"
$drivers = @()
$probeOut = Join-Path $work 'audio-drivers.txt'
$probeErr = Join-Path $work 'audio-drivers-err.txt'
$probe = Start-Process -FilePath $Exe -ArgumentList @('-audio-drivers') -Wait -PassThru `
    -RedirectStandardOutput $probeOut -RedirectStandardError $probeErr
if ($probe.ExitCode -ne 0) {
    Get-Content $probeErr -ErrorAction SilentlyContinue | Select-Object -Last 20 | Write-Output
    throw "The -audio-drivers probe exited with $($probe.ExitCode)."
}
$capture = $false
foreach ($line in Get-Content $probeOut -ErrorAction SilentlyContinue) {
    if ($line -match '^Available audio drivers:') { $capture = $true; continue }
    if ($capture -and $line.Trim().Length -gt 0) { $drivers += $line.Trim() }
}
if ($drivers.Count -eq 0) {
    throw 'The -audio-drivers probe listed no drivers.'
}
Write-Host ("audio: {0}" -f ($drivers -join ', '))

$required = @('none', 'wav')
if ($IsWindows) { $required += 'dsound' }
$missing = @($required | Where-Object { $drivers -notcontains $_ })
if ($missing.Count -gt 0) {
    throw "The core did not register: $($missing -join ', ')"
}

if ($AudioDriversOnly) {
    Write-Output 'CORE SMOKE OK: audio drivers registered (null run skipped).'
    exit 0
}

$config = Join-Path $work 'xemu.toml'
@"
[general]
show_welcome = false

[general.updates]
check = false

[display]
renderer = 'NULL'

[display.window]
startup_size = 'last_used'
last_width = 640
last_height = 480
vsync = false

[display.ui]
show_menubar = false
show_notifications = false

[sys]
mem_limit = '64'
avpack = 'hdtv'
"@ | Set-Content $config -NoNewline

$stdout = Join-Path $work 'null-run-out.txt'
$stderr = Join-Path $work 'null-run-err.txt'
Remove-Item $stdout, $stderr -Force -ErrorAction SilentlyContinue
$arguments = @('-config_path', $config, '-audio', 'none')
$process = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru `
    -RedirectStandardOutput $stdout -RedirectStandardError $stderr
$deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
$ready = $false
while ([DateTime]::UtcNow -lt $deadline) {
    if ($process.HasExited) { break }
    try {
        if (Select-String -Path $stderr -Pattern 'xgrid-core: machine ready' -Quiet -ErrorAction Stop) {
            $ready = $true
            break
        }
    }
    catch {
        # The file exists but is still being written; retry on the next tick.
    }
    Start-Sleep -Milliseconds 250
}

if (-not $process.HasExited) {
    try { $process.Kill($true) } catch { }
    $null = $process.WaitForExit(5000)
}

if (-not $ready) {
    Get-Content $stderr -ErrorAction SilentlyContinue | Select-Object -Last 20 | Write-Output
    throw 'The null run did not reach "xgrid-core: machine ready" without guest firmware.'
}

$wasapiReady = $false
if ($IsWindows -and ($drivers -contains 'wasapi')) {
    # A host with no audio endpoint must still boot: WASAPI keeps the driver
    # alive and discards the mix instead of failing the launch.
    $wasapiOut = Join-Path $work 'wasapi-run-out.txt'
    $wasapiErr = Join-Path $work 'wasapi-run-err.txt'
    Remove-Item $wasapiOut, $wasapiErr -Force -ErrorAction SilentlyContinue
    $wasapiArgs = @('-config_path', $config, '-audio', 'wasapi')
    $wasapiProcess = Start-Process -FilePath $Exe -ArgumentList $wasapiArgs -PassThru `
        -RedirectStandardOutput $wasapiOut -RedirectStandardError $wasapiErr
    $wasapiDeadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $wasapiDeadline) {
        if ($wasapiProcess.HasExited) { break }
        try {
            if (Select-String -Path $wasapiErr -Pattern 'xgrid-core: machine ready' -Quiet -ErrorAction Stop) {
                $wasapiReady = $true
                break
            }
        }
        catch {
            # The file exists but is still being written; retry on the next tick.
        }
        Start-Sleep -Milliseconds 250
    }

    if (-not $wasapiProcess.HasExited) {
        try { $wasapiProcess.Kill($true) } catch { }
        $null = $wasapiProcess.WaitForExit(5000)
    }

    if (-not $wasapiReady) {
        Get-Content $wasapiErr -ErrorAction SilentlyContinue | Select-Object -Last 20 | Write-Output
        throw 'The WASAPI run did not reach "xgrid-core: machine ready".'
    }
}

if ($wasapiReady) {
    Write-Output ("CORE SMOKE OK: audio {0}; null and WASAPI runs reached machine ready." -f ($drivers -join ', '))
}
else {
    Write-Output ("CORE SMOKE OK: audio {0}; null run reached machine ready." -f ($drivers -join ', '))
}
