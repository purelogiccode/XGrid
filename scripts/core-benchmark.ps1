# Fixed-workload core benchmark. Runs the shell's headless path, which uses the
# core's counters-only display sink, and records the median presented frame rate,
# 1% low and frame times over several runs. A saved baseline fails the check on a
# large regression.
#
# Usage:
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso'
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -Runs 5
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -UpdateBaseline
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -Baseline 'wt-data/core-benchmark/baseline.json'
#
# Requires a built core (scripts/build-native-xemu.ps1), a Release frontend and
# the development firmware/HDD. The HDD is copied once so runs do not share
# save data.
param(
    [Parameter(Mandatory = $true)]
    [string]$Disc,
    [int]$Frames = 600,
    [int]$Runs = 3,
    [double]$MaxFpsRegressionPercent = 5.0,
    [double]$MaxLowFpsRegressionPercent = 8.0,
    [double]$MaxFrameTimeRegressionPercent = 10.0,
    [string]$Baseline = '',
    [switch]$UpdateBaseline,
    [string]$WorkDir = '',
    [string]$Core = '',
    [string]$Frontend = '',
    [string]$Hdd = '',
    [string]$Bios = '',
    [string]$Mcpx = '',
    [string]$Eeprom = '',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    $WorkDir = Join-Path $root 'wt-data/core-benchmark'
}

if ([string]::IsNullOrWhiteSpace($Core)) { $Core = Join-Path $root 'xemu/dist/XGridCore.exe' }
if ([string]::IsNullOrWhiteSpace($Frontend)) {
    $Frontend = Join-Path $root 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe'
}
if ([string]::IsNullOrWhiteSpace($Bios)) { $Bios = Join-Path $root 'data/xemu/Complex_4627.bin' }
if ([string]::IsNullOrWhiteSpace($Mcpx)) { $Mcpx = Join-Path $root 'data/xemu/mcpx_1.0.bin' }
if ([string]::IsNullOrWhiteSpace($Eeprom)) { $Eeprom = Join-Path $root 'data/xemu/eeprom.bin' }
if ([string]::IsNullOrWhiteSpace($Baseline)) {
    $Baseline = Join-Path $WorkDir 'baseline.json'
}

foreach ($required in @($Core, $Frontend, $Bios, $Mcpx, $Eeprom)) {
    if (-not (Test-Path $required)) {
        throw "Missing $required. Build the core and the Release frontend first."
    }
}

if (-not (Test-Path $Disc)) {
    throw "Missing disc image $Disc"
}

if ([string]::IsNullOrWhiteSpace($Hdd)) {
    $sourceHdd = Join-Path $root 'data/xemu/xbox_hdd.qcow2'
    if (-not (Test-Path $sourceHdd)) {
        throw "Missing $sourceHdd; pass -Hdd or add the development HDD image."
    }

    $Hdd = Join-Path $WorkDir 'hdd.qcow2'
    New-Item -ItemType Directory -Force $WorkDir | Out-Null
    if (-not (Test-Path $Hdd)) {
        Write-Output "copying the hard disk image to $Hdd ..."
        Copy-Item $sourceHdd $Hdd -Force
    }
}
elseif (-not (Test-Path $Hdd)) {
    throw "Missing hard disk image $Hdd"
}

New-Item -ItemType Directory -Force $WorkDir | Out-Null
$dataDir = Join-Path $WorkDir 'data'
New-Item -ItemType Directory -Force $dataDir | Out-Null

function Quote([string]$value) { return '"' + $value + '"' }

$samples = @()
for ($run = 1; $run -le $Runs; $run++) {
    $summary = Join-Path $WorkDir ("benchmark-run{0}.json" -f $run)
    $stdout = Join-Path $WorkDir ("benchmark-run{0}-stdout.txt" -f $run)
    $stderr = Join-Path $WorkDir ("benchmark-run{0}-stderr.txt" -f $run)

    $arguments = @(
        '--benchmark',
        '--frames', $Frames,
        '--summary', (Quote $summary),
        '--data-dir', (Quote $dataDir),
        '--core', (Quote $Core),
        '--bios', (Quote $Bios),
        '--mcpx', (Quote $Mcpx),
        '--eeprom', (Quote $Eeprom),
        '--hdd', (Quote $Hdd),
        '--disc', (Quote $Disc)
    )

    Write-Output ("run {0}/{1}: {2} frames" -f $run, $Runs, $Frames)
    $process = Start-Process -FilePath $Frontend -ArgumentList $arguments -Wait -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr

    if ($process.ExitCode -ne 0 -or -not (Test-Path $summary)) {
        Get-Content $stderr -ErrorAction SilentlyContinue | Select-Object -Last 20 | Write-Output
        throw "Benchmark run $run failed with exit code $($process.ExitCode)."
    }

    $report = Get-Content $summary -Raw | ConvertFrom-Json
    if ($report.result -ne 0 -or $report.frames -le 0) {
        throw "Benchmark run $run produced no frames (result $($report.result))."
    }

    $samples += [pscustomobject]@{
        Fps = [double]$report.fps
        FrameTimeP50Ms = [double]$report.frameTimeP50Ms
        FrameTimeP95Ms = [double]$report.frameTimeP95Ms
        FrameTimeP99Ms = [double]$report.frameTimeP99Ms
        OnePercentLowFps = [double]$report.onePercentLowFps
        FirstFrameSeconds = [double]$report.firstFrameSeconds
    }
}

function Get-Median([double[]]$values) {
    $sorted = @($values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if (($sorted.Count % 2) -eq 1) {
        return $sorted[$middle]
    }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2.0
}

$metrics = [ordered]@{
    fps = Get-Median @($samples.Fps)
    frameTimeP50Ms = Get-Median @($samples.FrameTimeP50Ms)
    frameTimeP95Ms = Get-Median @($samples.FrameTimeP95Ms)
    frameTimeP99Ms = Get-Median @($samples.FrameTimeP99Ms)
    onePercentLowFps = Get-Median @($samples.OnePercentLowFps)
    firstFrameSeconds = Get-Median @($samples.FirstFrameSeconds)
}

$result = [ordered]@{
    generatedUtc = (Get-Date).ToUniversalTime().ToString('o')
    disc = $Disc
    frames = $Frames
    runs = $Runs
    metrics = $metrics
}
$resultPath = Join-Path $WorkDir 'last.json'
$result | ConvertTo-Json -Depth 4 | Set-Content -Path $resultPath -Encoding utf8

Write-Output ("median: fps={0:N2} p50={1:N2}ms p95={2:N2}ms p99={3:N2}ms onePercentLow={4:N2}fps firstFrame={5:N2}s" -f `
    $metrics.fps, $metrics.frameTimeP50Ms, $metrics.frameTimeP95Ms, $metrics.frameTimeP99Ms, `
    $metrics.onePercentLowFps, $metrics.firstFrameSeconds)

if ($UpdateBaseline) {
    $result | ConvertTo-Json -Depth 4 | Set-Content -Path $Baseline -Encoding utf8
    Write-Output "baseline written to $Baseline"
    Write-Output 'RESULT: PASS'
    exit 0
}

if (-not (Test-Path $Baseline)) {
    Write-Output "no baseline at $Baseline; run with -UpdateBaseline to record one"
    Write-Output 'RESULT: PASS'
    exit 0
}

$saved = Get-Content $Baseline -Raw | ConvertFrom-Json
$failures = @()
foreach ($name in @('fps', 'onePercentLowFps')) {
    $before = [double]$saved.metrics.$name
    $after = [double]$metrics[$name]
    if ($before -le 0) { continue }
    $drop = (($before - $after) / $before) * 100.0
    $limit = if ($name -eq 'fps') { $MaxFpsRegressionPercent } else { $MaxLowFpsRegressionPercent }
    Write-Output ("{0}: {1:N2} -> {2:N2} ({3:N2}% change, limit -{4:N2}%)" -f `
        $name, $before, $after, (($after - $before) / $before) * 100.0, $limit)
    if ($drop -gt $limit) {
        $failures += "$name dropped $([Math]::Round($drop, 2))%"
    }
}

$beforeP50 = [double]$saved.metrics.frameTimeP50Ms
$afterP50 = [double]$metrics.frameTimeP50Ms
if ($beforeP50 -gt 0) {
    $rise = (($afterP50 - $beforeP50) / $beforeP50) * 100.0
    Write-Output ("frameTimeP50Ms: {0:N2} -> {1:N2} ({2:N2}% change, limit +{3:N2}%)" -f `
        $beforeP50, $afterP50, $rise, $MaxFrameTimeRegressionPercent)
    if ($rise -gt $MaxFrameTimeRegressionPercent) {
        $failures += "p50 frame time rose $([Math]::Round($rise, 2))%"
    }
}

if (-not $Keep) {
    Remove-Item (Join-Path $WorkDir 'benchmark-run*-stdout.txt') -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $WorkDir 'benchmark-run*-stderr.txt') -Force -ErrorAction SilentlyContinue
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Output "FAIL: $_" }
    Write-Output 'RESULT: FAIL'
    exit 1
}

Write-Output 'RESULT: PASS'
