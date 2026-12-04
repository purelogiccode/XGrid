# Separate-process control channel acceptance check.
#
# Starts XGridCore.exe with a token-authenticated loopback control channel and
# verifies the operations the shell performs in separate-process mode:
# recording, instant replay, input recording, guest memory and live presentation
# settings. The core captures its own picture and input stream; this script only
# sends paths, options and memory ranges.
#
# Needs the built core, development firmware and a bootable disc.
#
# Usage:
#   pwsh -File scripts/remote-control-check.ps1 -Disc 'D:\Games\Halo.iso'
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Firmware = 'data/xemu',
    [int]$BootSeconds = 10
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$core = Join-Path $root 'xemu/dist/XGridCore.exe'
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
hdd_path = '$fw\xbox_hdd.qcow2'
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

    Start-Sleep -Seconds $BootSeconds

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

    if (-not (Send 'REPLAY START 10 30 80').Ok) { throw 'REPLAY START failed' }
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
