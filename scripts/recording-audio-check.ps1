# Recording audio acceptance check over the separate-process control channel.
#
# Starts XGridCore.exe, records a short video through the control channel, and
# verifies that the file has a 48 kHz stereo PCM audio track aligned with the
# video. Works for the x264 MP4 build and the MJPEG AVI fallback.
# Needs the built core, development firmware, a bootable disc and ffprobe.
#
# Usage:
#   pwsh -File scripts/recording-audio-check.ps1 -Disc 'D:\Games\Halo.iso'
#   pwsh -File scripts/recording-audio-check.ps1 -Disc 'D:\Games\Halo.iso' -Renderer VULKAN
#   pwsh -File scripts/recording-audio-check.ps1 -Renderer VULKAN -PresentMode vrr
#   pwsh -File scripts/recording-audio-check.ps1 -Renderer VULKAN -HdrMode scrg
#   pwsh -File scripts/recording-audio-check.ps1 -Renderer VULKAN -DiagnosticsOverlay
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Firmware = 'data/xemu',
    [ValidateSet('NULL', 'OPENGL', 'VULKAN')]
    [string]$Renderer = 'OPENGL',
    [ValidateSet('auto', 'vsync', 'mailbox', 'immediate', 'vrr')]
    [string]$PresentMode = 'auto',
    [ValidateSet('off', 'hdr10', 'scrg')]
    [string]$HdrMode = 'off',
    [int]$PaperWhiteNits = 200,
    [int]$PeakWhiteNits = 1000,
    [switch]$DiagnosticsOverlay,
    [int]$Seconds = 5,
    [int]$MaxStartOffsetMs = 50,
    [int]$MaxEndDriftMs = 200
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$core = Join-Path $root 'core/dist/XGridCore.exe'
$fw = if ([System.IO.Path]::IsPathRooted($Firmware)) { $Firmware } else { Join-Path $root $Firmware }
$discPath = if ([System.IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
$dir = Join-Path $root 'wt-data/recording-audio'
New-Item -ItemType Directory -Force $dir | Out-Null
$portFile = Join-Path $dir 'control.port'
$token = [Guid]::NewGuid().ToString('N')
$configPath = Join-Path $dir 'xemu.toml'
Remove-Item (Join-Path $dir 'audio-check.mp4'), (Join-Path $dir 'audio-check.avi') `
    -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $dir 'xemu-*.png') -Force -ErrorAction SilentlyContinue

foreach ($required in @(
        $core,
        (Join-Path $fw 'mcpx_1.0.bin'),
        (Join-Path $fw 'Complex_4627.bin'),
        (Join-Path $fw 'eeprom.bin'),
        (Join-Path $fw 'xbox_hdd.qcow2'),
        $discPath)) {
    if (-not (Test-Path $required)) { throw "missing $required" }
}
if (-not (Get-Command ffprobe -ErrorAction SilentlyContinue)) {
    throw 'ffprobe is required for the recording audio check'
}

$hdd = Join-Path $dir 'hdd.qcow2'
Remove-Item $hdd -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $fw 'xbox_hdd.qcow2') $hdd -Force

$config = @"
[general]
show_welcome = false
screenshot_dir = '$dir'

[general.updates]
check = false

[display]
renderer = '$Renderer'

[display.window]
startup_size = 'last_used'
last_width = 960
last_height = 540
vsync = false

[display.ui]
show_menubar = false
show_notifications = false
fit = 'scale'
aspect_ratio = 'native'

[input.bindings]
port1 = 'keyboard'

[audio]
use_dsp = true

[sys]
mem_limit = '64'
avpack = 'hdtv'

[sys.files]
bootrom_path = '$fw\mcpx_1.0.bin'
flashrom_path = '$fw\Complex_4627.bin'
eeprom_path = '$fw\eeprom.bin'
hdd_path = '$hdd'
dvd_path = '$discPath'
"@
Set-Content $configPath $config -NoNewline

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
Remove-Item $portFile -Force -ErrorAction SilentlyContinue
$coreArgs = @('-config_path', $configPath)
if ($PresentMode -ne 'auto') {
    $coreArgs += @('-xgrid-config', "present.mode=$PresentMode")
}
if ($HdrMode -ne 'off' -and $Renderer -eq 'VULKAN') {
    $hdrCode = if ($HdrMode -eq 'scrg') { 2 } else { 1 }
    $coreArgs += @(
        '-xgrid-config', "present.hdr-mode=$hdrCode",
        '-xgrid-config', "present.paper-white=$PaperWhiteNits",
        '-xgrid-config', "present.peak-white=$PeakWhiteNits")
}
if ($DiagnosticsOverlay) {
    $coreArgs += @('-xgrid-config', 'present.diagnostic-overlay=1')
}
$coreOut = Join-Path $dir 'core-out.txt'
$coreErr = Join-Path $dir 'core-err.txt'
Remove-Item $coreOut, $coreErr -Force -ErrorAction SilentlyContinue
# Keep the core window visible. A minimized window reports a zero surface extent
# and cannot exercise the Vulkan swapchain mode or HDR selection assertions.
$process = Start-Process -FilePath $core -ArgumentList $coreArgs `
    -PassThru `
    -RedirectStandardOutput $coreOut -RedirectStandardError $coreErr
$client = $null
$reader = $null
$writer = $null
$output = $null
try {
    $deadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Path $portFile) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 250
    }
    if (-not (Test-Path $portFile)) { throw 'the core did not write the control port' }

    $port = [int](Get-Content $portFile -Raw).Trim()
    $client = [Net.Sockets.TcpClient]::new()
    $client.Connect('127.0.0.1', $port)
    $stream = $client.GetStream()
    $utf8 = [Text.UTF8Encoding]::new($false)
    $reader = [IO.StreamReader]::new($stream, $utf8)
    $writer = [IO.StreamWriter]::new($stream, $utf8)
    $writer.NewLine = "`n"
    $writer.AutoFlush = $true
    $writer.WriteLine("HELLO $token")
    if ($reader.ReadLine() -ne 'OK') { throw 'control authentication failed' }

    function Send([string]$line) {
        $writer.WriteLine($line)
        $reply = $reader.ReadLine()
        if ($null -eq $reply) { throw "no reply for $line" }
        if ($reply -eq 'OK') { return @{ Ok = $true; Payload = '' } }
        if ($reply.StartsWith('OK ')) { return @{ Ok = $true; Payload = $reply.Substring(3) } }
        if ($reply.StartsWith('ERR ')) { return @{ Ok = $false; Payload = $reply.Substring(4) } }
        throw "unexpected reply for ${line}: $reply"
    }

    $extensionResult = Send 'RECORD EXTENSION'
    if (-not $extensionResult.Ok) { throw 'RECORD EXTENSION failed' }
    $extension = if ([string]::IsNullOrEmpty($extensionResult.Payload)) {
        'mp4'
    } else {
        $extensionResult.Payload
    }
    $output = Join-Path $dir "audio-check.$extension"

    Start-Sleep -Seconds 8
    $recordStart = Send "RECORD START $(Encode $output) 30 80"
    if (-not $recordStart.Ok) { throw "recording start failed: $($recordStart.Payload)" }
    Start-Sleep -Seconds $Seconds
    if (-not (Send 'RECORD STOP').Ok) { throw 'RECORD STOP failed' }
    Start-Sleep -Seconds 2

    # Exercise the same capture path with a still image. The GL PBO ring and the
    # Vulkan readback ring both feed this command.
    $shotBefore = (Get-Date).AddSeconds(-1)
    if (-not (Send 'SCREENSHOT').Ok) { throw 'SCREENSHOT failed' }
    $shot = $null
    $shotDeadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $shotDeadline) {
        $candidate = Get-ChildItem $dir -Filter 'xemu-*.png' -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTime -ge $shotBefore } |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if ($candidate) {
            # The core creates the file before writing the PNG; give it a
            # moment to finish, then read the final size.
            Start-Sleep -Milliseconds 300
            $shot = Get-Item $candidate.FullName -ErrorAction SilentlyContinue
            if ($shot -and $shot.Length -gt 4096) { break }
        }
        Start-Sleep -Milliseconds 200
    }
    if (-not $shot) { throw 'the core did not write a screenshot' }
    if ($shot.Length -le 4096) {
        throw "the screenshot is suspiciously small ($($shot.Length) bytes)"
    }
    $screenshotBytes = $shot.Length
    Remove-Item $shot.FullName -Force -ErrorAction SilentlyContinue

    if ($PresentMode -ne 'auto' -and $Renderer -eq 'VULKAN') {
        $presentLog = Get-Content $coreErr -Raw -ErrorAction SilentlyContinue
        if ($presentLog -notmatch "requested=$PresentMode") {
            throw "the core did not select the $PresentMode present mode"
        }
    }

    if ($HdrMode -ne 'off' -and $Renderer -eq 'VULKAN') {
        $hdrLog = Get-Content $coreErr -Raw -ErrorAction SilentlyContinue
        $hdrCode = if ($HdrMode -eq 'scrg') { 2 } else { 1 }
        if ($hdrLog -match "hdr=$hdrCode") {
            Write-Host "$HdrMode swapchain active."
        } elseif ($hdrLog -match 'HDR is not enabled|HDR surface format unavailable|HDR10 surface format unavailable') {
            Write-Host 'The core fell back to SDR.'
        } else {
            throw 'the core did not report an HDR decision'
        }
    }
}
finally {
    try { if ($null -ne $writer) { $writer.WriteLine('STOP'); $writer.Dispose() } } catch { }
    try { if ($null -ne $reader) { $reader.Dispose() } } catch { }
    try { if ($null -ne $client) { $client.Dispose() } } catch { }
    if ($null -ne $process -and -not $process.HasExited) {
        if (-not $process.WaitForExit(15000)) { $process.Kill($true) }
    }
    Remove-Item Env:\XGRID_CONTROL_FILE -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_CONTROL_TOKEN -ErrorAction SilentlyContinue
}

if ($null -eq $output -or -not (Test-Path $output)) {
    throw 'the core did not write the recording'
}

$streams = ffprobe -v error -show_entries stream=index,codec_type,codec_name,sample_rate,channels,start_time,duration -of json $output | ConvertFrom-Json
$format = ffprobe -v error -show_entries format=duration -of json $output | ConvertFrom-Json
$video = @($streams.streams | Where-Object codec_type -eq 'video')
$audio = @($streams.streams | Where-Object codec_type -eq 'audio')
if ($video.Count -ne 1) { throw "expected one video stream, found $($video.Count)" }
if ($audio.Count -ne 1) { throw "expected one audio stream, found $($audio.Count)" }
if ($audio[0].codec_name -ne 'pcm_s16le') { throw "unexpected audio codec $($audio[0].codec_name)" }
if ([int]$audio[0].sample_rate -ne 48000) { throw "unexpected sample rate $($audio[0].sample_rate)" }
if ([int]$audio[0].channels -ne 2) { throw "unexpected channel count $($audio[0].channels)" }

$videoDuration = [double]$video[0].duration
# AVI PCM streams report no per-stream duration; the container duration covers
# the interleaved audio and video chunks.
$audioDurationText = [string]$audio[0].duration
$audioDuration = if ([string]::IsNullOrEmpty($audioDurationText) -or
    $audioDurationText -eq 'N/A') {
    [double]$format.format.duration
} else {
    [double]$audioDurationText
}
if ([Math]::Abs($videoDuration - $audioDuration) -gt 0.2) {
    throw "A/V duration mismatch: video=$videoDuration audio=$audioDuration"
}

# Packet timestamps catch a stream that starts late or drifts by the end even
# when both streams report the same duration. AVI PCM packets may omit the
# duration; fall back to the stream-level start time when packet timing is not
# available.
function ToSeconds([object]$value) {
    if ($null -eq $value) { return $null }
    $text = [string]$value
    if ([string]::IsNullOrWhiteSpace($text) -or $text -eq 'N/A') {
        return $null
    }
    $parsed = 0.0
    if ([double]::TryParse(
            $text,
            [Globalization.NumberStyles]::Float,
            [Globalization.CultureInfo]::InvariantCulture,
            [ref]$parsed)) {
        return $parsed
    }
    return $null
}

$first = @{}
$last = @{}
$packetText = ffprobe -v error -show_entries packet=stream_index,pts_time,dts_time,duration_time -of csv=p=0 $output
foreach ($line in $packetText) {
    $parts = $line -split ','
    if ($parts.Count -lt 2) { continue }
    $index = 0
    if (-not [int]::TryParse($parts[0], [ref]$index)) { continue }
    $pts = ToSeconds $parts[1]
    $dts = if ($parts.Count -gt 2) { ToSeconds $parts[2] } else { $null }
    $duration = if ($parts.Count -gt 3) { ToSeconds $parts[3] } else { $null }
    $timestamp = if ($null -ne $pts) { $pts } elseif ($null -ne $dts) { $dts } else { $null }
    if ($null -eq $timestamp) { continue }
    $end = $timestamp + $(if ($null -ne $duration) { $duration } else { 0 })
    if (-not $first.ContainsKey($index) -or $timestamp -lt $first[$index]) {
        $first[$index] = $timestamp
    }
    if (-not $last.ContainsKey($index) -or $end -gt $last[$index]) {
        $last[$index] = $end
    }
}

$videoIndex = [int]$video[0].index
$audioIndex = [int]$audio[0].index
$videoStart = if ($first.ContainsKey($videoIndex)) {
    $first[$videoIndex]
} else {
    ToSeconds $video[0].start_time
}
$audioStart = if ($first.ContainsKey($audioIndex)) {
    $first[$audioIndex]
} else {
    ToSeconds $audio[0].start_time
}
$videoEnd = if ($last.ContainsKey($videoIndex)) {
    $last[$videoIndex]
} else {
    $start = ToSeconds $video[0].start_time
    if ($null -ne $start) { $start + $videoDuration } else { $null }
}
$audioEnd = if ($last.ContainsKey($audioIndex)) {
    $last[$audioIndex]
} else {
    $start = ToSeconds $audio[0].start_time
    if ($null -ne $start) { $start + $audioDuration } else { $null }
}
if ($null -eq $videoStart -or $null -eq $audioStart -or
    $null -eq $videoEnd -or $null -eq $audioEnd) {
    throw 'could not read A/V packet timestamps'
}

$startOffsetMs = [Math]::Abs($audioStart - $videoStart) * 1000
$endDriftMs = [Math]::Abs($audioEnd - $videoEnd) * 1000
if ($startOffsetMs -gt $MaxStartOffsetMs) {
    throw ("A/V start offset {0:F1} ms exceeds {1} ms: video={2} audio={3}" -f
        $startOffsetMs, $MaxStartOffsetMs, $videoStart, $audioStart)
}
if ($endDriftMs -gt $MaxEndDriftMs) {
    throw ("A/V end drift {0:F1} ms exceeds {1} ms: video={2} audio={3}" -f
        $endDriftMs, $MaxEndDriftMs, $videoEnd, $audioEnd)
}

"RECORDING AUDIO OK: $([IO.Path]::GetFileName($output)) video=$videoDuration s audio=$audioDuration s codec=$($audio[0].codec_name) rate=$($audio[0].sample_rate) channels=$($audio[0].channels) startOffset=$([Math]::Round($startOffsetMs, 1)) ms endDrift=$([Math]::Round($endDriftMs, 1)) ms screenshot=$screenshotBytes bytes"
