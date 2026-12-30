# Fixed-workload core benchmark. Runs the shell's headless path, which uses the
# core's counters-only display sink, and records the median presented frame rate,
# 1% low and frame times over several runs. A saved baseline fails the check on a
# large regression.
#
# -GuestFrames stops on a fixed number of guest flips instead of presented
# frames. It is the preferred mode for a scene comparison: the measured guest
# frame times come from the same amount of emulated work on every run, and the
# gate ignores the boot-dominated wall-clock rate.
#
# Usage:
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso'
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -Runs 5
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 900
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -UpdateBaseline
#   pwsh -File scripts/core-benchmark.ps1 -Disc 'D:\Games\Halo.iso' -Baseline 'benchmarks/core-benchmark/win-x64.json'
#   pwsh -File scripts/core-benchmark.ps1 -Core core/dist/xgrid2/XGridCore2.exe -Disc 'data/test-samples/corpus/xgu-distance_fog_ffp.iso' -GuestFrames 900
#
# Requires a built core (scripts/build-native-xemu.ps1), a Release frontend and,
# for the primary xgrid core, the development firmware/HDD. The HDD is copied
# once so runs do not share save data. A secondary xbased manifest (`core:
# xbased`) needs only the frontend, Core2 and a disc/game folder; firmware and
# HDD arguments are omitted.
param(
    [Parameter(Mandatory = $true)]
    [string]$Disc,
    [int]$Frames = 600,
    [int]$GuestFrames = 0,
    [int]$Runs = 3,
    [double]$MaxFpsRegressionPercent = 5.0,
    [double]$MaxLowFpsRegressionPercent = 8.0,
    [double]$MaxFrameTimeRegressionPercent = 10.0,
    [double]$MaxGuestLowFpsRegressionPercent = 15.0,
    [double]$MaxGuestFrameTimeRegressionPercent = 15.0,
    [double]$MaxGuestP99RegressionPercent = 15.0,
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
    $WorkDir = Join-Path $root 'wt-data/core-benchmark'
}

if ([string]::IsNullOrWhiteSpace($Core)) { $Core = Join-Path $root 'core/dist/XGridCore.exe' }
if ([string]::IsNullOrWhiteSpace($Frontend)) {
    $Frontend = Join-Path $root 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe'
}
if (-not [string]::IsNullOrWhiteSpace($FirmwareDir)) {
    if ([string]::IsNullOrWhiteSpace($Bios)) {
        $Bios = Join-Path $FirmwareDir 'Complex_4627.bin'
    }
    if ([string]::IsNullOrWhiteSpace($Mcpx)) {
        $Mcpx = Join-Path $FirmwareDir 'mcpx_1.0.bin'
    }
    if ([string]::IsNullOrWhiteSpace($Eeprom)) {
        $Eeprom = Join-Path $FirmwareDir 'eeprom.bin'
    }
}
if ([string]::IsNullOrWhiteSpace($Bios)) { $Bios = Join-Path $root 'data/xemu/Complex_4627.bin' }
if ([string]::IsNullOrWhiteSpace($Mcpx)) { $Mcpx = Join-Path $root 'data/xemu/mcpx_1.0.bin' }
if ([string]::IsNullOrWhiteSpace($Eeprom)) { $Eeprom = Join-Path $root 'data/xemu/eeprom.bin' }
if ([string]::IsNullOrWhiteSpace($Baseline)) {
    $Baseline = Join-Path $WorkDir 'baseline.json'
}

$coreManifestPath = Join-Path (Split-Path -Parent $Core) 'xgrid-core.json'
$isXBased = $false
if (Test-Path $coreManifestPath) {
    try {
        $coreManifest = Get-Content $coreManifestPath -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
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
    if (-not (Test-Path $requiredPath)) {
        throw "Missing $requiredPath. Build the core and the Release frontend first."
    }
}

if (-not (Test-Path $Disc)) {
    throw "Missing disc image $Disc"
}

if (-not $isXBased) {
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
}

New-Item -ItemType Directory -Force $WorkDir | Out-Null
$dataDir = Join-Path $WorkDir 'data'
New-Item -ItemType Directory -Force $dataDir | Out-Null

function Quote([string]$value) { return '"' + $value + '"' }

$samples = @()
$useGuestFrames = $GuestFrames -gt 0
for ($run = 1; $run -le $Runs; $run++) {
    $summary = Join-Path $WorkDir ("benchmark-run{0}.json" -f $run)
    $stdout = Join-Path $WorkDir ("benchmark-run{0}-stdout.txt" -f $run)
    $stderr = Join-Path $WorkDir ("benchmark-run{0}-stderr.txt" -f $run)

    $limitArguments = if ($useGuestFrames) {
        @('--guest-frames', $GuestFrames)
    } else {
        @('--frames', $Frames)
    }

    $arguments = @(
        '--benchmark'
    ) + $limitArguments + @(
        '--summary', (Quote $summary),
        '--data-dir', (Quote $dataDir),
        '--core', (Quote $Core)
    )
    if (-not $isXBased) {
        $arguments += @(
            '--bios', (Quote $Bios),
            '--mcpx', (Quote $Mcpx),
            '--eeprom', (Quote $Eeprom),
            '--hdd', (Quote $Hdd)
        )
    }
    $arguments += @('--disc', (Quote $Disc))

    $limitText = if ($useGuestFrames) { "$GuestFrames guest frames" } else { "$Frames presented frames" }
    Write-Output ("run {0}/{1}: {2}" -f $run, $Runs, $limitText)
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

    if ($run -eq 1) {
        $sceneReport = $report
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

if ([string]::IsNullOrWhiteSpace($RunnerName)) {
    $platform = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
    $architecture = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
        'X64' { 'x64' }
        'Arm64' { 'arm64' }
        default { $_.ToString().ToLowerInvariant() }
    }
    $RunnerName = "$platform-$architecture"
}

if ([string]::IsNullOrWhiteSpace($SceneName)) {
    $SceneName = [System.IO.Path]::GetFileName($Disc)
}

$discBytes = (Get-Item $Disc).Length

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
    runner = $RunnerName
    hostName = $env:COMPUTERNAME
    scene = $SceneName
    discBytes = $discBytes
    mode = if ($useGuestFrames) { 'guest-frames' } else { 'presented-frames' }
    frames = if ($useGuestFrames) { 0 } else { $Frames }
    guestFrames = if ($useGuestFrames) { $GuestFrames } else { 0 }
    runs = $Runs
    settings = [ordered]@{
        renderer = $sceneReport.renderer
        surfaceScale = $sceneReport.surfaceScale
        filtering = $sceneReport.filtering
        presentationFilter = $sceneReport.presentationFilter
        width = $sceneReport.width
        height = $sceneReport.height
        audio = $sceneReport.audio
    }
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
if ($useGuestFrames) {
    # Wall-clock fps is not comparable when the run stops on a guest-frame
    # count: boot time and presentation pace dominate it. Gate the guest frame
    # times and the p99-derived 1% low instead.
    foreach ($name in @('onePercentLowFps')) {
        $before = [double]$saved.metrics.$name
        $after = [double]$metrics[$name]
        if ($before -le 0) { continue }
        $drop = (($before - $after) / $before) * 100.0
        $change = (($after - $before) / $before) * 100.0
        Write-Output ("{0}: {1:N2} -> {2:N2} ({3:N2}% change, limit -{4:N2}%)" -f `
            $name, $before, $after, $change, $MaxGuestLowFpsRegressionPercent)
        if ($drop -gt $MaxGuestLowFpsRegressionPercent) {
            $failures += "$name dropped $([Math]::Round($drop, 2))%"
        }
    }

    foreach ($name in @('frameTimeP50Ms', 'frameTimeP99Ms')) {
        $before = [double]$saved.metrics.$name
        $after = [double]$metrics[$name]
        if ($before -le 0) { continue }
        $rise = (($after - $before) / $before) * 100.0
        $limit = if ($name -eq 'frameTimeP99Ms') { $MaxGuestP99RegressionPercent } else { $MaxGuestFrameTimeRegressionPercent }
        Write-Output ("{0}: {1:N2} -> {2:N2} ({3:N2}% change, limit +{4:N2}%)" -f `
            $name, $before, $after, $rise, $limit)
        if ($rise -gt $limit) {
            $failures += "$name rose $([Math]::Round($rise, 2))%"
        }
    }
} else {
    foreach ($name in @('fps', 'onePercentLowFps')) {
        $before = [double]$saved.metrics.$name
        $after = [double]$metrics[$name]
        if ($before -le 0) { continue }
        $drop = (($before - $after) / $before) * 100.0
        $limit = if ($name -eq 'fps') { $MaxFpsRegressionPercent } else { $MaxLowFpsRegressionPercent }
        $change = (($after - $before) / $before) * 100.0
        Write-Output ("{0}: {1:N2} -> {2:N2} ({3:N2}% change, limit -{4:N2}%)" -f `
            $name, $before, $after, $change, $limit)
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
