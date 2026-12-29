# Separate-process control channel acceptance check.
#
# Starts XGridCore.exe with a token-authenticated loopback control channel and a
# session-local input section, then verifies the operations the shell performs in
# separate-process mode: pause and frame step, snapshots, disc change, XMU live
# attach/detach/path, presentation, fullscreen, screenshots, recording, input
# recording and replay, guest memory, media probe/browse, CONFIG, statistics,
# events, the diagnostics snapshot and the HTTP transport. The core captures its
# own picture and input stream; this script only sends paths, options, input
# state and memory ranges.
#
# It uses a private HDD copy and a freshly formatted 8 MiB FATX memory card.
# Pass -Relaunch to stop the core and verify a second session with the same
# configuration and token.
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
$xmuPath = Join-Path $work 'xmu-card.img'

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

# Create a blank 8 MiB FATX memory card matching the shell's New Image layout:
# a 4096-byte superblock, the FAT after it, and an empty root directory.
Remove-Item $xmuPath -Force -ErrorAction SilentlyContinue
$superblock = [byte[]]::new(4096)
[Array]::Fill($superblock, [byte]0xFF)
$superblock[0] = 0x46 # 'FATX' in little-endian order
$superblock[1] = 0x41
$superblock[2] = 0x54
$superblock[3] = 0x58
for ($i = 8; $i -le 17; $i++) { $superblock[$i] = 0 }
$superblock[8] = 4 # cluster size in 512-byte sectors
$superblock[12] = 1 # root directory cluster
$fat = [byte[]]@(0xF8, 0xFF, 0xFF, 0xFF)
$xmuStream = [IO.File]::Open(
    $xmuPath, [IO.FileMode]::Create, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    $xmuStream.SetLength(8MB)
    $xmuStream.Position = 0
    $xmuStream.Write($superblock, 0, $superblock.Length)
    $xmuStream.Write($fat, 0, $fat.Length)
    $xmuStream.Flush()
}
finally {
    $xmuStream.Dispose()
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
hdd_path = '$hdd'
dvd_path = '$discPath'
"@ | Set-Content -Path $configPath -NoNewline

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

function Decode([string]$text) {
    if ([string]::IsNullOrEmpty($text)) { return '' }
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($text))
}

# The core only binds controllers when the shared input section is requested,
# and XMU attach plus input recording/replay exercise that path. Publish a
# neutral four-pad section (16-byte header, four 48-byte pad records, a 16-byte
# mouse record, the capture flag and padding).
$inputSinkName = 'Local\XGridInput-' + [Guid]::NewGuid().ToString('N')
$inputSize = 240
$inputMapping = [System.IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew(
    $inputSinkName, $inputSize)
$inputView = $inputMapping.CreateViewAccessor(
    0, $inputSize, [System.IO.MemoryMappedFiles.MemoryMappedFileAccess]::ReadWrite)
$inputView.Write(0, [uint32]0x49444758) # 'XGDI'
$inputView.Write(4, [uint32]4)
$inputView.Write(8, [uint32]4)
$inputView.Write(12, [uint32]1)
$script:inputView = $inputView
$script:inputSequence = 0

function Set-InputPad {
    param(
        [uint32]$Buttons,
        [int]$Lx = 0,
        [int]$Ly = 0,
        [int]$Rx = 0,
        [int]$Ry = 0,
        [int]$Lt = 0,
        [int]$Rt = 0
    )
    $offset = 16
    $view = $script:inputView
    $script:inputSequence++
    $view.Write($offset + 28, [uint32]$script:inputSequence)
    $view.Write($offset, [uint32]$Buttons)
    $view.Write($offset + 4, [int32]$Lx)
    $view.Write($offset + 8, [int32]$Ly)
    $view.Write($offset + 12, [int32]$Rx)
    $view.Write($offset + 16, [int32]$Ry)
    $view.Write($offset + 20, [int32]$Lt)
    $view.Write($offset + 24, [int32]$Rt)
    $script:inputSequence++
    $view.Write($offset + 28, [uint32]$script:inputSequence)
}
Set-InputPad -Buttons 0

$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
$env:XGRID_INPUT_SHM = $inputSinkName
Remove-Item $portFile -Force -ErrorAction SilentlyContinue
$process = $null
$client = $null
$reader = $null
$writer = $null
try {
    $process = Start-Process -FilePath $core -ArgumentList @('-config_path', $configPath) `
        -PassThru -WindowStyle Minimized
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
            throw "snapshot failed: $(Decode $errorText.Payload)"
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

    function Wait-XmuSettled([int]$timeoutSeconds = 15) {
        $deadline = (Get-Date).AddSeconds($timeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $status = Send 'XMU STATUS'
            if (-not $status.Ok) { throw "XMU STATUS failed: $($status.Payload)" }
            if ($status.Payload -ne '1') { return [int]$status.Payload }
            Start-Sleep -Milliseconds 100
        }
        throw 'XMU request did not settle in time'
    }

    function Wait-XmuCompleted([string]$action) {
        $status = Wait-XmuSettled
        if ($status -eq 3) {
            $errorText = Send 'XMU ERROR'
            $detail = if ($errorText.Ok) { Decode $errorText.Payload } else { $errorText.Payload }
            throw "XMU $action failed: $detail"
        }
        if ($status -ne 2) { throw "XMU $action did not complete (status $status)" }
        $errorText = Send 'XMU ERROR'
        if (-not $errorText.Ok) { throw 'XMU ERROR failed' }
        $detail = Decode $errorText.Payload
        if ($detail -ne '') { throw "XMU ERROR after $action was: $detail" }
    }

    function Step-Frame {
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline) {
            $step = Send 'STEP'
            if ($step.Ok) {
                Start-Sleep -Milliseconds 150
                return
            }
            if ($step.Payload -ne '-2' -and $step.Payload -ne '-3') {
                throw "STEP failed: $($step.Payload)"
            }
            Start-Sleep -Milliseconds 200
        }
        throw 'STEP did not become available'
    }

    function Wait-PlayFinished([int]$timeoutSeconds = 10) {
        $deadline = (Get-Date).AddSeconds($timeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $state = Send 'INPUT PLAY STATE'
            if (-not $state.Ok) { throw "INPUT PLAY STATE failed: $($state.Payload)" }
            if ($state.Payload -eq '2') { return }
            if ($state.Payload -eq '0') { throw 'input replay stopped unexpectedly' }
            Start-Sleep -Milliseconds 100
        }
        throw 'input replay did not finish in time'
    }

    function Wait-Screenshot([int]$timeoutSeconds = 15) {
        $deadline = (Get-Date).AddSeconds($timeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $candidates = Get-ChildItem -Path $work -Filter 'xemu-*.png' -File `
                -ErrorAction SilentlyContinue
            foreach ($candidate in $candidates) {
                if ($candidate.Length -lt 8) { continue }
                $bytes = [IO.File]::ReadAllBytes($candidate.FullName)
                if ($bytes[0] -eq 0x89 -and $bytes[1] -eq 0x50 -and
                    $bytes[2] -eq 0x4E -and $bytes[3] -eq 0x47 -and
                    $bytes[4] -eq 0x0D -and $bytes[5] -eq 0x0A -and
                    $bytes[6] -eq 0x1A -and $bytes[7] -eq 0x0A) {
                    return $candidate
                }
            }
            Start-Sleep -Milliseconds 100
        }
        throw 'the core did not write a screenshot'
    }

    Start-Sleep -Seconds $BootSeconds

    if (-not (Send 'PING').Ok) { throw 'PING failed' }

    $diagnostics = Send 'DIAGNOSTICS'
    if (-not $diagnostics.Ok) { throw 'DIAGNOSTICS failed' }
    $diagnosticsJson = Decode $diagnostics.Payload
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
    $snapshotError = Send 'SNAPSHOT ERROR'
    if (-not $snapshotError.Ok -or (Decode $snapshotError.Payload) -ne '') {
        throw "SNAPSHOT ERROR was: $(Decode $snapshotError.Payload)"
    }
    if (-not (Send 'SNAPSHOT REFRESH').Ok) { throw 'SNAPSHOT REFRESH failed' }
    Wait-Snapshot
    $snapshotCount = Send 'SNAPSHOT COUNT'
    if (-not $snapshotCount.Ok -or [int]$snapshotCount.Payload -lt 1) {
        throw "SNAPSHOT COUNT was $($snapshotCount.Payload)"
    }
    $snapshotNames = Send 'SNAPSHOT NAME 0'
    if (-not $snapshotNames.Ok -or [string]::IsNullOrWhiteSpace((Decode $snapshotNames.Payload))) {
        throw 'SNAPSHOT NAME returned no name'
    }
    $snapshotSize = Send 'SNAPSHOT SIZE 0'
    if (-not $snapshotSize.Ok -or [int]$snapshotSize.Payload -le 0) {
        throw "SNAPSHOT SIZE was $($snapshotSize.Payload)"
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
    $discError = Send 'DISC ERROR'
    if (-not $discError.Ok -or (Decode $discError.Payload) -ne '') {
        throw "DISC ERROR was: $(Decode $discError.Payload)"
    }

    if (-not (Send 'XMU STATUS').Ok) { throw 'XMU STATUS failed' }
    if (-not (Send 'XMU ERROR').Ok) { throw 'XMU ERROR failed' }
    $attached = Send 'XMU ATTACHED 0:0'
    if (-not $attached.Ok -or $attached.Payload -ne '0') {
        throw "XMU ATTACHED 0:0 was $($attached.Payload) before attach"
    }
    $emptyPath = Send 'XMU PATH 0:0'
    if (-not $emptyPath.Ok -or (Decode $emptyPath.Payload) -ne '') {
        throw 'XMU PATH returned a path before attach'
    }
    if (-not (Send "XMU ATTACH 0:0:$(Encode $xmuPath)").Ok) {
        throw 'XMU ATTACH failed'
    }
    Wait-XmuCompleted 'attach'
    $attached = Send 'XMU ATTACHED 0:0'
    if (-not $attached.Ok -or $attached.Payload -ne '1') {
        throw "XMU ATTACHED 0:0 was $($attached.Payload) after attach"
    }
    $cardPath = Send 'XMU PATH 0:0'
    if (-not $cardPath.Ok -or (Decode $cardPath.Payload) -ne $xmuPath) {
        throw "XMU PATH 0:0 was '$(Decode $cardPath.Payload)' after attach"
    }
    $cardBrowse = Send "MEDIA BROWSE $(Encode $xmuPath)"
    if (-not $cardBrowse.Ok) {
        throw "MEDIA BROWSE of the memory card failed: $($cardBrowse.Payload)"
    }
    $cardBrowseJson = Decode $cardBrowse.Payload
    if (-not $cardBrowseJson.Contains('"fileSystem":"fatx"')) {
        throw "MEDIA BROWSE of the memory card returned: $cardBrowseJson"
    }
    if (-not (Send 'XMU DETACH 0:0').Ok) { throw 'XMU DETACH failed' }
    Wait-XmuCompleted 'detach'
    $attached = Send 'XMU ATTACHED 0:0'
    if (-not $attached.Ok -or $attached.Payload -ne '0') {
        throw "XMU ATTACHED 0:0 was $($attached.Payload) after detach"
    }
    $cardPath = Send 'XMU PATH 0:0'
    if (-not $cardPath.Ok -or (Decode $cardPath.Payload) -ne '') {
        throw "XMU PATH 0:0 was '$(Decode $cardPath.Payload)' after detach"
    }

    if (-not (Send 'WINDOW FULLSCREEN 1').Ok) { throw 'WINDOW FULLSCREEN 1 failed' }
    Start-Sleep -Milliseconds 500
    if (-not (Send 'WINDOW FULLSCREEN 2').Ok) { throw 'WINDOW FULLSCREEN 2 failed' }
    Start-Sleep -Milliseconds 500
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
    $extensionText = Decode $extension.Payload
    if ($extensionText -notin @('mp4', 'avi')) {
        throw "RECORD EXTENSION was $extensionText"
    }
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
    $recordError = Send 'RECORD ERROR'
    if (-not $recordError.Ok -or (Decode $recordError.Payload) -ne '') {
        throw "RECORD ERROR was: $(Decode $recordError.Payload)"
    }

    # Version 2 recordings bind the stream to the guest RAM state at record
    # start. Save a paused snapshot first, record a few stepped pad changes,
    # restore the snapshot, and then replay the bound recording.
    $inputSnapshotName = 'remote-input-state'
    $inputSnapshotEncoded = Encode $inputSnapshotName
    if (-not (Send 'PAUSE 1').Ok) { throw 'PAUSE 1 failed before input recording' }
    Step-Frame
    $null = Send "SNAPSHOT DELETE $inputSnapshotEncoded"
    $null = Wait-SnapshotSettled
    if (-not (Send "SNAPSHOT SAVE $inputSnapshotEncoded").Ok) {
        throw 'snapshot SAVE before input recording failed'
    }
    Wait-Snapshot

    $inputPath = Join-Path $work 'remote-input.xgin'
    Remove-Item $inputPath -Force -ErrorAction SilentlyContinue
    if (-not (Send "INPUT RECORD START $(Encode $inputPath)").Ok) {
        throw 'INPUT RECORD START failed'
    }
    $inputState = Send 'INPUT RECORD STATE'
    if (-not $inputState.Ok -or $inputState.Payload -ne '1') {
        throw "INPUT RECORD STATE was $($inputState.Payload)"
    }
    Set-InputPad -Buttons 0x1000
    Step-Frame
    $inputInfo = Send 'INPUT INFO'
    if (-not $inputInfo.Ok) { throw "INPUT INFO failed: $($inputInfo.Payload)" }
    $inputInfoBytes = [Convert]::FromBase64String($inputInfo.Payload)
    if ($inputInfoBytes.Length -lt 40) {
        throw "INPUT INFO returned $($inputInfoBytes.Length) bytes"
    }
    Set-InputPad -Buttons 0
    Step-Frame
    Start-Sleep -Milliseconds 200
    $inputState = Send 'INPUT RECORD STATE'
    if (-not $inputState.Ok -or $inputState.Payload -ne '1') {
        throw "INPUT RECORD STATE was $($inputState.Payload) before stop"
    }
    if (-not (Send 'INPUT RECORD STOP').Ok) { throw 'INPUT RECORD STOP failed' }
    $inputState = Send 'INPUT RECORD STATE'
    if (-not $inputState.Ok -or $inputState.Payload -ne '0') {
        throw "INPUT RECORD STATE was $($inputState.Payload) after stop"
    }
    if (-not (Test-Path $inputPath)) { throw 'the core did not write the input recording' }
    $inputHeader = [byte[]]::new(16)
    $inputFile = [IO.File]::OpenRead($inputPath)
    try {
        if ($inputFile.Read($inputHeader, 0, 16) -ne 16) {
            throw 'the input recording header is truncated'
        }
    }
    finally {
        $inputFile.Dispose()
    }
    $inputMagic = [BitConverter]::ToUInt32($inputHeader, 0)
    $inputVersion = [BitConverter]::ToUInt16($inputHeader, 4)
    $inputHeaderSize = [BitConverter]::ToUInt16($inputHeader, 6)
    $inputPadCount = [BitConverter]::ToUInt32($inputHeader, 8)
    $inputSampleSize = [BitConverter]::ToUInt32($inputHeader, 12)
    if ($inputMagic -ne 0x52494758 -or $inputVersion -ne 2 -or
        $inputHeaderSize -ne 128 -or $inputPadCount -ne 4 -or $inputSampleSize -ne 144) {
        throw "the input recording has an unexpected header (magic=$inputMagic version=$inputVersion header=$inputHeaderSize pads=$inputPadCount sample=$inputSampleSize)"
    }
    $inputLength = (Get-Item $inputPath).Length
    if ($inputLength -lt ($inputHeaderSize + $inputSampleSize) -or
        ($inputLength - $inputHeaderSize) % $inputSampleSize -ne 0) {
        throw "the input recording has invalid size $inputLength"
    }
    $inputSampleCount = [int](($inputLength - $inputHeaderSize) / $inputSampleSize)
    if ($inputSampleCount -lt 2) {
        throw "the input recording captured $inputSampleCount sample(s)"
    }
    $inputError = Send 'INPUT ERROR'
    if (-not $inputError.Ok -or (Decode $inputError.Payload) -ne '') {
        throw "INPUT ERROR was: $(Decode $inputError.Payload)"
    }
    if (-not (Send "SNAPSHOT LOAD $inputSnapshotEncoded").Ok) {
        throw 'snapshot LOAD before input replay failed'
    }
    Wait-Snapshot
    if (-not (Send "INPUT PLAY START $(Encode $inputPath)").Ok) {
        throw 'INPUT PLAY START failed'
    }
    $playState = Send 'INPUT PLAY STATE'
    if (-not $playState.Ok -or $playState.Payload -eq '0') {
        throw "INPUT PLAY STATE was $($playState.Payload) after start"
    }
    if (-not (Send 'PAUSE 0').Ok) { throw 'PAUSE 0 after input replay start failed' }
    Wait-PlayFinished
    if (-not (Send 'INPUT PLAY STOP').Ok) { throw 'INPUT PLAY STOP failed' }
    $playState = Send 'INPUT PLAY STATE'
    if (-not $playState.Ok -or $playState.Payload -ne '0') {
        throw "INPUT PLAY STATE was $($playState.Payload) after stop"
    }
    $inputError = Send 'INPUT ERROR'
    if (-not $inputError.Ok -or (Decode $inputError.Payload) -ne '') {
        throw "INPUT ERROR after replay was: $(Decode $inputError.Payload)"
    }
    if (-not (Send "SNAPSHOT DELETE $inputSnapshotEncoded").Ok) {
        throw 'snapshot DELETE after input replay failed'
    }
    $null = Wait-SnapshotSettled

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

    $eventsResult = Send 'EVENTS'
    if (-not $eventsResult.Ok) { throw "EVENTS failed: $($eventsResult.Payload)" }
    $eventsText = Decode $eventsResult.Payload
    if (-not $eventsText.StartsWith('[')) { throw "EVENTS returned: $eventsText" }
    $statsResult = Send 'STATS'
    if (-not $statsResult.Ok) { throw "STATS failed: $($statsResult.Payload)" }
    $statsBytes = [Convert]::FromBase64String($statsResult.Payload)
    if ($statsBytes.Length -lt 176 -or
        [BitConverter]::ToUInt32($statsBytes, 0) -lt 176 -or
        [BitConverter]::ToUInt32($statsBytes, 4) -lt 2) {
        throw "STATS returned $($statsBytes.Length) bytes with an invalid header"
    }
    $configResult = Send 'CONFIG'
    if (-not $configResult.Ok) { throw "CONFIG failed: $($configResult.Payload)" }
    $configText = Decode $configResult.Payload
    if (-not $configText.StartsWith('{')) { throw "CONFIG returned: $configText" }

    $media = Send "MEDIA PROBE $(Encode $discPath)"
    if (-not $media.Ok) { throw "MEDIA PROBE failed: $($media.Payload)" }
    $mediaJson = Decode $media.Payload
    if (-not $mediaJson.Contains('"format"')) {
        throw "MEDIA PROBE returned no format: $mediaJson"
    }
    $mediaAgain = Send "MEDIA PROBE $(Encode $discPath)"
    if (-not $mediaAgain.Ok -or $mediaAgain.Payload -ne $media.Payload) {
        throw 'the cached MEDIA PROBE result changed'
    }
    $discBrowse = Send "MEDIA BROWSE $(Encode $discPath)"
    if (-not $discBrowse.Ok) {
        throw "MEDIA BROWSE failed: $($discBrowse.Payload)"
    }
    $discBrowseJson = Decode $discBrowse.Payload
    if (-not $discBrowseJson.Contains('"fileSystem":"xdvdfs"')) {
        throw "MEDIA BROWSE returned: $discBrowseJson"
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

    Remove-Item (Join-Path $work 'xemu-*.png') -Force -ErrorAction SilentlyContinue
    if (-not (Send 'SCREENSHOT').Ok) { throw 'SCREENSHOT failed' }
    $screenshot = Wait-Screenshot

    if ($Relaunch) {
        try { $writer.WriteLine('STOP') } catch { }
        $writer.Dispose()
        $reader.Dispose()
        $client.Dispose()
        $writer = $null
        $reader = $null
        $client = $null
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
        $relaunchXmu = Send 'XMU ATTACHED 0:0'
        if (-not $relaunchXmu.Ok -or $relaunchXmu.Payload -ne '0') {
            throw "relaunch XMU ATTACHED 0:0 was $($relaunchXmu.Payload)"
        }
        $writer.WriteLine('STOP')
        $writer.Flush()
        if (-not $process.WaitForExit(15000)) { $process.Kill($true) }
        'RELAUNCH OK'
    }

    "REMOTE CONTROL OK: record=$((Get-Item $recordPath).Length) bytes, " +
        "input=$inputSampleCount samples, screenshot=$($screenshot.Name), " +
        "xmu=ok, memory=$($memorySize.Payload) bytes"
}
finally {
    try { if ($null -ne $writer) { $writer.WriteLine('STOP'); $writer.Dispose() } } catch { }
    try { if ($null -ne $reader) { $reader.Dispose() } } catch { }
    try { if ($null -ne $client) { $client.Dispose() } } catch { }
    if ($null -ne $process -and -not $process.HasExited) {
        if (-not $process.WaitForExit(15000)) { $process.Kill($true) }
    }
    if ($null -ne $inputView) {
        try { Set-InputPad -Buttons 0 } catch { }
        try { $inputView.Dispose() } catch { }
    }
    if ($null -ne $inputMapping) {
        try { $inputMapping.Dispose() } catch { }
    }
    Remove-Item Env:\XGRID_CONTROL_FILE -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_CONTROL_TOKEN -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_INPUT_SHM -ErrorAction SilentlyContinue
}
