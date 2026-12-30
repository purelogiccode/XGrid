# Reference-title smoke set against Core2 (XGridCore2.exe).
#
# Runs each title through the shell's headless runner with the Core2 display
# sink, scripted pad presses, WAV audio capture and a core-side screenshot,
# then checks the first-frame time, presented/guest frames, a non-black
# gameplay sample and the captured audio before recording a per-title pass/fail
# report. Requires a built Release frontend and Core2 plus local game images;
# pass -GamesDir or absolute -Titles paths.
#
# Usage:
#   pwsh -File scripts/core2-reference-smoke.ps1
#   pwsh -File scripts/core2-reference-smoke.ps1 -Seconds 18 -GamesDir 'E:\Microsoft Xbox'
#   pwsh -File scripts/core2-reference-smoke.ps1 -Titles '4x4 Evo 2 (USA).chd'
param(
    [string]$Core = '',
    [string]$Frontend = '',
    [string]$GamesDir = 'E:\Microsoft Xbox',
    [string[]]$Titles = @(
        '4x4 Evo 2 (USA).chd',
        'Dead or Alive 3 (USA) (En,Ja).chd',
        'Halo - Combat Evolved (USA) (Rev 1).chd',
        'Panzer Dragoon Orta (USA).chd',
        'JSRF - Jet Set Radio Future (USA).chd'
    ),
    [int]$Seconds = 18,
    [string]$PressScript = '3:a:200',
    [string]$WorkDir = '',
    [int]$TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Core)) { $Core = Join-Path $root 'core/dist/xgrid2/XGridCore2.exe' }
if ([string]::IsNullOrWhiteSpace($Frontend)) {
    $Frontend = Join-Path $root 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe'
}
if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    $WorkDir = Join-Path $root 'wt-data/core2-reference-smoke'
}
if (-not $IsWindows) {
    throw 'The reference-title smoke uses the Windows System.Drawing screenshot check.'
}

foreach ($required in @($Core, $Frontend)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Missing $required. Build Core2 and the Release frontend first."
    }
}
if ($Seconds -lt 4 -or $Seconds -gt 120) {
    throw 'Seconds must be from 4 to 120.'
}
if (-not (Test-Path -LiteralPath $WorkDir)) {
    New-Item -ItemType Directory -Force $WorkDir | Out-Null
}
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path

Add-Type -AssemblyName System.Drawing

function Test-Screenshot([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        return [pscustomobject]@{ Ok = $false; Reason = 'screenshot missing'; Average = 0.0; Bright = 0.0; Green = 0.0; Maximum = 0 }
    }
    $bitmap = [System.Drawing.Bitmap]::new($Path)
    try {
        $width = $bitmap.Width
        $height = $bitmap.Height
        $step = [Math]::Max(1, [int]($width / 80))
        [long]$sum = 0
        [long]$count = 0
        [long]$bright = 0
        [long]$green = 0
        [int]$maximum = 0
        for ($y = 0; $y -lt $height; $y += $step) {
            for ($x = 0; $x -lt $width; $x += $step) {
                $pixel = $bitmap.GetPixel($x, $y)
                $luma = [int](($pixel.R + $pixel.G + $pixel.B) / 3)
                $sum += $luma
                $count++
                if ($luma -ge 24) { $bright++ }
                if ($luma -gt $maximum) { $maximum = $luma }
                if ($pixel.G -ge 70 -and $pixel.G -gt $pixel.R * 1.35 -and $pixel.G -gt $pixel.B * 1.35) {
                    $green++
                }
            }
        }
        if ($count -eq 0) {
            return [pscustomobject]@{ Ok = $false; Reason = 'screenshot empty'; Average = 0.0; Bright = 0.0; Green = 0.0; Maximum = 0 }
        }
        $average = $sum / $count
        $brightFraction = $bright / $count
        $greenFraction = $green / $count
        $boot = $greenFraction -gt 0.85 -and $brightFraction -lt 0.30 -and $average -lt 45
        $ok = $maximum -ge 32 -and $brightFraction -ge 0.005 -and -not $boot
        return [pscustomobject]@{
            Ok = $ok
            Reason = if ($ok) { '' } elseif ($boot) { 'boot logo only' } else { 'black or near-black picture' }
            Average = [Math]::Round($average, 1)
            Bright = [Math]::Round($brightFraction, 3)
            Green = [Math]::Round($greenFraction, 3)
            Maximum = $maximum
        }
    }
    finally {
        $bitmap.Dispose()
    }
}

function Test-Audio([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        return [pscustomobject]@{ Ok = $false; Reason = 'WAV capture missing'; Bytes = 0 }
    }
    $length = (Get-Item -LiteralPath $Path).Length
    if ($length -lt 100000) {
        return [pscustomobject]@{ Ok = $false; Reason = "WAV capture too small ($length bytes)"; Bytes = $length }
    }
    $stream = [IO.File]::OpenRead($Path)
    try {
        $header = [byte[]]::new(12)
        $read = $stream.Read($header, 0, 12)
    }
    finally {
        $stream.Dispose()
    }
    $magic = [Text.Encoding]::ASCII.GetString($header, 0, [Math]::Min($read, 12))
    if ($read -lt 12 -or $magic.Substring(0, 4) -ne 'RIFF' -or $magic.Substring(8, 4) -ne 'WAVE') {
        return [pscustomobject]@{ Ok = $false; Reason = 'WAV capture is not RIFF/WAVE'; Bytes = $length }
    }
    return [pscustomobject]@{ Ok = $true; Reason = ''; Bytes = $length }
}

function Quote-Arg([string]$value) {
    if ($value -notmatch '[\s"]') { return $value }
    return '"' + ($value -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
}

$results = @()
foreach ($title in $Titles) {
    $disc = if ([IO.Path]::IsPathRooted($title)) { $title } else { Join-Path $GamesDir $title }
    $slug = ([IO.Path]::GetFileNameWithoutExtension($disc) -replace '[^A-Za-z0-9._-]+', '-').Trim('-')
    if ([string]::IsNullOrWhiteSpace($slug)) { $slug = 'title' }
    $titleDir = Join-Path $WorkDir $slug
    if (Test-Path -LiteralPath $titleDir) { Remove-Item -Recurse -Force -LiteralPath $titleDir }
    New-Item -ItemType Directory -Force -Path $titleDir | Out-Null
    $dataDir = Join-Path $titleDir 'data'
    $summary = Join-Path $titleDir 'summary.json'
    $screenshot = Join-Path $titleDir 'sample.png'
    $stdout = Join-Path $titleDir 'stdout.txt'
    $stderr = Join-Path $titleDir 'stderr.txt'

    $result = [ordered]@{
        title = $title
        disc = $disc
        passed = $false
        reason = ''
        exitCode = $null
        frames = 0
        guestFrames = 0
        firstFrameSeconds = 0.0
        fps = 0.0
        screenshot = $screenshot
        screenshotOk = $false
        screenshotAverage = 0.0
        screenshotBright = 0.0
        screenshotMaximum = 0
        audioBytes = 0
        audioOk = $false
        stdout = $stdout
        stderr = $stderr
    }

    if (-not (Test-Path -LiteralPath $disc)) {
        $result.reason = "disc not found: $disc"
        $results += [pscustomobject]$result
        Write-Output ("FAIL  {0}: {1}" -f $title, $result.reason)
        continue
    }

    $arguments = @(
        '--headless',
        '--seconds', $Seconds.ToString([Globalization.CultureInfo]::InvariantCulture),
        '--disc', $disc,
        '--core', $Core,
        '--data-dir', $dataDir,
        '--summary', $summary,
        '--screenshot', $screenshot,
        '--audio', 'wav',
        '--press', $PressScript
    )
    $argumentLine = ($arguments | ForEach-Object { Quote-Arg $_ }) -join ' '
    $started = [DateTime]::UtcNow
    $process = Start-Process -FilePath $Frontend -ArgumentList $argumentLine -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $finished = $process.WaitForExit($TimeoutSeconds * 1000)
    if (-not $finished) {
        $process.Kill()
        $process.WaitForExit(5000) | Out-Null
        $result.reason = "timed out after $TimeoutSeconds s"
    }
    $result.exitCode = $process.ExitCode
    $elapsed = ([DateTime]::UtcNow - $started).TotalSeconds

    if (Test-Path -LiteralPath $summary) {
        try {
            $report = Get-Content -LiteralPath $summary -Raw | ConvertFrom-Json
            $result.frames = [long]$report.frames
            $result.guestFrames = if ($null -ne $report.guestFrames) { [long]$report.guestFrames } else { 0 }
            $result.firstFrameSeconds = [double]$report.firstFrameSeconds
            $result.fps = [double]$report.fps
            if (Test-Path -LiteralPath $screenshot) {
                $shot = Test-Screenshot $screenshot
                $result.screenshotOk = $shot.Ok
                $result.screenshotAverage = $shot.Average
                $result.screenshotBright = $shot.Bright
                $result.screenshotMaximum = $shot.Maximum
                if (-not $shot.Ok -and $result.reason -eq '') { $result.reason = $shot.Reason }
            }
            else {
                $result.reason = 'core did not write the screenshot'
            }
            if ([int]$report.result -ne 0 -and $result.reason -eq '') {
                $result.reason = "headless report result $([int]$report.result)"
            }
            if ($result.frames -le 0 -and $result.reason -eq '') { $result.reason = 'no presented frames' }
            if ($result.firstFrameSeconds -le 0 -and $result.reason -eq '') { $result.reason = 'no first-frame time' }
        }
        catch {
            $result.reason = "summary could not be read: $($_.Exception.Message)"
        }
    }
    elseif ($result.reason -eq '') {
        $result.reason = 'headless summary was not written'
    }

    $audioPath = Join-Path $dataDir 'xemu/audio.wav'
    $audio = Test-Audio $audioPath
    $result.audioOk = $audio.Ok
    $result.audioBytes = $audio.Bytes
    if (-not $audio.Ok -and $result.reason -eq '') { $result.reason = $audio.Reason }

    if ($result.exitCode -ne 0 -and $result.reason -eq '') {
        $result.reason = "frontend exit code $($result.exitCode)"
    }
    $result.passed = $result.exitCode -eq 0 -and $result.reason -eq ''
    $results += [pscustomobject]$result
    $status = if ($result.passed) { 'PASS' } else { 'FAIL' }
    Write-Output ("{0}  {1}: {2:N1}s first-frame {3:N2}s frames={4} guest={5} shot avg={6} bright={7} audio={8}B {9}" -f `
        $status, $title, $elapsed, $result.firstFrameSeconds, $result.frames, $result.guestFrames, `
        $result.screenshotAverage, $result.screenshotBright, $result.audioBytes, $result.reason)
}

$reportPath = Join-Path $WorkDir 'reference-smoke.json'
[ordered]@{
    generatedUtc = [DateTime]::UtcNow.ToString('o')
    core = (Resolve-Path -LiteralPath $Core).Path
    seconds = $Seconds
    pressScript = $PressScript
    results = $results
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding utf8

$failed = @($results | Where-Object { -not $_.passed })
if ($failed.Count -gt 0) {
    Write-Output ("{0}/{1} titles passed; report {2}" -f ($results.Count - $failed.Count), $results.Count, $reportPath)
    Write-Output 'RESULT: FAIL'
    exit 1
}
Write-Output ("{0}/{1} titles passed; report {2}" -f $results.Count, $results.Count, $reportPath)
Write-Output 'RESULT: PASS'
