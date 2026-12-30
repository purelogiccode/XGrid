# Focused core performance run: startup/first frame, steady guest frame time,
# 1% low, input delivery latency and core process memory for one fixed scene.
#
# Runs the shell's headless benchmark path with scripted pad presses on an
# unused pad so the guest scene stays comparable while the shared input path
# publishes real updates. Each run records the core's rolling input latency
# window (shell publish -> controller poll) and samples the core process
# working set and private bytes while it runs. Per-run samples are summarized
# by median and compared with a recorded baseline.
#
# Requires a built Release frontend and core; the primary core also needs the
# development firmware and HDD image. Use -Core core/dist/xgrid2/XGridCore2.exe
# for the secondary core (manifest `core: xbased` skips firmware and HDD).
#
# Usage:
#   pwsh -File scripts/core-performance.ps1 -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' -GuestFrames 900 \
#       -WorkDir 'C:\Temp\core-performance' -UpdateBaseline
#   pwsh -File scripts/core-performance.ps1 -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' -GuestFrames 900 \
#       -WorkDir 'C:\Temp\core-performance'
#   pwsh -File scripts/core-performance.ps1 -Core core/dist/xgrid2/XGridCore2.exe \
#       -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' -GuestFrames 900 \
#       -WorkDir 'C:\Temp\core-performance' -Baseline benchmarks/core-performance/win-x64-core2.json \
#       -UpdateBaseline
param(
    [Parameter(Mandatory = $true)]
    [string]$Disc,
    [int]$GuestFrames = 900,
    [int]$Runs = 3,
    [int]$PressEveryFrames = 20,
    [int]$PressStartFrame = 60,
    [int]$PressHoldMs = 25,
    [int]$PressPad = 3,
    [int]$MemorySampleMs = 250,
    [double]$MaxFrameTimeRegressionPercent = 15.0,
    [double]$MaxP99RegressionPercent = 15.0,
    [double]$MaxOnePercentLowRegressionPercent = 15.0,
    [double]$MaxFirstFrameRegressionPercent = 30.0,
    [double]$MaxInputLatencyRegressionPercent = 30.0,
    [double]$MaxMemoryRegressionPercent = 25.0,
    [string]$Baseline = '',
    [switch]$UpdateBaseline,
    [string]$RunnerName = '',
    [string]$SceneName = '',
    [string]$WorkDir = '',
    [string]$Core = '',
    [string]$Frontend = '',
    [string]$Hdd = '',
    [string]$FirmwareDir = '',
    [string]$Bios = '',
    [string]$Mcpx = '',
    [string]$Eeprom = '',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    $WorkDir = Join-Path $root 'wt-data/core-performance'
}
if ([string]::IsNullOrWhiteSpace($Core)) { $Core = Join-Path $root 'core/dist/XGridCore.exe' }
if ([string]::IsNullOrWhiteSpace($Frontend)) {
    $Frontend = Join-Path $root 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe'
}
if (-not [string]::IsNullOrWhiteSpace($FirmwareDir)) {
    if ([string]::IsNullOrWhiteSpace($Bios)) { $Bios = Join-Path $FirmwareDir 'Complex_4627.bin' }
    if ([string]::IsNullOrWhiteSpace($Mcpx)) { $Mcpx = Join-Path $FirmwareDir 'mcpx_1.0.bin' }
    if ([string]::IsNullOrWhiteSpace($Eeprom)) { $Eeprom = Join-Path $FirmwareDir 'eeprom.bin' }
}
if ([string]::IsNullOrWhiteSpace($Bios)) { $Bios = Join-Path $root 'data/xemu/Complex_4627.bin' }
if ([string]::IsNullOrWhiteSpace($Mcpx)) { $Mcpx = Join-Path $root 'data/xemu/mcpx_1.0.bin' }
if ([string]::IsNullOrWhiteSpace($Eeprom)) { $Eeprom = Join-Path $root 'data/xemu/eeprom.bin' }

if ($GuestFrames -lt 60) { throw 'GuestFrames must be at least 60.' }
if ($Runs -lt 1 -or $Runs -gt 20) { throw 'Runs must be from 1 to 20.' }
if ($PressEveryFrames -lt 0) { throw 'PressEveryFrames cannot be negative.' }
if ($PressPad -lt -1 -or $PressPad -gt 3) { throw 'PressPad must be -1 (all pads) or 0..3.' }
if ($MemorySampleMs -lt 50) { throw 'MemorySampleMs must be at least 50.' }

$Core = (Resolve-Path -LiteralPath $Core).Path
$Frontend = (Resolve-Path -LiteralPath $Frontend).Path
$coreManifestPath = Join-Path (Split-Path -Parent $Core) 'xgrid-core.json'
$isXBased = $false
if (Test-Path $coreManifestPath) {
    try {
        $coreManifest = Get-Content -LiteralPath $coreManifestPath -Raw -ErrorAction Stop |
            ConvertFrom-Json -ErrorAction Stop
        $isXBased = [string]$coreManifest.core -eq 'xbased'
    }
    catch {
        $isXBased = $false
    }
}

$required = @($Core, $Frontend)
if (-not $isXBased) {
    $required += @($Bios, $Mcpx, $Eeprom)
}
foreach ($requiredPath in $required) {
    if (-not (Test-Path -LiteralPath $requiredPath)) {
        throw "Missing $requiredPath. Build the core and Release frontend first."
    }
}
if (-not (Test-Path -LiteralPath $Disc)) {
    throw "Missing disc image $Disc"
}
$Disc = (Resolve-Path -LiteralPath $Disc).Path

if (-not $isXBased) {
    if ([string]::IsNullOrWhiteSpace($Hdd)) {
        $sourceHdd = Join-Path $root 'data/xemu/xbox_hdd.qcow2'
        if (-not (Test-Path -LiteralPath $sourceHdd)) {
            throw "Missing $sourceHdd; pass -Hdd or add the development HDD image."
        }

        $Hdd = Join-Path $WorkDir 'hdd.qcow2'
        New-Item -ItemType Directory -Force $WorkDir | Out-Null
        if (-not (Test-Path -LiteralPath $Hdd)) {
            Write-Output "copying the hard disk image to $Hdd ..."
            Copy-Item -LiteralPath $sourceHdd -Destination $Hdd -Force
        }
    }
    elseif (-not (Test-Path -LiteralPath $Hdd)) {
        throw "Missing hard disk image $Hdd"
    }
}

New-Item -ItemType Directory -Force $WorkDir | Out-Null
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path

if ([string]::IsNullOrWhiteSpace($RunnerName)) {
    $platform = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
    $architecture = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
        'X64' { 'x64' }
        'Arm64' { 'arm64' }
        default { $_.ToString().ToLowerInvariant() }
    }
    $RunnerName = "$platform-$architecture"
    if ($isXBased) { $RunnerName += '-core2' }
}
if ([string]::IsNullOrWhiteSpace($SceneName)) {
    $SceneName = "$([System.IO.Path]::GetFileName($Disc))@$GuestFrames"
}
if ([string]::IsNullOrWhiteSpace($Baseline)) {
    $Baseline = Join-Path $root "benchmarks/core-performance/$RunnerName.json"
}

function Quote-Arg([string]$value) {
    if ($value -notmatch '[\s"]') { return $value }
    return '"' + ($value -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
}

function Get-Median([double[]]$values) {
    $sorted = @($values | Where-Object { -not [double]::IsNaN($_) } | Sort-Object)
    if ($sorted.Count -eq 0) { return $null }
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if (($sorted.Count % 2) -eq 1) { return [double]$sorted[$middle] }
    return ([double]$sorted[$middle - 1] + [double]$sorted[$middle]) / 2.0
}

$pressArgument = ''
if ($PressEveryFrames -gt 0) {
    $specs = [System.Collections.Generic.List[string]]::new()
    $index = 0
    for ($frame = $PressStartFrame; $frame -le $GuestFrames - 30; $frame += $PressEveryFrames) {
        $button = if (($index % 2) -eq 0) { 'a' } else { 'b' }
        $specs.Add(("{0}:{1}:{2}" -f $frame, $button, $PressHoldMs))
        $index++
    }
    if ($specs.Count -gt 0) {
        $pressArgument = $specs -join ','
    }
}

$coreName = [System.IO.Path]::GetFileNameWithoutExtension($Core)
$samples = @()
for ($run = 1; $run -le $Runs; $run++) {
    $summary = Join-Path $WorkDir ("performance-run{0}.json" -f $run)
    $stdout = Join-Path $WorkDir ("performance-run{0}-stdout.txt" -f $run)
    $stderr = Join-Path $WorkDir ("performance-run{0}-stderr.txt" -f $run)
    $dataDir = Join-Path $WorkDir ("data-run{0}" -f $run)
    Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue

    $arguments = @(
        '--benchmark',
        '--guest-frames', $GuestFrames.ToString([Globalization.CultureInfo]::InvariantCulture),
        '--summary', (Quote-Arg $summary),
        '--data-dir', (Quote-Arg $dataDir),
        '--core', (Quote-Arg $Core)
    )
    if (-not $isXBased) {
        $arguments += @(
            '--bios', (Quote-Arg $Bios),
            '--mcpx', (Quote-Arg $Mcpx),
            '--eeprom', (Quote-Arg $Eeprom),
            '--hdd', (Quote-Arg $Hdd)
        )
    }
    $arguments += @('--disc', (Quote-Arg $Disc))
    if ($pressArgument.Length -gt 0) {
        $arguments += @('--press-frame', (Quote-Arg $pressArgument), '--press-pad', $PressPad.ToString([Globalization.CultureInfo]::InvariantCulture))
    }
    $argumentLine = $arguments -join ' '

    Write-Output ("run {0}/{1}: {2} guest frames{3}" -f $run, $Runs, $GuestFrames,
        $(if ($pressArgument.Length -gt 0) { ", presses on pad $PressPad every $PressEveryFrames frames" } else { '' }))

    $startedLocal = Get-Date
    $process = Start-Process -FilePath $Frontend -ArgumentList $argumentLine -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $coreSeen = $false
    $workingPeak = 0L
    $privatePeak = 0L
    $workingEnd = 0L
    $privateEnd = 0L
    $processExited = $false
    while (-not $processExited) {
        Start-Sleep -Milliseconds $MemorySampleMs
        try {
            $candidates = @(Get-Process -Name $coreName -ErrorAction SilentlyContinue | Where-Object {
                try {
                    $_.StartTime -ge $startedLocal.AddSeconds(-2) -and
                    ($_.Path -eq $Core -or -not $_.Path)
                }
                catch {
                    $false
                }
            })
            foreach ($candidate in $candidates) {
                $coreSeen = $true
                $working = [long]$candidate.WorkingSet64
                $private = [long]$candidate.PrivateMemorySize64
                if ($working -gt $workingPeak) { $workingPeak = $working }
                if ($private -gt $privatePeak) { $privatePeak = $private }
                $workingEnd = $working
                $privateEnd = $private
            }
        }
        catch {
            // The core may exit between polling and reading its counters.
        }
        $processExited = $process.HasExited
    }
    $process.WaitForExit()
    $elapsed = ((Get-Date) - $startedLocal).TotalSeconds
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $summary)) {
        Get-Content -LiteralPath $stderr -ErrorAction SilentlyContinue | Select-Object -Last 20 | Write-Output
        throw "Performance run $run failed with exit code $($process.ExitCode)."
    }

    $report = Get-Content -LiteralPath $summary -Raw | ConvertFrom-Json
    if ($report.result -ne 0 -or $report.guestFrames -lt 1) {
        throw "Performance run $run produced no guest frames (result $($report.result))."
    }
    if ($pressArgument.Length -gt 0 -and ($null -eq $report.inputLatencySamples -or [int]$report.inputLatencySamples -le 0)) {
        throw "Performance run $run recorded no input latency samples; check the core STATS layout and presses."
    }
    if (-not $coreSeen) {
        Write-Warning "Run $run did not observe the core process; memory metrics are missing."
    }

    $samples += [pscustomobject]@{
        WallSeconds = $elapsed
        Fps = [double]$report.fps
        FirstFrameSeconds = [double]$report.firstFrameSeconds
        FrameTimeP50Ms = [double]$report.frameTimeP50Ms
        FrameTimeP95Ms = [double]$report.frameTimeP95Ms
        FrameTimeP99Ms = [double]$report.frameTimeP99Ms
        OnePercentLowFps = [double]$report.onePercentLowFps
        InputLatencySamples = if ($null -ne $report.inputLatencySamples) { [double]$report.inputLatencySamples } else { 0.0 }
        InputLatencyP50Ms = if ($null -ne $report.inputLatencyP50Ms) { [double]$report.inputLatencyP50Ms } else { [double]::NaN }
        InputLatencyP95Ms = if ($null -ne $report.inputLatencyP95Ms) { [double]$report.inputLatencyP95Ms } else { [double]::NaN }
        InputLatencyP99Ms = if ($null -ne $report.inputLatencyP99Ms) { [double]$report.inputLatencyP99Ms } else { [double]::NaN }
        InputLatencyMaxMs = if ($null -ne $report.inputLatencyMaxMs) { [double]$report.inputLatencyMaxMs } else { [double]::NaN }
        PeakWorkingSetMB = if ($coreSeen) { [Math]::Round($workingPeak / 1MB, 1) } else { [double]::NaN }
        PeakPrivateMemoryMB = if ($coreSeen) { [Math]::Round($privatePeak / 1MB, 1) } else { [double]::NaN }
        EndWorkingSetMB = if ($coreSeen) { [Math]::Round($workingEnd / 1MB, 1) } else { [double]::NaN }
        EndPrivateMemoryMB = if ($coreSeen) { [Math]::Round($privateEnd / 1MB, 1) } else { [double]::NaN }
    }
    $lastReport = $report
}

$metrics = [ordered]@{
    fps = Get-Median @($samples.Fps)
    frameTimeP50Ms = Get-Median @($samples.FrameTimeP50Ms)
    frameTimeP95Ms = Get-Median @($samples.FrameTimeP95Ms)
    frameTimeP99Ms = Get-Median @($samples.FrameTimeP99Ms)
    onePercentLowFps = Get-Median @($samples.OnePercentLowFps)
    firstFrameSeconds = Get-Median @($samples.FirstFrameSeconds)
    inputLatencySamples = Get-Median @($samples.InputLatencySamples)
    inputLatencyP50Ms = Get-Median @($samples.InputLatencyP50Ms)
    inputLatencyP95Ms = Get-Median @($samples.InputLatencyP95Ms)
    inputLatencyP99Ms = Get-Median @($samples.InputLatencyP99Ms)
    inputLatencyMaxMs = Get-Median @($samples.InputLatencyMaxMs)
    peakWorkingSetMB = Get-Median @($samples.PeakWorkingSetMB)
    peakPrivateMemoryMB = Get-Median @($samples.PeakPrivateMemoryMB)
    endWorkingSetMB = Get-Median @($samples.EndWorkingSetMB)
    endPrivateMemoryMB = Get-Median @($samples.EndPrivateMemoryMB)
}

$result = [ordered]@{
    generatedUtc = [DateTime]::UtcNow.ToString('o')
    runner = $RunnerName
    core = $Core
    hostName = $env:COMPUTERNAME
    scene = $SceneName
    discBytes = (Get-Item -LiteralPath $Disc).Length
    mode = 'guest-frames'
    guestFrames = $GuestFrames
    runs = $Runs
    press = [ordered]@{
        everyFrames = $PressEveryFrames
        startFrame = $PressStartFrame
        holdMs = $PressHoldMs
        pad = $PressPad
    }
    settings = [ordered]@{
        renderer = $lastReport.renderer
        surfaceScale = $lastReport.surfaceScale
        filtering = $lastReport.filtering
        presentationFilter = $lastReport.presentationFilter
        width = $lastReport.width
        height = $lastReport.height
        audio = $lastReport.audio
    }
    metrics = $metrics
}
$resultPath = Join-Path $WorkDir 'performance.json'
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $resultPath -Encoding utf8

Write-Output ("median: firstFrame={0:N2}s p50={1:N2}ms p95={2:N2}ms p99={3:N2}ms onePercentLow={4:N2}fps input p50={5:N2}ms p99={6:N2}ms ({7} samples) peakWorkingSet={8:N1}MB peakPrivate={9:N1}MB" -f `
    $metrics.firstFrameSeconds, $metrics.frameTimeP50Ms, $metrics.frameTimeP95Ms, $metrics.frameTimeP99Ms,
    $metrics.onePercentLowFps, $metrics.inputLatencyP50Ms, $metrics.inputLatencyP99Ms,
    $metrics.inputLatencySamples, $metrics.peakWorkingSetMB, $metrics.peakPrivateMemoryMB)

if ($UpdateBaseline) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $Baseline) | Out-Null
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Baseline -Encoding utf8
    Write-Output "baseline written to $Baseline"
    Write-Output 'RESULT: PASS'
    exit 0
}

if (-not (Test-Path -LiteralPath $Baseline)) {
    Write-Output "no baseline at $Baseline; run with -UpdateBaseline to record one"
    Write-Output 'RESULT: PASS'
    exit 0
}

$saved = Get-Content -LiteralPath $Baseline -Raw | ConvertFrom-Json
$failures = @()
function Compare-Rise([string]$name, [double]$before, [double]$after, [double]$limit) {
    if ([double]::IsNaN($before) -or [double]::IsNaN($after) -or $before -le 0) { return }
    $rise = (($after - $before) / $before) * 100.0
    Write-Output ("{0}: {1:N2} -> {2:N2} ({3:N2}% change, limit +{4:N2}%)" -f $name, $before, $after, $rise, $limit)
    if ($rise -gt $limit) {
        $script:failures += "$name rose $([Math]::Round($rise, 2))%"
    }
}
function Compare-Drop([string]$name, [double]$before, [double]$after, [double]$limit) {
    if ([double]::IsNaN($before) -or [double]::IsNaN($after) -or $before -le 0) { return }
    $drop = (($before - $after) / $before) * 100.0
    $change = (($after - $before) / $before) * 100.0
    Write-Output ("{0}: {1:N2} -> {2:N2} ({3:N2}% change, limit -{4:N2}%)" -f $name, $before, $after, $change, $limit)
    if ($drop -gt $limit) {
        $script:failures += "$name dropped $([Math]::Round($drop, 2))%"
    }
}

Compare-Rise 'frameTimeP50Ms' ([double]$saved.metrics.frameTimeP50Ms) $metrics.frameTimeP50Ms $MaxFrameTimeRegressionPercent
Compare-Rise 'frameTimeP99Ms' ([double]$saved.metrics.frameTimeP99Ms) $metrics.frameTimeP99Ms $MaxP99RegressionPercent
Compare-Drop 'onePercentLowFps' ([double]$saved.metrics.onePercentLowFps) $metrics.onePercentLowFps $MaxOnePercentLowRegressionPercent
Compare-Rise 'firstFrameSeconds' ([double]$saved.metrics.firstFrameSeconds) $metrics.firstFrameSeconds $MaxFirstFrameRegressionPercent
if ($metrics.inputLatencySamples -gt 0) {
    Compare-Rise 'inputLatencyP99Ms' ([double]$saved.metrics.inputLatencyP99Ms) $metrics.inputLatencyP99Ms $MaxInputLatencyRegressionPercent
}
Compare-Rise 'peakPrivateMemoryMB' ([double]$saved.metrics.peakPrivateMemoryMB) $metrics.peakPrivateMemoryMB $MaxMemoryRegressionPercent

if (-not $Keep) {
    Remove-Item (Join-Path $WorkDir 'performance-run*-stdout.txt') -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $WorkDir 'performance-run*-stderr.txt') -Force -ErrorAction SilentlyContinue
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Output "FAIL: $_" }
    Write-Output 'RESULT: FAIL'
    exit 1
}

Write-Output 'RESULT: PASS'
