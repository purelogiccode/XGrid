# Verify HDR presentation on an enabled HDR display.
#
# The core owns the swapchain, so a headless SDR screenshot cannot prove that
# HDR10 or scRGB reached the display. This check runs the same still scene once
# in SDR, once with HDR10 and once with scRGB, reads the core's swapchain log to
# require the requested HDR mode (not a silent fallback), and requires the
# core-owned screenshots to be byte-identical. Captures are tone-mapped to SDR
# before the HDR encode, so enabling HDR must not change the captured picture.
#
# Usage (Windows, after enabling Windows HDR for the game display):
#   pwsh -File scripts/hdr-presentation-check.ps1
#   pwsh -File scripts/hdr-presentation-check.ps1 -BootSeconds 12
#   pwsh -File scripts/hdr-presentation-check.ps1 -PaperWhiteNits 200 -PeakWhiteNits 1000
param(
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [int]$BootSeconds = 3,
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/hdr-presentation',
    [int]$PaperWhiteNits = 200,
    [int]$PeakWhiteNits = 1000
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $IsWindows) {
    throw 'HDR presentation is a Windows Vulkan path; run this check on the HDR host.'
}
if ($PaperWhiteNits -lt 100 -or $PeakWhiteNits -lt $PaperWhiteNits) {
    throw 'Use paper white >= 100 nits and peak white >= paper white.'
}

$discPath = if ([IO.Path]::IsPathRooted($Disc)) {
    $Disc
} else {
    Join-Path $root $Disc
}
if (-not (Test-Path -LiteralPath $discPath)) {
    throw "The test disc was not found: $discPath"
}

$work = if ([IO.Path]::IsPathRooted($WorkDir)) {
    $WorkDir
} else {
    Join-Path $root $WorkDir
}
New-Item -ItemType Directory -Force $work | Out-Null
$workRelative = [IO.Path]::GetRelativePath($root, $work)

$modes = @(
    [pscustomobject]@{ Name = 'sdr'; Code = 0; Formats = @() },
    [pscustomobject]@{ Name = 'hdr10'; Code = 1; Formats = @(62, 64) },
    [pscustomobject]@{ Name = 'scrg'; Code = 2; Formats = @(97) }
)
$results = @()

foreach ($mode in $modes) {
    $modeWork = Join-Path $workRelative $mode.Name
    Write-Output "== $($mode.Name) run =="
    # Let the driver release any previous swapchain before starting the next one.
    Start-Sleep -Seconds 3
    & pwsh -File (Join-Path $PSScriptRoot 'snapshot-render-check.ps1') `
        -Renderer VULKAN `
        -Disc $discPath `
        -BootSeconds $BootSeconds `
        -FirmwareDir $FirmwareDir `
        -Hdd $Hdd `
        -WorkDir $modeWork `
        -SkipSnapshot `
        -ShowWindow `
        -CoreConfig (
            "present.hdr-mode=$($mode.Code);" +
            "present.paper-white=$PaperWhiteNits;" +
            "present.peak-white=$PeakWhiteNits"
        )
    if ($LASTEXITCODE -ne 0) {
        throw "The $($mode.Name) snapshot run failed."
    }

    $stderr = Join-Path $work (Join-Path $mode.Name 'core.stderr.log')
    $swapchain = Select-String -Path $stderr `
        -Pattern '\[vk present\] swapchain .* hdr=(\d+)' |
        Select-Object -Last 1
    if (-not $swapchain) {
        throw "The $($mode.Name) run did not report a Vulkan swapchain."
    }
    $actualMode = [int]$swapchain.Matches[0].Groups[1].Value
    if ($actualMode -ne $mode.Code) {
        $tail = Get-Content $stderr -Tail 20 -ErrorAction SilentlyContinue
        throw ("The $($mode.Name) run selected HDR mode $actualMode, not " +
            "$($mode.Code).`n$($tail -join "`n")")
    }

    $formatMatch = [regex]::Match($swapchain.Line, 'format=(\d+)')
    if (-not $formatMatch.Success) {
        throw "The $($mode.Name) run did not report a swapchain format."
    }
    $actualFormat = [int]$formatMatch.Groups[1].Value
    if ($mode.Formats.Count -gt 0 -and $actualFormat -notin $mode.Formats) {
        throw ("The $($mode.Name) run selected swapchain format $actualFormat, " +
            "expected one of $($mode.Formats -join ', ').")
    }

    $picture = Join-Path $work (Join-Path $mode.Name 'before.png')
    if (-not (Test-Path -LiteralPath $picture)) {
        throw "The $($mode.Name) run did not capture before.png."
    }
    $results += [pscustomobject]@{
        Mode = $mode.Name
        Hdr = $actualMode
        Format = $actualFormat
        Swapchain = $swapchain.Line.Trim()
        Sha256 = (Get-FileHash -LiteralPath $picture -Algorithm SHA256).Hash
    }

    # Let the NVIDIA driver release the previous swapchain before the next mode.
    Start-Sleep -Seconds 2
}

$reference = $results[0].Sha256
$mismatch = @($results | Where-Object { $_.Sha256 -ne $reference })
foreach ($result in $results) {
    Write-Output ("{0,-6} hdr={1} format={2} sha256={3}" -f
        $result.Mode, $result.Hdr, $result.Format, $result.Sha256)
}
if ($mismatch.Count -gt 0) {
    Write-Output 'RESULT: FAIL (the SDR capture changed when HDR output was enabled)'
    exit 1
}

Write-Output 'RESULT: PASS (HDR10 and scRGB active; SDR captures byte-identical)'
exit 0
