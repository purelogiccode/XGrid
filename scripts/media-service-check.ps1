# Check the machine-less media service mode.
#
# The mode is the same binary and control contract as a session, but it creates
# no guest, display or window and registers only MEDIA PROBE and MEDIA BROWSE.
# The shell uses it for library scans and pre-launch identity.
#
# Usage:
#   pwsh -File scripts/media-service-check.ps1
#   pwsh -File scripts/media-service-check.ps1 -Disc 'D:\Games\Halo.iso'

param(
    [string]$Core = 'core/dist/XGridCore.exe',
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [string]$WorkDir = 'wt-data/media-service-check'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$corePath = if ([IO.Path]::IsPathRooted($Core)) { $Core } else { Join-Path $root $Core }
$discPath = if ([IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
if (-not (Test-Path -LiteralPath $corePath)) {
    throw "The core was not found: $corePath"
}
if (-not (Test-Path -LiteralPath $discPath)) {
    throw "The test disc was not found: $discPath"
}

$work = if ([IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
New-Item -ItemType Directory -Force $work | Out-Null
$portFile = Join-Path $work 'media-service.port'
$errorLog = Join-Path $work 'media-service-err.txt'
Remove-Item $portFile, "$portFile.http" -Force -ErrorAction SilentlyContinue

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

function Decode([string]$text) {
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($text))
}

function Send([string]$line) {
    $writer.WriteLine($line)
    $reply = $reader.ReadLine()
    if ($null -eq $reply) {
        throw "The media service closed the channel after '$line'."
    }
    if ($reply -eq 'OK') {
        return [pscustomobject]@{ Ok = $true; Payload = '' }
    }
    if ($reply.StartsWith('OK ')) {
        return [pscustomobject]@{ Ok = $true; Payload = $reply.Substring(3) }
    }
    if ($reply.StartsWith('ERR ')) {
        return [pscustomobject]@{ Ok = $false; Payload = $reply.Substring(4) }
    }
    throw "Unexpected reply to '$line': $reply"
}

$token = [Guid]::NewGuid().ToString('N')
$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
$process = Start-Process -FilePath $corePath `
    -ArgumentList @('-media-service') `
    -PassThru `
    -WindowStyle Hidden `
    -RedirectStandardError $errorLog
$client = $null
$reader = $null
$writer = $null
try {
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path -LiteralPath $portFile) -and (Get-Date) -lt $deadline) {
        if ($process.HasExited) {
            $tail = Get-Content $errorLog -Tail 20 -ErrorAction SilentlyContinue
            throw "The media service exited with code $($process.ExitCode): $tail"
        }
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $portFile)) {
        throw 'The media service did not write its port file.'
    }

    $port = [int](Get-Content -LiteralPath $portFile -Raw).Trim()
    $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $port)
    $stream = $client.GetStream()
    $utf8 = [Text.UTF8Encoding]::new($false)
    $reader = [IO.StreamReader]::new($stream, $utf8)
    $writer = [IO.StreamWriter]::new($stream, $utf8)
    $writer.NewLine = "`n"
    $writer.AutoFlush = $true

    $writer.WriteLine("HELLO $token")
    if ($reader.ReadLine() -ne 'OK') {
        throw 'The media service rejected the token.'
    }

    $probe = Send "MEDIA PROBE $(Encode $discPath)"
    if (-not $probe.Ok) {
        throw "MEDIA PROBE failed: $($probe.Payload)"
    }
    $probeJson = Decode $probe.Payload
    if (-not $probeJson.Contains('"ok":true')) {
        throw "MEDIA PROBE did not identify the disc: $probeJson"
    }
    foreach ($field in @('"format"', '"titleId"', '"imageSize"')) {
        if (-not $probeJson.Contains($field)) {
            throw "MEDIA PROBE is missing $field`: $probeJson"
        }
    }

    $browse = Send "MEDIA BROWSE $(Encode $discPath)"
    if (-not $browse.Ok) {
        throw "MEDIA BROWSE failed: $($browse.Payload)"
    }
    $browseJson = Decode $browse.Payload
    if (-not $browseJson.Contains('"entries"')) {
        throw "MEDIA BROWSE returned no entries: $browseJson"
    }

    $rejected = Send 'PAUSE 1'
    if ($rejected.Ok) {
        throw 'The media service accepted a machine command; it must be media-only.'
    }

    $httpPortFile = "$portFile.http"
    $deadline = (Get-Date).AddSeconds(10)
    while (-not (Test-Path -LiteralPath $httpPortFile) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path -LiteralPath $httpPortFile)) {
        throw 'The media service did not write its HTTP port file.'
    }
    $httpPort = [int](Get-Content -LiteralPath $httpPortFile -Raw).Trim()
    $httpBase = "http://127.0.0.1:$httpPort"
    $httpHeaders = @{ Authorization = "Bearer $token" }
    $httpHealth = Invoke-RestMethod -Uri "$httpBase/health" -Headers $httpHeaders
    if ($httpHealth.ok -ne $true) {
        throw 'The media service HTTP health check failed.'
    }
    $httpProbe = Invoke-RestMethod -Uri "$httpBase/command" -Method Post `
        -Headers $httpHeaders -ContentType 'text/plain' `
        -Body "MEDIA PROBE $(Encode $discPath)"
    if ($httpProbe.ok -ne $true -or $null -eq $httpProbe.json -or
        [string]$httpProbe.json.format -eq '') {
        throw "HTTP MEDIA PROBE failed: $($httpProbe | ConvertTo-Json -Compress)"
    }
    $httpEvents = Invoke-RestMethod -Uri "$httpBase/events?after=0" -Headers $httpHeaders
    if ($null -eq $httpEvents) {
        throw 'HTTP events returned no payload.'
    }
    $httpPause = Invoke-RestMethod -Uri "$httpBase/command" -Method Post `
        -Headers $httpHeaders -ContentType 'text/plain' -Body 'PAUSE 1'
    if ($httpPause.ok -eq $true) {
        throw 'The media service accepted a machine command over HTTP.'
    }
    $rejectedHttp = $false
    try {
        Invoke-WebRequest -Uri "$httpBase/health" -Headers @{
            Authorization = 'Bearer wrong-token'
        } -ErrorAction Stop | Out-Null
    }
    catch {
        if ($_.Exception.Response -ne $null -and
            [int]$_.Exception.Response.StatusCode -eq 401) {
            $rejectedHttp = $true
        }
    }
    if (-not $rejectedHttp) {
        throw 'The HTTP listener accepted an invalid token.'
    }

    Write-Output "probe:  $probeJson"
    Write-Output "browse: $browseJson"
    Write-Output 'PASS: media service answered probe and browse over the line and HTTP channels and rejected machine commands'
}
finally {
    if ($null -ne $writer) {
        try { $writer.Dispose() } catch { }
    }
    if ($null -ne $reader) {
        try { $reader.Dispose() } catch { }
    }
    if ($null -ne $client) {
        try { $client.Dispose() } catch { }
    }
    if (-not $process.HasExited) {
        $process.Kill()
        $process.WaitForExit(5000) | Out-Null
    }
    $process.Dispose()
    Remove-Item Env:\XGRID_CONTROL_FILE, Env:\XGRID_CONTROL_TOKEN -ErrorAction SilentlyContinue
    Remove-Item $portFile, "$portFile.http" -Force -ErrorAction SilentlyContinue
}
