# WASAPI playback soak for a native XGrid core.
#
# Starts the core with a guest and the WASAPI backend, samples the statistics
# command for the requested duration, and reports the audio mode, format,
# queued frames and underrun count. A clean run has an active shared or exclusive
# voice and zero underruns. -StallSeconds additionally suspends the process long
# enough for the endpoint to drain and checks that the underrun counter moves.
#
# The guest only needs to keep the APU mix running; a disc is optional. Firmware
# and an HDD image are required. This is a release-host check: it needs a real
# Windows audio endpoint. The core runs with a display sink so its window stays
# hidden; only audio is under test.
#
# Usage (from the repo root, after scripts/build-native-xemu.ps1):
#   pwsh -File scripts/wasapi-soak.ps1 -Minutes 10
#   pwsh -File scripts/wasapi-soak.ps1 -Minutes 1 -Disc 'D:\Samples\XBOXReady\007 - Agent Under Fire (USA).iso'
#   pwsh -File scripts/wasapi-soak.ps1 -Minutes 1 -StallSeconds 4
param(
    [string]$Exe = '',
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$Disc = '',
    [string]$Audio = 'wasapi',
    [ValidateSet(10, 20, 50)]
    [int]$LatencyMs = 50,
    [switch]$RequireLowLatency,
    [ValidateSet('NULL', 'OPENGL', 'VULKAN')]
    [string]$Renderer = 'NULL',
    [int]$Minutes = 10,
    [int]$SampleSeconds = 10,
    [int]$BootTimeoutSeconds = 120,
    [int]$StallSeconds = 0,
    [string]$WorkDir = 'wt-data/wasapi-soak'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root 'core/dist/XGridCore.exe'
}
elseif (-not [System.IO.Path]::IsPathRooted($Exe)) {
    $Exe = Join-Path $root $Exe
}
if (-not (Test-Path $Exe)) {
    throw "Missing core: $Exe. Build it with scripts/build-native-xemu.ps1 first."
}
if (-not $IsWindows) {
    throw 'The WASAPI soak needs Windows and a real audio endpoint.'
}
if ($Minutes -lt 1 -or $Minutes -gt 120) {
    throw "Minutes must be 1..120, not $Minutes"
}
if ($SampleSeconds -lt 1) {
    throw "SampleSeconds must be at least 1"
}

$work = if ([System.IO.Path]::IsPathRooted($WorkDir)) {
    $WorkDir
}
else {
    Join-Path $root $WorkDir
}
New-Item -ItemType Directory -Force $work | Out-Null

$firmware = (Resolve-Path $FirmwareDir).Path
$sourceHdd = (Resolve-Path $Hdd).Path
$discPath = if ($Disc) { (Resolve-Path $Disc).Path } else { '' }

# Work on a copy so the soak does not change the development HDD image.
$hddCopy = Join-Path $work 'hdd.qcow2'
if (-not (Test-Path $hddCopy)) {
    Write-Host "copying the hard disk image to $hddCopy ..."
    Copy-Item $sourceHdd $hddCopy -Force
}

$config = Join-Path $work 'xemu.toml'
$toml = @"
[general]
show_welcome = false

[general.updates]
check = false

[display]
renderer = '$Renderer'

[display.window]
last_width = 640
last_height = 480
vsync = false

[display.ui]
show_menubar = false
show_notifications = false

[sys]
mem_limit = '64'
avpack = 'hdtv'

[sys.files]
bootrom_path = '$(Join-Path $firmware 'mcpx_1.0.bin')'
flashrom_path = '$(Join-Path $firmware 'Complex_4627.bin')'
eeprom_path = '$(Join-Path $firmware 'eeprom.bin')'
hdd_path = '$hddCopy'
"@
if ($discPath) {
    $toml += "`ndvd_path = '$discPath'"
}
Set-Content -Path $config -Value $toml -NoNewline

$portFile = Join-Path $work 'control.port'
$token = '0123456789abcdef0123456789abcdef'
Remove-Item $portFile -ErrorAction SilentlyContinue
$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
# A display sink makes the core hide its SDL window; the soak only needs audio.
$env:XGRID_DISPLAY_SHM = 'xgrid-wasapi-soak-' + [Guid]::NewGuid().ToString('N')

$stdout = Join-Path $work 'soak-out.txt'
$stderr = Join-Path $work 'soak-err.txt'
Remove-Item $stdout, $stderr -Force -ErrorAction SilentlyContinue

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class SoakProcess {
    [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr handle);
    [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr handle);
}
"@

function Read-Stats([System.IO.StreamReader]$reader, [System.IO.StreamWriter]$writer) {
    $writer.WriteLine('STATS')
    $line = $reader.ReadLine()
    if (-not $line -or -not $line.StartsWith('OK ')) {
        throw "STATS failed: $line"
    }

    $bytes = [Convert]::FromBase64String($line.Substring(3))
    if ($bytes.Length -lt 128) {
        throw "STATS returned $($bytes.Length) bytes; expected 128"
    }

    return [pscustomobject]@{
        GuestFrames = [BitConverter]::ToUInt64($bytes, 8)
        FrameRate = [BitConverter]::ToUInt32($bytes, 16)
        AudioMode = [BitConverter]::ToUInt32($bytes, 36)
        BufferFrames = [BitConverter]::ToUInt32($bytes, 40)
        Frequency = [BitConverter]::ToUInt32($bytes, 44)
        PaddingFrames = [BitConverter]::ToUInt32($bytes, 48)
        Underruns = [BitConverter]::ToUInt64($bytes, 56)
        PeriodFrames = if ($bytes.Length -ge 160) {
            [BitConverter]::ToUInt32($bytes, 156)
        } else {
            0
        }
    }
}

function Mode-Name([uint32]$mode) {
    switch ($mode) {
        1 { 'shared' }
        2 { 'exclusive' }
        3 { 'silent' }
        default { 'none' }
    }
}

$audioArg = $Audio
if ($LatencyMs -lt 50) {
    if (-not [string]::Equals($Audio, 'wasapi', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'LatencyMs requires the wasapi backend.'
    }
    $audioArg += ",latency=$($LatencyMs * 1000)"
    if ($LatencyMs -eq 10) {
        $audioArg += ',timer-period=5000'
    }
}

Write-Host "core: $Exe"
Write-Host "audio: $audioArg, guest: $(if ($discPath) { [System.IO.Path]::GetFileName($discPath) } else { 'dashboard' })"
Write-Host "soak: $Minutes minute(s), sample every $SampleSeconds s"

$process = Start-Process -FilePath $Exe `
    -ArgumentList @('-config_path', $config, '-audio', $audioArg) `
    -WorkingDirectory $work -PassThru `
    -RedirectStandardOutput $stdout -RedirectStandardError $stderr
$client = $null
try {
    $deadline = (Get-Date).AddSeconds($BootTimeoutSeconds)
    while (-not (Test-Path $portFile) -and (Get-Date) -lt $deadline) {
        if ($process.HasExited) { throw "The core exited with code $($process.ExitCode)." }
        Start-Sleep -Milliseconds 250
    }
    if (-not (Test-Path $portFile)) { throw 'The core control channel did not start.' }

    $port = [int](Get-Content $portFile -Raw).Trim()
    $client = New-Object System.Net.Sockets.TcpClient
    $client.Connect('127.0.0.1', $port)
    $stream = $client.GetStream()
    $writer = New-Object System.IO.StreamWriter($stream, (New-Object System.Text.UTF8Encoding($false)))
    $writer.NewLine = "`n"
    $writer.AutoFlush = $true
    $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)
    $writer.WriteLine("HELLO $token")
    if ($reader.ReadLine() -ne 'OK') { throw 'The core rejected the control channel token.' }

    # Wait for the guest to reach the machine-ready point before sampling.
    $readyDeadline = (Get-Date).AddSeconds($BootTimeoutSeconds)
    $stats = Read-Stats $reader $writer
    while ($stats.GuestFrames -lt 60 -and (Get-Date) -lt $readyDeadline) {
        Start-Sleep -Milliseconds 500
        $stats = Read-Stats $reader $writer
    }

    $samples = @()
    $started = Get-Date
    $nextSample = $started
    $end = $started.AddMinutes($Minutes)
    while ((Get-Date) -lt $end) {
        $stats = Read-Stats $reader $writer
        $samples += [pscustomobject]@{
            At = (Get-Date) - $started
            Stats = $stats
        }
        Write-Output ("[{0,5:N0}s] {1,-9} {2,5} Hz  buffer {3,4}  period {4,4}  padding {5,4}  underruns {6}" -f `
            ((Get-Date) - $started).TotalSeconds, (Mode-Name $stats.AudioMode),
            $stats.Frequency, $stats.BufferFrames, $stats.PeriodFrames,
            $stats.PaddingFrames, $stats.Underruns)
        $remaining = ($end - (Get-Date)).TotalSeconds
        if ($remaining -le 0) { break }
        Start-Sleep -Seconds ([Math]::Min($SampleSeconds, [Math]::Ceiling($remaining)))
    }

    $modes = @($samples | ForEach-Object { $_.Stats.AudioMode } | Sort-Object -Unique)
    $modeNames = @($modes | ForEach-Object { Mode-Name $_ })
    $underruns = ($samples | ForEach-Object { $_.Stats.Underruns } |
        Measure-Object -Maximum).Maximum
    $frequencies = @($samples | ForEach-Object { $_.Stats.Frequency } |
        Where-Object { $_ -gt 0 } | Sort-Object -Unique)
    $buffers = @($samples | ForEach-Object { $_.Stats.BufferFrames } |
        Where-Object { $_ -gt 0 } | Sort-Object -Unique)
    $padding = @($samples | ForEach-Object { $_.Stats.PaddingFrames })
    $minPadding = ($padding | Measure-Object -Minimum).Minimum
    $maxPadding = ($padding | Measure-Object -Maximum).Maximum
    $last = $samples[-1].Stats

    Write-Output ("samples: {0} over {1:N0} s" -f $samples.Count, ((Get-Date) - $started).TotalSeconds)
    Write-Output ("audio mode: {0}; frequency {1} Hz; buffer {2} frames" -f `
        ($modeNames -join ', '), ($frequencies -join ', '), ($buffers -join ', '))
    Write-Output ("padding: {0}..{1} frames; underruns: {2}; guest frames: {3}" -f `
        $minPadding, $maxPadding, $underruns, $last.GuestFrames)

    $periodFrames = 0
    $periodValues = @($samples | ForEach-Object { $_.Stats.PeriodFrames } |
        Where-Object { $_ -gt 0 })
    if ($periodValues.Count -gt 0) {
        $periodFrames = ($periodValues | Measure-Object -Maximum).Maximum
    }
    $periodMs = if ($last.Frequency -gt 0) {
        $periodFrames * 1000.0 / $last.Frequency
    }
    else {
        0
    }
    if ($LatencyMs -lt 50) {
        Write-Output ("low latency: requested {0} ms, negotiated {1} frames ({2:0.0} ms)" -f `
            $LatencyMs, $periodFrames, $periodMs)
    }
    $latencyOk = $true
    if ($RequireLowLatency -and ($periodFrames -eq 0 -or $periodMs -gt ($LatencyMs + 1))) {
        $latencyOk = $false
    }

    $stallUnderruns = $null
    $stallOk = $true
    if ($StallSeconds -gt 0) {
        Write-Output "forced stall: suspending the core for $StallSeconds s"
        $before = (Read-Stats $reader $writer).Underruns
        [SoakProcess]::NtSuspendProcess($process.Handle) | Out-Null
        Start-Sleep -Seconds $StallSeconds
        [SoakProcess]::NtResumeProcess($process.Handle) | Out-Null
        Start-Sleep -Seconds 5
        $after = (Read-Stats $reader $writer).Underruns
        $stallUnderruns = $after - $before
        $stallOk = $stallUnderruns -gt 0
        Write-Output ("forced stall: underruns {0} -> {1} (+{2})" -f $before, $after, $stallUnderruns)
    }

    $active = @($modes | Where-Object { $_ -eq 1 -or $_ -eq 2 }).Count -gt 0
    $clean = $active -and ($underruns -eq 0)
    if ($clean) {
        Write-Output 'WASAPI SOAK OK: active voice, zero underruns.'
    }
    else {
        Write-Output ("WASAPI SOAK FAIL: active={0}, underruns={1}" -f $active, $underruns)
        Get-Content $stderr -ErrorAction SilentlyContinue | Select-Object -Last 15 | Write-Output
    }

    if ($StallSeconds -gt 0 -and -not $stallOk) {
        Write-Output 'WASAPI STALL CHECK FAILED: the underrun counter did not move.'
    }

    if (-not $latencyOk) {
        Write-Output 'WASAPI LOW-LATENCY CHECK FAILED: the endpoint did not negotiate the requested period.'
    }

    if (-not $clean) { exit 1 }
    if ($StallSeconds -gt 0 -and -not $stallOk) { exit 1 }
    if (-not $latencyOk) { exit 1 }
    exit 0
}
finally {
    if ($client) { $client.Dispose() }
    if (-not $process.HasExited) {
        try { $process.Kill($true) } catch { }
        $null = $process.WaitForExit(5000)
    }
}
