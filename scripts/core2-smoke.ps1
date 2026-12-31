# Smoke-launch a built XGrid Core2 with a disc image.
#
# Starts XGridCore2 in its own window, waits for the loopback control channel,
# authenticates, waits for statistics, takes a core-side screenshot and quits
# cleanly. It needs a Vulkan-capable host and a bootable disc image, so it runs
# on the GPU runner rather than the hosted build hosts.
#
# Usage:
#   pwsh -File scripts/core2-smoke.ps1 -Disc "E:\path\to\game.iso"
#   pwsh -File scripts/core2-smoke.ps1 -Exe core/dist/xgrid2/XGridCore2.exe -Disc "E:\path\to\game.iso"
param(
    [string]$Exe = '',
    [Parameter(Mandatory = $true)]
    [string]$Disc,
    [int]$TimeoutSeconds = 90,
    [string]$WorkDir = 'wt-data/core2-smoke'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root 'core/dist/xgrid2/XGridCore2.exe'
}
elseif (-not [System.IO.Path]::IsPathRooted($Exe)) {
    $Exe = Join-Path $root $Exe
}
if (-not (Test-Path $Exe)) {
    throw "Missing Core2 executable: $Exe. Build it first with scripts/build-native-xbased.ps1."
}
$Exe = (Resolve-Path $Exe).Path
if (-not [System.IO.Path]::IsPathRooted($Disc)) {
    $Disc = Join-Path (Get-Location) $Disc
}
if (-not (Test-Path $Disc)) {
    throw "Missing disc image: $Disc."
}
$Disc = (Resolve-Path $Disc).Path

$work = if ([System.IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
$dataDir = Join-Path $work 'data'
New-Item -ItemType Directory -Force $dataDir | Out-Null
$portFile = Join-Path $work 'control.port'
$videoPath = Join-Path $work 'smoke-recording.avi'
$token = [Guid]::NewGuid().ToString('N')

function Decode-ControlText([string]$Reply) {
    if (-not $Reply.StartsWith('OK ')) {
        throw "Expected OK text reply, got: $Reply"
    }
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Reply.Substring(3)))
}

function Stop-CoreProcess {
    param([System.Diagnostics.Process]$Process)
    if ($Process.HasExited) { return }
    $Process.Kill()
    $Process.WaitForExit(5000) | Out-Null
}

$psi = [System.Diagnostics.ProcessStartInfo]::new()
$psi.FileName = $Exe
$psi.WorkingDirectory = $work
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
foreach ($argument in @('--data-dir', $dataDir, $Disc)) {
    $psi.ArgumentList.Add($argument)
}
$psi.Environment['XGRID_CONTROL_FILE'] = $portFile
$psi.Environment['XGRID_CONTROL_TOKEN'] = $token

$process = [System.Diagnostics.Process]::new()
$process.StartInfo = $psi
$stdoutTask = $null
$stderrTask = $null
$client = $null
$reader = $null
$writer = $null
$failure = $null
try {
    if (-not $process.Start()) {
        throw 'XGridCore2 did not start.'
    }
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()

    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (-not (Test-Path $portFile) -or (Get-Item $portFile).Length -eq 0) {
        if ($process.HasExited) {
            throw "XGridCore2 exited before opening the control channel (exit $($process.ExitCode))."
        }
        if ([DateTime]::UtcNow -ge $deadline) {
            throw "Timed out waiting for the control channel file $portFile."
        }
        Start-Sleep -Milliseconds 50
    }
    $portText = (Get-Content $portFile -Raw).Trim()
    $port = 0
    if (-not [int]::TryParse($portText, [ref]$port) -or $port -le 0) {
        throw "Invalid control port '$portText'."
    }

    $client = [System.Net.Sockets.TcpClient]::new()
    $client.Connect('127.0.0.1', $port)
    $stream = $client.GetStream()
    $stream.ReadTimeout = 30000
    $stream.WriteTimeout = 30000
    $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8)
    $writer = [System.IO.StreamWriter]::new($stream, [System.Text.UTF8Encoding]::new($false))
    $writer.NewLine = "`n"
    $writer.AutoFlush = $true

    function Send-Control([string]$Line) {
        $writer.WriteLine($Line)
        $reply = $reader.ReadLine()
        if ($null -eq $reply) { throw 'The control channel closed unexpectedly.' }
        return $reply
    }

    $hello = Send-Control "HELLO $token"
    if (-not $hello.StartsWith('OK')) { throw "HELLO failed: $hello" }

    $statsOk = $false
    while ([DateTime]::UtcNow -lt $deadline) {
        $stats = Send-Control 'STATS'
        if ($stats.StartsWith('OK ')) {
            $statsOk = $true
            break
        }
        Start-Sleep -Milliseconds 100
    }
    if (-not $statsOk) { throw 'Timed out waiting for STATS.' }

    $httpPortFile = "$portFile.http"
    $httpDeadline = [DateTime]::UtcNow.AddSeconds(10)
    while (-not (Test-Path -LiteralPath $httpPortFile) -and [DateTime]::UtcNow -lt $httpDeadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $httpPortFile)) {
        throw 'Core2 did not write the HTTP control port file.'
    }
    $httpPort = [int](Get-Content -LiteralPath $httpPortFile -Raw).Trim()
    $httpBase = "http://127.0.0.1:$httpPort"
    $httpHeaders = @{ Authorization = "Bearer $token" }
    $httpHealth = Invoke-RestMethod -Uri "$httpBase/health" -Headers $httpHeaders
    if ($httpHealth.ok -ne $true) { throw 'Core2 HTTP health check failed.' }
    $httpStats = Invoke-RestMethod -Uri "$httpBase/stats" -Headers $httpHeaders
    if ($null -eq $httpStats -or $httpStats.ok -ne $true) {
        throw 'Core2 HTTP stats returned no payload.'
    }
    $httpEvents = Invoke-RestMethod -Uri "$httpBase/events?after=0" -Headers $httpHeaders
    if ($null -eq $httpEvents) { throw 'Core2 HTTP events returned no payload.' }
    $httpPing = Invoke-RestMethod -Uri "$httpBase/command" -Method Post `
        -Headers $httpHeaders -ContentType 'text/plain' -Body 'PING'
    if ($httpPing.ok -ne $true) { throw 'Core2 HTTP PING failed.' }
    $httpConfig = Invoke-RestMethod -Uri "$httpBase/config" -Headers $httpHeaders
    if ([int]$httpConfig.version -ne 1) {
        throw 'Core2 HTTP CONFIG did not return a versioned settings document.'
    }
    $brightnessEntry = @($httpConfig.settings |
        Where-Object { $_.key -eq 'present.brightness' })[0]
    if ($null -eq $brightnessEntry -or [int]$brightnessEntry.value -ne 0) {
        throw 'Core2 HTTP CONFIG did not report the default brightness.'
    }
    $httpSetLimit = Invoke-RestMethod -Uri "$httpBase/command" -Method Post `
        -Headers $httpHeaders -ContentType 'text/plain' `
        -Body 'CONFIG SET present.fps-limit=45'
    if ($httpSetLimit.ok -ne $true) { throw 'Core2 HTTP CONFIG SET failed.' }
    $httpConfigSet = Invoke-RestMethod -Uri "$httpBase/config" -Headers $httpHeaders
    $limitEntry = @($httpConfigSet.settings |
        Where-Object { $_.key -eq 'present.fps-limit' })[0]
    if ($null -eq $limitEntry -or [int]$limitEntry.value -ne 45 -or
        [string]$limitEntry.source -ne 'command') {
        throw 'Core2 HTTP CONFIG SET did not update the effective frame limit.'
    }
    $httpResetLimit = Invoke-RestMethod -Uri "$httpBase/command" -Method Post `
        -Headers $httpHeaders -ContentType 'text/plain' `
        -Body 'CONFIG RESET present.fps-limit'
    if ($httpResetLimit.ok -ne $true) { throw 'Core2 HTTP CONFIG RESET failed.' }
    $httpConfigReset = Invoke-RestMethod -Uri "$httpBase/config" -Headers $httpHeaders
    $limitReset = @($httpConfigReset.settings |
        Where-Object { $_.key -eq 'present.fps-limit' })[0]
    if ($null -eq $limitReset -or [int]$limitReset.value -ne -1 -or
        [string]$limitReset.source -ne 'toml') {
        throw 'Core2 HTTP CONFIG RESET did not restore the launch frame limit.'
    }
    try {
        Invoke-WebRequest -Uri "$httpBase/health" -Headers @{
            Authorization = 'Bearer wrong-token'
        } -ErrorAction Stop | Out-Null
        throw 'Core2 HTTP accepted an invalid token.'
    }
    catch {
        if ($_.Exception.Response -eq $null -or
            [int]$_.Exception.Response.StatusCode -ne 401) {
            throw
        }
    }

    Start-Sleep -Milliseconds 1000
    if ((Decode-ControlText (Send-Control 'RECORD EXTENSION')) -ne 'avi') {
        throw 'Core2 did not report the AVI recording extension.'
    }
    if ((Decode-ControlText (Send-Control 'RECORD ENCODER')) -ne 'mjpeg') {
        throw 'Core2 did not report the MJPEG recording encoder.'
    }
    $encodedVideo = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($videoPath))
    $recordStart = Send-Control "RECORD START $encodedVideo 30 80 auto"
    if ($recordStart -ne 'OK') { throw "RECORD START failed: $recordStart" }
    Start-Sleep -Milliseconds 1500
    $recordStop = Send-Control 'RECORD STOP'
    if ($recordStop -ne 'OK') { throw "RECORD STOP failed: $recordStop" }
    Start-Sleep -Milliseconds 300
    if ((Send-Control 'RECORD STATUS') -ne 'OK 0') {
        throw 'Core2 still reports an active recording after STOP.'
    }
    $recordError = Decode-ControlText (Send-Control 'RECORD ERROR')
    if ($recordError.Length -gt 0) {
        throw "Core2 reported a recording error: $recordError"
    }

    $encodedDisc = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Disc))
    $liveLoad = Send-Control "DISC LOAD $encodedDisc"
    if ($liveLoad -ne 'OK') { throw "DISC LOAD failed: $liveLoad" }
    $discDeadline = [DateTime]::UtcNow.AddSeconds(30)
    while ($true) {
        $discStatus = Send-Control 'DISC STATUS'
        if ($discStatus -eq 'OK 2') { break }
        if ([DateTime]::UtcNow -ge $discDeadline) {
            throw "DISC LOAD did not complete: $discStatus"
        }
        Start-Sleep -Milliseconds 50
    }
    $statsAfterSwap = Send-Control 'STATS'
    if (-not $statsAfterSwap.StartsWith('OK ')) {
        throw 'STATS failed after the live disc swap.'
    }

    $shot = Send-Control 'SCREENSHOT'
    if (-not $shot.StartsWith('OK')) { throw "SCREENSHOT failed: $shot" }
    Start-Sleep -Milliseconds 1000
    # The core's quick-exit teardown needs a moment; wait before stopping it.
    Start-Sleep -Milliseconds 2500
    $quit = Send-Control 'QUIT'
    if (-not $quit.StartsWith('OK')) { throw "QUIT failed: $quit" }
    if (-not $process.WaitForExit(10000)) {
        throw 'XGridCore2 did not exit after QUIT.'
    }
    if (Test-Path -LiteralPath $httpPortFile) {
        throw 'XGridCore2 did not remove its HTTP port file.'
    }
}
catch {
    $failure = $_
    if ($null -ne $process -and -not $process.HasExited) {
        Stop-CoreProcess $process
    }
}
finally {
    if ($null -ne $writer) { $writer.Dispose() }
    if ($null -ne $reader) { $reader.Dispose() }
    if ($null -ne $client) { $client.Dispose() }
    if ($null -ne $process -and -not $process.HasExited) {
        Stop-CoreProcess $process
    }
}

$stdout = if ($null -ne $stdoutTask) { $stdoutTask.GetAwaiter().GetResult() } else { '' }
$stderr = if ($null -ne $stderrTask) { $stderrTask.GetAwaiter().GetResult() } else { '' }
$logPath = Join-Path $work 'core2-smoke.log'
Set-Content -Path $logPath -Value ($stderr + $stdout) -Encoding utf8

if ($null -ne $failure) {
    Write-Host (($stderr + $stdout) -split "`r?`n" | Select-Object -Last 30)
    throw "$($failure.Exception.Message) Log: $logPath"
}
if ($process.ExitCode -ne 0) {
    throw "XGridCore2 exited with $($process.ExitCode). Log: $logPath"
}
if ($stderr -notmatch 'present: ready') {
    throw "XGridCore2 did not report a prepared presenter. Log: $logPath"
}
if ($stderr -notmatch 'screenshot: saved') {
    throw "XGridCore2 did not save a screenshot. Log: $logPath"
}
if ($stderr -notmatch 'disc: changed live') {
    throw "XGridCore2 did not report the live disc swap. Log: $logPath"
}
if (-not (Test-Path -LiteralPath $videoPath)) {
    throw "XGridCore2 did not write the smoke recording. Log: $logPath"
}
$videoBytes = [System.IO.File]::ReadAllBytes($videoPath)
if ($videoBytes.Length -lt 4096) {
    throw "The smoke recording is too small ($($videoBytes.Length) bytes)."
}
$videoAscii = [Text.Encoding]::ASCII.GetString($videoBytes)
if ($videoAscii.Substring(0, 4) -ne 'RIFF' -or
    $videoAscii.Substring(8, 4) -ne 'AVI ') {
    throw 'The smoke recording is not an AVI file.'
}
foreach ($marker in @('MJPG', '00dc', '01wb', 'idx1')) {
    if ($videoAscii.IndexOf($marker, [StringComparison]::Ordinal) -lt 0) {
        throw "The smoke recording is missing the $marker marker."
    }
}
Write-Output "CORE2 SMOKE OK: $Exe booted $Disc, captured a screenshot and recording, and quit cleanly."
