# Fixed-scene GL/Vulkan frame parity check.
#
# Runs the same guest-frame-limited scene twice, once with OpenGL and once with
# Vulkan, and asks the core to capture the last frame through its own screenshot
# path. Byte-identical PNGs pass immediately. Otherwise the picture diff must
# stay within the small tolerance below: per-channel mean, peak channel error
# and the share of pixels that differ by more than two levels. The scene must be
# static at -GuestFrames: choose a title screen or another still point, because
# an animated frame is a timing test, not a renderer comparison.
#
# The guest-frame limit pauses the core and steps one frame before capture, so
# both backends photograph the same guest frame instead of a host presentation
# rate. Screenshots are written by the core; the shell only reads their files.
# Tighten -MaxMeanDifference, -MaxPeakDifference or -MaxChangedPercent when a
# scene needs a stricter comparison than the defaults.
#
# Usage (from the repository root, after a Release build and a native core):
#   pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 600
#   pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 900 -Keep
#
# Requires firmware, an HDD image and a disc whose picture is still at the
# chosen guest frame. The dashboard can be used without -Disc when it is static
# on the host.
param(
    [string]$Disc = '',
    [long]$GuestFrames = 600,
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$Frontend = 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe',
    [string]$WorkDir = 'wt-data/frame-parity',
    [double]$MaxMeanDifference = 1.0,
    [int]$MaxPeakDifference = 2,
    [double]$MaxChangedPercent = 0.5,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if ($GuestFrames -lt 1 -or $GuestFrames -gt 100000000) {
    throw "GuestFrames must be from 1 to 100000000, not $GuestFrames"
}
if (-not (Test-Path $Frontend)) {
    throw "Missing frontend: $Frontend (build the solution in Release first)"
}
foreach ($file in @(
    (Join-Path $FirmwareDir 'Complex_4627.bin'),
    (Join-Path $FirmwareDir 'mcpx_1.0.bin'),
    (Join-Path $FirmwareDir 'eeprom.bin'),
    $Hdd)) {
    if (-not (Test-Path $file)) {
        throw "Missing $file"
    }
}
if ($Disc -and -not (Test-Path $Disc)) {
    throw "Missing disc image: $Disc"
}

$work = [System.IO.Path]::GetFullPath((Join-Path $root $WorkDir))
$rootFull = [System.IO.Path]::GetFullPath($root)
$workPrefix = $rootFull.TrimEnd([System.IO.Path]::DirectorySeparatorChar) +
    [System.IO.Path]::DirectorySeparatorChar
if (-not $work.StartsWith($workPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
    ([System.IO.Path]::GetRelativePath($rootFull, $work).Split(
        [System.IO.Path]::DirectorySeparatorChar).Count -lt 2)) {
    throw "WorkDir must be a dedicated folder inside the repository: $WorkDir"
}
if (-not $Keep) {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force $work | Out-Null
foreach ($dataName in @('data-gl', 'data-vk')) {
    Remove-Item (Join-Path $work $dataName) -Recurse -Force -ErrorAction SilentlyContinue
}

$firmware = (Resolve-Path $FirmwareDir).Path
$sourceHdd = (Resolve-Path $Hdd).Path
$discPath = if ($Disc) { (Resolve-Path $Disc).Path } else { '' }

function Copy-Hdd([string]$name) {
    $target = Join-Path $work $name
    Write-Host "copying the hard disk image to $target ..."
    Copy-Item $sourceHdd $target -Force
    return $target
}

function Invoke-Run([string]$renderer, [string]$hdd, [string]$screenshot,
                    [string]$summary, [string]$dataDir) {
    $arguments = @(
        '--headless',
        '--guest-frames', $GuestFrames.ToString([System.Globalization.CultureInfo]::InvariantCulture),
        '--bios', (Join-Path $firmware 'Complex_4627.bin'),
        '--mcpx', (Join-Path $firmware 'mcpx_1.0.bin'),
        '--eeprom', (Join-Path $firmware 'eeprom.bin'),
        '--hdd', $hdd,
        '--audio', 'none',
        '--renderer', $renderer,
        '--screenshot', $screenshot,
        '--summary', $summary,
        '--data-dir', $dataDir
    )
    if ($discPath) {
        $arguments += @('--disc', $discPath)
    }

    Write-Output "== $renderer run =="
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = (Resolve-Path $Frontend).Path
    $startInfo.WorkingDirectory = $root
    $startInfo.UseShellExecute = $false
    $startInfo.Environment['XGRID_DISABLE_STATISTICS'] = '1'
    $startInfo.Environment['XGRID_DISABLE_UPDATE_CHECK'] = '1'
    foreach ($argument in $arguments) {
        $startInfo.ArgumentList.Add([string]$argument)
    }

    $process = [System.Diagnostics.Process]::Start($startInfo)
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) {
        throw "The $renderer run failed with exit code $($process.ExitCode)"
    }
}

$glHdd = Copy-Hdd 'hdd-gl.qcow2'
$glPng = Join-Path $work 'gl.png'
$glJson = Join-Path $work 'gl.json'
Invoke-Run 'OPENGL' $glHdd $glPng $glJson (Join-Path $work 'data-gl')

$vkHdd = Copy-Hdd 'hdd-vk.qcow2'
$vkPng = Join-Path $work 'vk.png'
$vkJson = Join-Path $work 'vk.json'
Invoke-Run 'VULKAN' $vkHdd $vkPng $vkJson (Join-Path $work 'data-vk')

if (-not (Test-Path $glPng) -or -not (Test-Path $vkPng)) {
    Write-Output 'RESULT: FAIL (a run did not capture a screenshot)'
    exit 1
}

$glHash = (Get-FileHash $glPng -Algorithm SHA256).Hash
$vkHash = (Get-FileHash $vkPng -Algorithm SHA256).Hash
$glBytes = (Get-Item $glPng).Length
$vkBytes = (Get-Item $vkPng).Length
$glGuest = if (Test-Path $glJson) { (Get-Content $glJson -Raw | ConvertFrom-Json).guestFrames } else { $null }
$vkGuest = if (Test-Path $vkJson) { (Get-Content $vkJson -Raw | ConvertFrom-Json).guestFrames } else { $null }
Write-Output "GL  guestFrames=$glGuest sha256=$glHash bytes=$glBytes"
Write-Output "VK  guestFrames=$vkGuest sha256=$vkHash bytes=$vkBytes"

if ($glHash -eq $vkHash) {
    Write-Output "RESULT: PASS (identical picture at guest frame $GuestFrames)"
    exit 0
}

if (($null -ne $glGuest) -and ($null -ne $vkGuest) -and
    ([math]::Abs([long]$glGuest - [long]$vkGuest) -gt 1)) {
    Write-Output 'note: the guest frame counters differ; choose a still scene or a larger guest-frame limit'
}

Write-Output 'screenshots are not byte-identical; measuring the picture diff:'
if (-not (Get-Command python -ErrorAction SilentlyContinue)) {
    Write-Output 'RESULT: FAIL (screenshots differ and Python/Pillow is unavailable for the tolerance check)'
    exit 1
}

$diffLines = & python (Join-Path $root 'scripts/frame-diff.py') $glPng $vkPng 2>&1
$diffLines | ForEach-Object { Write-Output $_ }
$diffLine = $diffLines | Select-String -Pattern '^dmean=\(([0-9.]+),([0-9.]+),([0-9.]+)\) peak=([0-9]+) changed=([0-9.]+)%' |
    Select-Object -Last 1
if (-not $diffLine) {
    Write-Output 'RESULT: FAIL (could not parse the picture diff)'
    exit 1
}

$match = [regex]::Match(
    $diffLine.Line,
    '^dmean=\(([0-9.]+),([0-9.]+),([0-9.]+)\) peak=([0-9]+) changed=([0-9.]+)%')
$mean = @(
    [double]$match.Groups[1].Value,
    [double]$match.Groups[2].Value,
    [double]$match.Groups[3].Value)
$peak = [int]$match.Groups[4].Value
$changed = [double]$match.Groups[5].Value
$maxMean = ($mean | Measure-Object -Maximum).Maximum

$invariant = [System.Globalization.CultureInfo]::InvariantCulture
if ($maxMean -le $MaxMeanDifference -and
    $peak -le $MaxPeakDifference -and
    $changed -le $MaxChangedPercent) {
    Write-Output ([string]::Format(
        $invariant,
        'RESULT: PASS (within tolerance at guest frame {0}: mean <= {1}, peak {2}, changed {3}%)',
        $GuestFrames, $MaxMeanDifference, $MaxPeakDifference, $MaxChangedPercent))
    exit 0
}

Write-Output ([string]::Format(
    $invariant,
    'RESULT: FAIL (mean {0} > {1}, peak {2} > {3}, changed {4}% > {5}%)',
    $maxMean, $MaxMeanDifference, $peak, $MaxPeakDifference, $changed, $MaxChangedPercent))
exit 1
