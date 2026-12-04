# Guest memory acceptance check over the separate-process control channel.
#
# Starts XGridCore.exe, pauses it, writes a pattern into unused high RAM, reads
# it back, verifies the polling hash changes, restores the original bytes and
# confirms an out-of-range request fails cleanly. Needs the built core, the
# development firmware and a bootable test disc.
#
# Usage: pwsh -File scripts/memory-abi-check.ps1 [-Disc path\to\game.iso]
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Firmware = 'data/xemu',
    [int]$BootSeconds = 8
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$core = Join-Path $root 'xemu/dist/XGridCore.exe'
$fw = if ([System.IO.Path]::IsPathRooted($Firmware)) { $Firmware } else { Join-Path $root $Firmware }
$discPath = if ([System.IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
$dir = Join-Path $root 'wt-data/memory-abi'
New-Item -ItemType Directory -Force $dir | Out-Null
$portFile = Join-Path $dir 'control.port'
$token = [Guid]::NewGuid().ToString('N')
$configPath = Join-Path $dir 'xemu.toml'

foreach ($required in @(
        $core,
        (Join-Path $fw 'mcpx_1.0.bin'),
        (Join-Path $fw 'Complex_4627.bin'),
        (Join-Path $fw 'eeprom.bin'),
        (Join-Path $fw 'xbox_hdd.qcow2'),
        $discPath)) {
    if (-not (Test-Path $required)) { throw "missing $required" }
}

# A private HDD copy: the guest may write to storage while it boots.
$hdd = Join-Path $dir 'hdd.qcow2'
Remove-Item $hdd -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $fw 'xbox_hdd.qcow2') $hdd -Force

$config = @"
[general]
show_welcome = false

[general.updates]
check = false

[display.window]
startup_size = 'last_used'
last_width = 960
last_height = 540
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
"@
Set-Content $configPath $config -NoNewline

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
Remove-Item $portFile -Force -ErrorAction SilentlyContinue
$process = Start-Process -FilePath $core -ArgumentList @('-config_path', $configPath) `
    -PassThru -WindowStyle Minimized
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
    if (-not (Send 'PAUSE 1').Ok) { throw 'PAUSE 1 failed' }
    Start-Sleep -Milliseconds 750

    $sizeResult = Send 'MEMORY SIZE'
    if (-not $sizeResult.Ok) { throw "MEMORY SIZE failed: $($sizeResult.Payload)" }
    $size = [uint32]$sizeResult.Payload
    "ram_size=$size"
    if ($size -ne 64MB) { throw "Unexpected RAM size: $size" }

    $address = $size - 0x1000
    $read = Send "MEMORY READ $address 64"
    if (-not $read.Ok) { throw "Read failed: $($read.Payload)" }
    $original = [Convert]::FromBase64String($read.Payload)
    if ($original.Length -ne 64) { throw "Read returned $($original.Length) bytes" }

    $hashBeforeResult = Send "MEMORY HASH $address 64"
    if (-not $hashBeforeResult.Ok) { throw 'Hash failed' }
    $hashBeforeBytes = [Convert]::FromBase64String($hashBeforeResult.Payload)
    if ($hashBeforeBytes.Length -ne 4) { throw 'Hash returned an invalid payload' }
    $before = [BitConverter]::ToUInt32($hashBeforeBytes, 0)

    $pattern = New-Object byte[] 64
    for ($i = 0; $i -lt $pattern.Length; $i++) { $pattern[$i] = 0x5A }
    $write = Send "MEMORY WRITE $address $([Convert]::ToBase64String($pattern))"
    if (-not $write.Ok) { throw "Write failed: $($write.Payload)" }

    $readbackResult = Send "MEMORY READ $address 64"
    if (-not $readbackResult.Ok) { throw 'Read-back failed' }
    $readback = [Convert]::FromBase64String($readbackResult.Payload)
    $match = $true
    for ($i = 0; $i -lt $pattern.Length; $i++) {
        if ($readback[$i] -ne $pattern[$i]) { $match = $false; break }
    }

    $hashAfterResult = Send "MEMORY HASH $address 64"
    if (-not $hashAfterResult.Ok) { throw 'Hash after write failed' }
    $hashAfterBytes = [Convert]::FromBase64String($hashAfterResult.Payload)
    if ($hashAfterBytes.Length -ne 4) { throw 'Hash after write returned an invalid payload' }
    $after = [BitConverter]::ToUInt32($hashAfterBytes, 0)

    $restore = Send "MEMORY WRITE $address $([Convert]::ToBase64String($original))"
    if (-not $restore.Ok) { throw "Restore failed: $($restore.Payload)" }
    $restoredResult = Send "MEMORY READ $address 64"
    if (-not $restoredResult.Ok) { throw 'Restore read failed' }
    $restored = [Convert]::FromBase64String($restoredResult.Payload)
    $restoredMatch = $true
    for ($i = 0; $i -lt $original.Length; $i++) {
        if ($restored[$i] -ne $original[$i]) { $restoredMatch = $false; break }
    }

    "address=0x{0:X8} readback_match={1} hash_before=0x{2:X8} hash_after=0x{3:X8} hash_changed={4} restored={5}" -f `
        $address, $match, $before, $after, ($before -ne $after), $restoredMatch

    # Out-of-range requests must fail cleanly.
    $bad = Send "MEMORY READ $($size - 2) 4"
    "out_of_range_ok=$($bad.Ok)"

    if (-not $match -or $before -eq $after -or -not $restoredMatch -or $bad.Ok) {
        throw 'Memory control-channel verification failed.'
    }
    'RESULT: PASS'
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
