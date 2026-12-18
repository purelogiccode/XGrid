# Separate-process control channel acceptance check.
#
# Starts XGridCore.exe with a token-authenticated loopback control channel and
# verifies the operations the shell performs in separate-process mode: pause and
# frame step, snapshots, disc change, playback, presentation, recording, instant
# replay, input recording, guest memory, media probe, XMU status, CONFIG, the
# diagnostics snapshot and the HTTP transport. The core captures its own picture and input stream; this
# script only sends paths, options and memory ranges.
#
# It uses a private HDD copy. Pass -Relaunch to stop the core and verify a
# second session with the same configuration and token.
#
# Needs the built core, development firmware and a bootable disc.
#
# Usage:
#   pwsh -File scripts/remote-control-check.ps1 -Disc 'D:\Games\Halo.iso'
#   pwsh -File scripts/remote-control-check.ps1 -Disc 'D:\Games\Halo.iso' -Relaunch
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Firmware = 'data/xemu',
    [int]$BootSeconds = 10,
    [switch]$Relaunch
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$core = Join-Path $root 'core/dist/XGridCore.exe'
$fw = if ([System.IO.Path]::IsPathRooted($Firmware)) { $Firmware } else { Join-Path $root $Firmware }
$discPath = if ([System.IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
$work = Join-Path $root 'wt-data/remote-control'
New-Item -ItemType Directory -Force $work | Out-Null
$portFile = Join-Path $work 'control.port'
$token = [Guid]::NewGuid().ToString('N')
$configPath = Join-Path $work 'xemu.toml'

foreach ($required in @(
        $core,
        (Join-Path $fw 'mcpx_1.0.bin'),
        (Join-Path $fw 'Complex_4627.bin'),
        (Join-Path $fw 'eeprom.bin'),
        (Join-Path $fw 'xbox_hdd.qcow2'),
        $discPath)) {
    if (-not (Test-Path $required)) { throw "missing $required" }
}

# Use a private HDD copy: snapshots and guest writes must not touch the
# development image.
$hdd = Join-Path $work 'hdd.qcow2'
Remove-Item $hdd -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $fw 'xbox_hdd.qcow2') $hdd -Force

@"
[general]
show_welcome = false
screenshot_dir = '$work'

[display.window]
startup_size = 'last_used'
last_width = 640
last_height = 480
vsync = false

[display.ui]
show_menubar = false
show_notifications = false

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
"@ | Set-Content -Path $configPath -NoNewline

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
Remove-Item $portFile -Force -ErrorAction SilentlyContinue
$process = Start-Process -FilePath $core -ArgumentList @('-config_path', $configPath) -PassThru -WindowStyle Minimized
$client = $null
$reader = $null
$writer = $null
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

    function Wait-Snapshot([int]$timeoutSeconds = 30) {
        $status = Wait-SnapshotSettled $timeoutSeconds
        if ($status -eq 3) {
            $errorText = Send 'SNAPSHOT ERROR'
            throw "snapshot failed: $($errorText.Payload)"
        }
        if ($status -ne 2) {
            throw "snapshot did not complete (status $status)"
        }
    }

    function Wait-SnapshotSettled([int]$timeoutSeconds = 30) {
        $deadline = (Get-Date).AddSeconds($timeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $status = Send 'SNAPSHOT STATUS'
            if (-not $status.Ok) { throw "SNAPSHOT STATUS failed: $($status.Payload)" }
            if ($status.Payload -ne '1') { return [int]$status.Payload }
            Start-Sleep -Milliseconds 100
        }
        throw 'snapshot did not settle in time'
    }

    Start-Sleep -Seconds $BootSeconds

    if (-not (Send 'PING').Ok) { throw 'PING failed' }

    $diagnostics = Send 'DIAGNOSTICS'
    if (-not $diagnostics.Ok) { throw 'DIAGNOSTICS failed' }
    $diagnosticsJson = [Text.Encoding]::UTF8.GetString(
        [Convert]::FromBase64String($diagnostics.Payload))
    foreach ($field in @('"coreVersion"', '"coreCommit"', '"os"', '"renderer"', '"events"')) {
        if (-not $diagnosticsJson.Contains($field)) {
            throw "DIAGNOSTICS returned no $field"
        }
    }

    if (-not (Send 'PAUSE 1').Ok) { throw 'PAUSE 1 failed' }
    # The pause bottom half runs on the QEMU main loop, which can be busy for a
    # moment while a fresh HDD image is opened and the BIOS boots.
    $stepDeadline = (Get-Date).AddSeconds(10)
    do {
        $step = Send 'STEP'
        if ($step.Ok) { break }
        if ($step.Payload -ne '-2') { throw "STEP failed: $($step.Payload)" }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $stepDeadline)
    if (-not $step.Ok) { throw 'STEP did not become available after PAUSE' }
    if (-not (Send 'PAUSE 0').Ok) { throw 'PAUSE 0 failed' }

    $snapshotName = 'remote-check'
    $snapshotEncoded = Encode $snapshotName
    $null = Send "SNAPSHOT DELETE $snapshotEncoded"
    $null = Wait-SnapshotSettled
    if (-not (Send "SNAPSHOT SAVE $snapshotEncoded").Ok) {
        throw 'SNAPSHOT SAVE failed'
    }
    Wait-Snapshot
    if (-not (Send 'SNAPSHOT REFRESH').Ok) { throw 'SNAPSHOT REFRESH failed' }
    Wait-Snapshot
    $snapshotCount = Send 'SNAPSHOT COUNT'
    if (-not $snapshotCount.Ok -or [int]$snapshotCount.Payload -lt 1) {
        throw "SNAPSHOT COUNT was $($snapshotCount.Payload)"
    }
    $snapshotNames = Send 'SNAPSHOT NAME 0'
    if (-not $snapshotNames.Ok -or [string]::IsNullOrEmpty($snapshotNames.Payload)) {
        throw 'SNAPSHOT NAME returned no name'
    }
    if (-not (Send "SNAPSHOT LOAD $snapshotEncoded").Ok) {
        throw 'SNAPSHOT LOAD failed'
    }
    Wait-Snapshot
    if (-not (Send "SNAPSHOT DELETE $snapshotEncoded").Ok) {
        throw 'SNAPSHOT DELETE failed'
    }

    if (-not (Send 'DISC EJECT').Ok) { throw 'DISC EJECT failed' }
    Start-Sleep -Seconds 2
    if (-not (Send 'DISC STATUS').Ok) { throw 'DISC STATUS failed after eject' }
    if (-not (Send "DISC LOAD $(Encode $discPath)").Ok) {
        throw 'DISC LOAD failed'
    }
    Start-Sleep -Seconds 2
    if (-not (Send 'DISC STATUS').Ok) { throw 'DISC STATUS failed after load' }

    if (-not (Send 'XMU STATUS').Ok) { throw 'XMU STATUS failed' }
    if (-not (Send 'XMU ERROR').Ok) { throw 'XMU ERROR failed' }
    $attached = Send 'XMU ATTACHED 0:0'
    if (-not $attached.Ok) { throw 'XMU ATTACHED failed' }

    if (-not (Send 'WINDOW FULLSCREEN 0').Ok) { throw 'WINDOW FULLSCREEN failed' }
    if (-not (Send 'AUDIO').Ok) { throw 'AUDIO failed' }
    if (-not (Send 'CONFIG SET present.fps-limit=60').Ok) {
        throw 'CONFIG SET failed'
    }
    if (-not (Send 'CONFIG SET present.overlay-detail=2').Ok) {
        throw 'CONFIG SET overlay detail failed'
    }
    if (-not (Send 'CONFIG RESET present.overlay-detail').Ok) {
        throw 'CONFIG RESET overlay detail failed'
    }
    if (-not (Send 'CONFIG RESET present.fps-limit').Ok) {
        throw 'CONFIG RESET failed'
    }
    if (-not (Send 'STATS_SUBSCRIBE 50').Ok) { throw 'STATS_SUBSCRIBE 50 failed' }
    if (-not (Send 'STATS_SUBSCRIBE 0').Ok) { throw 'STATS_SUBSCRIBE 0 failed' }

    $extension = Send 'RECORD EXTENSION'
    if (-not $extension.Ok) { throw 'RECORD EXTENSION failed' }
    $recordPath = Join-Path $work 'remote-record.mp4'
    Remove-Item $recordPath -Force -ErrorAction SilentlyContinue
    if (-not (Send "RECORD START $(Encode $recordPath) 30 80").Ok) {
        throw 'RECORD START failed'
    }
    Start-Sleep -Seconds 3
    $status = Send 'RECORD STATUS'
    if (-not $status.Ok -or $status.Payload -ne '1') { throw "RECORD STATUS was $($status.Payload)" }
    if (-not (Send 'RECORD STOP').Ok) { throw 'RECORD STOP failed' }
    Start-Sleep -Seconds 2
    if (-not (Test-Path $recordPath)) { throw 'the core did not write the recording' }

    $replay = Send 'REPLAY START 10 30 80'
    if (-not $replay.Ok) { throw "REPLAY START failed: $($replay.Payload)" }
    Start-Sleep -Seconds 3
    $count = Send 'REPLAY COUNT'
    if (-not $count.Ok -or [int]$count.Payload -lt 1) { throw "REPLAY COUNT was $($count.Payload)" }
    $replayPath = Join-Path $work 'remote-replay.mp4'
    Remove-Item $replayPath -Force -ErrorAction SilentlyContinue
    if (-not (Send "REPLAY SAVE $(Encode $replayPath)").Ok) { throw 'REPLAY SAVE failed' }
    if (-not (Send 'REPLAY STOP').Ok) { throw 'REPLAY STOP failed' }
    if (-not (Test-Path $replayPath)) { throw 'the core did not write the replay' }

    $inputPath = Join-Path $work 'remote-input.xgin'
    Remove-Item $inputPath -Force -ErrorAction SilentlyContinue
    if (-not (Send "INPUT RECORD START $(Encode $inputPath)").Ok) {
        throw 'INPUT RECORD START failed'
    }
    Start-Sleep -Seconds 2
    $inputState = Send 'INPUT RECORD STATE'
    if (-not $inputState.Ok -or $inputState.Payload -ne '1') {
        throw "INPUT RECORD STATE was $($inputState.Payload)"
    }
    $inputInfo = Send 'INPUT INFO'
    if (-not $inputInfo.Ok) { throw "INPUT INFO failed: $($inputInfo.Payload)" }
    $inputInfoBytes = [Convert]::FromBase64String($inputInfo.Payload)
    if ($inputInfoBytes.Length -lt 40) {
        throw "INPUT INFO returned $($inputInfoBytes.Length) bytes"
    }
    if (-not (Send 'INPUT RECORD STOP').Ok) { throw 'INPUT RECORD STOP failed' }
    if (-not (Test-Path $inputPath)) { throw 'the core did not write the input recording' }

    $memorySize = Send 'MEMORY SIZE'
    if (-not $memorySize.Ok -or [int]$memorySize.Payload -lt 67108864) {
        throw "MEMORY SIZE was $($memorySize.Payload)"
    }
    $address = 0x00100000
    $read = Send "MEMORY READ $address 16"
    if (-not $read.Ok) { throw 'MEMORY READ failed' }
    $bytes = [Convert]::FromBase64String($read.Payload)
    if ($bytes.Length -ne 16) { throw "MEMORY READ returned $($bytes.Length) bytes" }
    if (-not (Send "MEMORY WRITE $address $($read.Payload)").Ok) {
        throw 'MEMORY WRITE failed'
    }
    $hash = Send "MEMORY HASH $address 16"
    if (-not $hash.Ok) { throw 'MEMORY HASH failed' }
    if ([Convert]::FromBase64String($hash.Payload).Length -ne 4) {
        throw 'MEMORY HASH returned an invalid payload'
    }

    foreach ($query in @('EVENTS', 'STATS', 'CONFIG')) {
        $result = Send $query
        if (-not $result.Ok -or [string]::IsNullOrEmpty($result.Payload)) {
            throw "$query returned no payload"
        }
    }

    $media = Send "MEDIA PROBE $(Encode $discPath)"
    if (-not $media.Ok) { throw "MEDIA PROBE failed: $($media.Payload)" }
    $mediaJson = [Text.Encoding]::UTF8.GetString(
        [Convert]::FromBase64String($media.Payload))
    if (-not $mediaJson.Contains('"format"')) {
        throw "MEDIA PROBE returned no format: $mediaJson"
    }
    $mediaAgain = Send "MEDIA PROBE $(Encode $discPath)"
    if (-not $mediaAgain.Ok -or $mediaAgain.Payload -ne $media.Payload) {
        throw 'the cached MEDIA PROBE result changed'
    }

    $httpPortFile = $portFile + '.http'
    $deadline = (Get-Date).AddSeconds(10)
    while (-not (Test-Path $httpPortFile) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path $httpPortFile)) { throw 'the core did not write the HTTP port' }
    $httpPort = [int](Get-Content $httpPortFile -Raw).Trim()
    $httpBase = "http://127.0.0.1:$httpPort"
    $httpHeaders = @{ Authorization = "Bearer $token" }
    $httpPing = Invoke-RestMethod -Uri "$httpBase/command" -Method Post `
        -Headers $httpHeaders -ContentType 'text/plain' -Body 'PING'
    if ($httpPing.ok -ne $true) { throw 'HTTP PING failed' }
    $httpEvents = Invoke-RestMethod -Uri "$httpBase/events?after=0" `
        -Headers $httpHeaders
    if ($null -eq $httpEvents) { throw 'HTTP events returned no payload' }
    $httpHealth = Invoke-RestMethod -Uri "$httpBase/health" -Headers $httpHeaders
    if ($httpHealth.ok -ne $true) { throw 'HTTP health failed' }
    $httpStats = Invoke-RestMethod -Uri "$httpBase/stats" -Headers $httpHeaders
    if ($null -eq $httpStats) { throw 'HTTP stats returned no payload' }
    $httpConfig = Invoke-RestMethod -Uri "$httpBase/config" -Headers $httpHeaders
    if ($null -eq $httpConfig) { throw 'HTTP config returned no payload' }
    try {
        Invoke-WebRequest -Uri "$httpBase/health" -Headers @{
            Authorization = 'Bearer wrong-token'
        } -ErrorAction Stop | Out-Null
        throw 'HTTP accepted an invalid token'
    }
    catch {
        if ($_.Exception.Response -eq $null -or
            [int]$_.Exception.Response.StatusCode -ne 401) {
            throw
        }
    }

    foreach ($display in @(
            'DISPLAY FILTER 3',
            'DISPLAY FPS 60',
            'DISPLAY OVERLAY 1',
            'DISPLAY DIAGNOSTIC 0',
            'DISPLAY INPUT-OVERLAY 1',
            'DISPLAY OVERLAY-POSITION 3',
            'DISPLAY OVERLAY-SCALE 2',
            'DISPLAY OVERLAY-OPACITY 80',
            'DISPLAY OVERLAY-DETAIL 2',
            'DISPLAY OVERLAY-INTERVAL 500',
            'DISPLAY OVERLAY-MARGIN 24',
            'DISPLAY FRAMESKIP 1',
            'DISPLAY COLOR 10 20 30 100',
            'DISPLAY GEOMETRY 1 5')) {
        $result = Send $display
        if (-not $result.Ok) { throw "$display failed: $($result.Payload)" }
    }
    if (-not (Send 'SPEED 4').Ok) { throw 'SPEED 4 failed' }
    Start-Sleep -Seconds 1
    $speed = Send 'SPEED'
    if (-not $speed.Ok -or $speed.Payload -ne '4') { throw "SPEED was $($speed.Payload)" }
    if (-not (Send 'SPEED 1').Ok) { throw 'SPEED 1 failed' }

    if ($Relaunch) {
        try { $writer.WriteLine('STOP') } catch { }
        $writer.Dispose()
        $reader.Dispose()
        $client.Dispose()
        if (-not $process.WaitForExit(15000)) { $process.Kill($true) }
        Remove-Item $portFile -Force -ErrorAction SilentlyContinue
        Remove-Item ($portFile + '.http') -Force -ErrorAction SilentlyContinue

        $process = Start-Process -FilePath $core -ArgumentList @('-config_path', $configPath) `
            -PassThru -WindowStyle Minimized
        $deadline = (Get-Date).AddSeconds(30)
        while (-not (Test-Path $portFile) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 250
        }
        if (-not (Test-Path $portFile)) { throw 'the relaunched core did not write the control port' }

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
        if ($reader.ReadLine() -ne 'OK') { throw 'relaunch authentication failed' }
        if (-not (Send 'PING').Ok) { throw 'relaunch PING failed' }
        $writer.WriteLine('STOP')
        $writer.Flush()
        if (-not $process.WaitForExit(15000)) { $process.Kill($true) }
        'RELAUNCH OK'
    }

    "REMOTE CONTROL OK: record=$((Get-Item $recordPath).Length) bytes, " +
        "replay=$($count.Payload) frames, memory=$($memorySize.Payload) bytes"
}
finally {
    try { if ($null -ne $writer) { $writer.WriteLine('STOP'); $writer.Dispose() } } catch { }
    try { if ($null -ne $reader) { $reader.Dispose() } } catch { }
    try { if ($null -ne $client) { $client.Dispose() } } catch { }
    if (-not $process.HasExited) {
        if (-not $process.WaitForExit(15000)) { $process.Kill($true) }
    }
    Remove-Item Env:\XGRID_CONTROL_FILE -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_CONTROL_TOKEN -ErrorAction SilentlyContinue
}
