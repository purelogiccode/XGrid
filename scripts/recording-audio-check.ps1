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
#   pwsh -File scripts/recording-audio-check.ps1 -Encoder nvenc -RequireHardware -CompareSoftware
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
    [ValidateSet('auto', 'hardware', 'software', 'x264', 'nvenc', 'amf', 'qsv', 'videotoolbox', 'av1')]
    [string]$Encoder = 'auto',
    [switch]$RequireHardware,
    [switch]$CompareSoftware,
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
Remove-Item (Join-Path $dir 'audio-check.mp4'), (Join-Path $dir 'audio-check.avi'), `
    (Join-Path $dir 'audio-check-software.mp4'), (Join-Path $dir 'audio-check-software.avi') `
    -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $dir '*.audio.tmp') -Force -ErrorAction SilentlyContinue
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

function Decode-Text([string]$payload) {
    if ([string]::IsNullOrEmpty($payload)) { return '' }
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($payload))
}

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

$hardwareEncoders = @(
    'h264_nvenc', 'av1_nvenc',
    'h264_amf', 'av1_amf',
    'h264_qsv', 'av1_qsv',
    'h264_videotoolbox'
)

function Get-ExpectedVideoCodec([string]$encoderName, [string]$extensionName) {
    if ($extensionName -eq 'avi') { return 'mjpeg' }
    if ($encoderName -like 'av1_*') { return 'av1' }
    return 'h264'
}

function Test-EncoderSelection([string]$selected, [string]$requested,
                              [string]$extensionName) {
    if ([string]::IsNullOrWhiteSpace($selected) -or $selected -eq 'none') {
        throw 'the core did not report an active encoder'
    }
    if ($RequireHardware -and ($hardwareEncoders -notcontains $selected)) {
        throw "hardware encoder required, but the core selected $selected"
    }
    if ($requested -in @('nvenc', 'amf', 'qsv', 'videotoolbox')) {
        $expected = "h264_$requested"
        if ($selected -notin @($expected, 'x264', 'mjpeg')) {
            throw "encoder $requested resolved to unexpected backend $selected"
        }
        if ($RequireHardware -and $selected -ne $expected) {
            throw "encoder $requested was not available (selected $selected)"
        }
    }
    if ($requested -eq 'av1' -and $RequireHardware -and
        ($selected -notlike 'av1_*')) {
        throw "hardware AV1 encoder required, but the core selected $selected"
    }
}

function Get-RecordingInfo([string]$path, [string]$label,
                          [switch]$AllowVideoOnly) {
    if (-not (Test-Path $path)) {
        throw "$label recording is missing: $path"
    }
    $streams = ffprobe -v error -show_entries stream=index,codec_type,codec_name,width,height,sample_rate,channels,start_time,duration -of json $path | ConvertFrom-Json
    $format = ffprobe -v error -show_entries format=duration -of json $path | ConvertFrom-Json
    $video = @($streams.streams | Where-Object codec_type -eq 'video')
    $audio = @($streams.streams | Where-Object codec_type -eq 'audio')
    if ($video.Count -ne 1) { throw "${label}: expected one video stream, found $($video.Count)" }
    $hasAudio = $audio.Count -eq 1
    if (-not $hasAudio -and
        ($audio.Count -gt 0 -or -not $AllowVideoOnly)) {
        throw "${label}: expected one audio stream, found $($audio.Count)"
    }

    $videoDuration = [double]$video[0].duration
    $audioDuration = $null
    if ($hasAudio) {
        if ($audio[0].codec_name -ne 'pcm_s16le') {
            throw "${label}: unexpected audio codec $($audio[0].codec_name)"
        }
        if ([int]$audio[0].sample_rate -ne 48000) {
            throw "${label}: unexpected sample rate $($audio[0].sample_rate)"
        }
        if ([int]$audio[0].channels -ne 2) {
            throw "${label}: unexpected channel count $($audio[0].channels)"
        }

        # AVI PCM streams report no per-stream duration; the container
        # duration covers the interleaved audio and video chunks.
        $audioDurationText = [string]$audio[0].duration
        $audioDuration = if ([string]::IsNullOrEmpty($audioDurationText) -or
            $audioDurationText -eq 'N/A') {
            [double]$format.format.duration
        } else {
            [double]$audioDurationText
        }
        if ([Math]::Abs($videoDuration - $audioDuration) -gt 0.2) {
            throw "${label}: A/V duration mismatch: video=$videoDuration audio=$audioDuration"
        }
    }

    $first = @{}
    $last = @{}
    $packetText = ffprobe -v error -show_entries packet=stream_index,pts_time,dts_time,duration_time -of csv=p=0 $path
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
    $videoStart = if ($first.ContainsKey($videoIndex)) {
        $first[$videoIndex]
    } else {
        ToSeconds $video[0].start_time
    }
    $videoEnd = if ($last.ContainsKey($videoIndex)) {
        $last[$videoIndex]
    } else {
        $start = ToSeconds $video[0].start_time
        if ($null -ne $start) { $start + $videoDuration } else { $null }
    }
    if ($null -eq $videoStart -or $null -eq $videoEnd) {
        throw "${label}: could not read video packet timestamps"
    }

    $startOffsetMs = 0
    $endDriftMs = 0
    if ($hasAudio) {
        $audioIndex = [int]$audio[0].index
        $audioStart = if ($first.ContainsKey($audioIndex)) {
            $first[$audioIndex]
        } else {
            ToSeconds $audio[0].start_time
        }
        $audioEnd = if ($last.ContainsKey($audioIndex)) {
            $last[$audioIndex]
        } else {
            $start = ToSeconds $audio[0].start_time
            if ($null -ne $start) { $start + $audioDuration } else { $null }
        }
        if ($null -eq $audioStart -or $null -eq $audioEnd) {
            throw "${label}: could not read audio packet timestamps"
        }

        $startOffsetMs = [Math]::Abs($audioStart - $videoStart) * 1000
        $endDriftMs = [Math]::Abs($audioEnd - $videoEnd) * 1000
        if ($startOffsetMs -gt $MaxStartOffsetMs) {
            throw ("{0}: A/V start offset {1:F1} ms exceeds {2} ms: video={3} audio={4}" -f
                $label, $startOffsetMs, $MaxStartOffsetMs, $videoStart, $audioStart)
        }
        if ($endDriftMs -gt $MaxEndDriftMs) {
            throw ("{0}: A/V end drift {1:F1} ms exceeds {2} ms: video={3} audio={4}" -f
                $label, $endDriftMs, $MaxEndDriftMs, $videoEnd, $audioEnd)
        }
    }

    $frameText = ffprobe -v error -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of default=noprint_wrappers=1:nokey=1 $path
    $videoFrames = 0
    if (-not [int]::TryParse(([string]$frameText).Trim(), [ref]$videoFrames)) {
        $frameText = ffprobe -v error -select_streams v:0 -show_entries stream=nb_frames -of default=noprint_wrappers=1:nokey=1 $path
        if (-not [int]::TryParse(([string]$frameText).Trim(), [ref]$videoFrames)) {
            $videoFrames = 0
        }
    }
    if ($videoFrames -le 0) {
        throw "${label}: no decoded video frames were counted"
    }

    $decodeErrors = & ffmpeg -v error -i $path -f null - 2>&1
    if ($LASTEXITCODE -ne 0 -or $decodeErrors) {
        throw "${label}: ffmpeg decode failed: $decodeErrors"
    }

    return [pscustomobject]@{
        VideoCodec = [string]$video[0].codec_name
        Width = [int]$video[0].width
        Height = [int]$video[0].height
        VideoDuration = $videoDuration
        HasAudio = $hasAudio
        AudioDuration = $audioDuration
        VideoFrames = $videoFrames
        StartOffsetMs = $startOffsetMs
        EndDriftMs = $endDriftMs
    }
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
$activeEncoder = $null
$softwareOutput = $null
$softwareEncoder = $null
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
        (Decode-Text $extensionResult.Payload).Trim()
    }
    $output = Join-Path $dir "audio-check.$extension"

    Start-Sleep -Seconds 8
    $recordStart = Send "RECORD START $(Encode $output) 30 80 $Encoder"
    if (-not $recordStart.Ok) { throw "recording start failed: $($recordStart.Payload)" }
    $activeEncoder = 'none'
    $encoderDeadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $encoderDeadline) {
        $encoderReply = Send 'RECORD ENCODER'
        if (-not $encoderReply.Ok) {
            throw "RECORD ENCODER failed: $($encoderReply.Payload)"
        }
        $activeEncoder = (Decode-Text $encoderReply.Payload).Trim()
        if (-not [string]::IsNullOrEmpty($activeEncoder) -and
            $activeEncoder -ne 'none') {
            break
        }
        Start-Sleep -Milliseconds 25
    }
    Test-EncoderSelection $activeEncoder $Encoder $extension
    Write-Host "Active encoder: $activeEncoder (requested $Encoder)"
    Start-Sleep -Seconds $Seconds
    if (-not (Send 'RECORD STOP').Ok) { throw 'RECORD STOP failed' }
    Start-Sleep -Milliseconds 100

    if ($CompareSoftware) {
        $softwareOutput = Join-Path $dir "audio-check-software.$extension"
        $softwareStart = Send "RECORD START $(Encode $softwareOutput) 30 80 software"
        if (-not $softwareStart.Ok) {
            throw "software recording start failed: $($softwareStart.Payload)"
        }
        $softwareEncoder = 'none'
        $softwareDeadline = (Get-Date).AddSeconds(3)
        while ((Get-Date) -lt $softwareDeadline) {
            $softwareEncoderReply = Send 'RECORD ENCODER'
            if (-not $softwareEncoderReply.Ok) {
                throw "software RECORD ENCODER failed: $($softwareEncoderReply.Payload)"
            }
            $softwareEncoder = (Decode-Text $softwareEncoderReply.Payload).Trim()
            if (-not [string]::IsNullOrEmpty($softwareEncoder) -and
                $softwareEncoder -ne 'none') {
                break
            }
            Start-Sleep -Milliseconds 25
        }
        if ($softwareEncoder -notin @('x264', 'mjpeg')) {
            throw "software recording selected unexpected backend $softwareEncoder"
        }
        Start-Sleep -Seconds $Seconds
        if (-not (Send 'RECORD STOP').Ok) { throw 'software RECORD STOP failed' }
        Start-Sleep -Seconds 2
    }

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

$primary = Get-RecordingInfo -Path $output -Label 'primary'
$expectedCodec = Get-ExpectedVideoCodec $activeEncoder $extension
if ($primary.VideoCodec -ne $expectedCodec) {
    throw "primary encoder $activeEncoder produced $($primary.VideoCodec), expected $expectedCodec"
}
Test-EncoderSelection $activeEncoder $Encoder $extension

$parityText = ''
if ($CompareSoftware) {
    # The guest can stop producing APU frames before the second recording
    # starts; the core then writes a valid video-only file. Video parity is
    # still checked, and audio is validated whenever this recording has it.
    $software = Get-RecordingInfo -Path $softwareOutput -Label 'software' -AllowVideoOnly
    $softwareExpected = Get-ExpectedVideoCodec $softwareEncoder $extension
    if ($software.VideoCodec -ne $softwareExpected) {
        throw "software encoder produced $($software.VideoCodec), expected $softwareExpected"
    }
    if ($primary.Width -ne $software.Width -or
        $primary.Height -ne $software.Height) {
        throw ("hardware/software dimension mismatch: {0}x{1} vs {2}x{3}" -f
            $primary.Width, $primary.Height,
            $software.Width, $software.Height)
    }
    $maxFrames = [Math]::Max($primary.VideoFrames, $software.VideoFrames)
    $frameTolerance = [Math]::Max(3, [Math]::Ceiling($maxFrames * 0.15))
    if ([Math]::Abs($primary.VideoFrames - $software.VideoFrames) -gt $frameTolerance) {
        throw ("hardware/software frame count mismatch: {0} vs {1}" -f
            $primary.VideoFrames, $software.VideoFrames)
    }
    if ([Math]::Abs($primary.VideoDuration - $software.VideoDuration) -gt 0.5) {
        throw ("hardware/software duration mismatch: {0:F3} s vs {1:F3} s" -f
            $primary.VideoDuration, $software.VideoDuration)
    }
    $softwareAudio = if ($software.HasAudio) { 'present' } else { 'absent' }
    $parityText = " parity=ok softwareEncoder=$softwareEncoder softwareCodec=$($software.VideoCodec) softwareFrames=$($software.VideoFrames) softwareDuration=$([Math]::Round($software.VideoDuration, 3)) softwareAudio=$softwareAudio"
}

$totalFramesText = if ($CompareSoftware) { " primaryFrames=$($primary.VideoFrames)" } else { '' }
"RECORDING AUDIO OK: $([IO.Path]::GetFileName($output)) encoder=$activeEncoder codec=$($primary.VideoCodec) video=$([Math]::Round($primary.VideoDuration, 3)) s audio=$([Math]::Round($primary.AudioDuration, 3)) s frames=$($primary.VideoFrames)$totalFramesText audioCodec=pcm_s16le rate=48000 channels=2 startOffset=$([Math]::Round($primary.StartOffsetMs, 1)) ms endDrift=$([Math]::Round($primary.EndDriftMs, 1)) ms screenshot=$screenshotBytes bytes$parityText"
