# Deterministic GL/Vulkan picture parity on a still test scene.
#
# frame-parity-check.ps1 uses a guest-frame limit, which is ideal for a title
# with a fixed still point. A test ISO can render a still 3D scene without
# flipping the guest display at all, so this check uses the snapshot harness's
# wall-clock boot instead: run OPENGL and VULKAN on the same sample, capture the
# pre-save picture with the core's own screenshot path and require the two PNGs
# to be byte-identical or within a small tolerance for host-specific rounding.
# OpenGL is the strict anchor; Vulkan is accepted within the cross-renderer
# tolerance.
#
# Usage:
#   pwsh -File scripts/render-parity-check.ps1
#   pwsh -File scripts/render-parity-check.ps1 -Disc 'D:\Samples\scene.iso'
#   pwsh -File scripts/render-parity-check.ps1 -BootSeconds 12
#   pwsh -File scripts/render-parity-check.ps1 -UpdateAnchors
#   pwsh -File scripts/render-parity-check.ps1 -ReuseExisting -WorkDir wt-data/render-parity
#   pwsh -File scripts/render-parity-check.ps1 -SkipSnapshot   # renderer picture only
#
# With -UpdateAnchors the run records the per-backend SHA-256 in
# scripts/render-parity-anchors.json for this scene and platform. A later run of
# the same scene fails if either renderer's picture changed, even when both
# backends changed together. Use -SkipAnchors on a different GPU/host, then
# record a new anchor there.

param(
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [int]$BootSeconds = 8,
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/render-parity',
    [string]$Scene = '',
    [double]$MaxMeanDifference = 1.0,
    [int]$MaxPeakDifference = 4,
    [double]$MaxChangedPercent = 0.05,
    [string]$AnchorFile = 'scripts/render-parity-anchors.json',
    [switch]$UpdateAnchors,
    [switch]$SkipAnchors,
    [switch]$ReuseExisting,
    [switch]$SkipSnapshot,
    [switch]$ShowWindow
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$discPath = if ([IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
if (-not (Test-Path -LiteralPath $discPath)) {
    throw "The test disc was not found: $discPath"
}
if ($BootSeconds -lt 1) {
    throw 'BootSeconds must be positive.'
}

$work = if ([IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
New-Item -ItemType Directory -Force $work | Out-Null
$workRelative = [IO.Path]::GetRelativePath($root, $work)

$anchorPath = [IO.Path]::GetFullPath((Join-Path $root $AnchorFile))
$platform = if ([System.OperatingSystem]::IsWindows()) { 'win' }
elseif ([System.OperatingSystem]::IsLinux()) { 'linux' }
elseif ([System.OperatingSystem]::IsMacOS()) { 'osx' }
else { 'unknown' }
$platform = $platform + '-' + [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$sceneId = if ($Scene) {
    $Scene
}
else {
    [IO.Path]::GetFileNameWithoutExtension($discPath) + "@${BootSeconds}s"
}
$discName = [IO.Path]::GetFileName($discPath)
$discBytes = (Get-Item -LiteralPath $discPath).Length
$discHash = (Get-FileHash -LiteralPath $discPath -Algorithm SHA256).Hash
$pwshPath = (Get-Process -Id $PID).Path
. (Join-Path $PSScriptRoot 'frame-compare.ps1')

function Read-Anchors {
    if (-not (Test-Path -LiteralPath $anchorPath)) {
        return [pscustomobject]@{ version = 1; scenes = @() }
    }

    $document = Get-Content -LiteralPath $anchorPath -Raw | ConvertFrom-Json
    if ($null -eq $document.scenes) {
        $document | Add-Member -NotePropertyName scenes -NotePropertyValue @()
    }
    return $document
}

function Find-Anchor($document, [string]$scene, [string]$targetPlatform) {
    foreach ($entry in $document.scenes) {
        if ([string]$entry.scene -eq $scene -and [string]$entry.platform -eq $targetPlatform) {
            return $entry
        }
    }
    return $null
}

function Save-Anchors($document) {
    $parent = Split-Path -Parent $anchorPath
    if ($parent) {
        New-Item -ItemType Directory -Force $parent | Out-Null
    }

    # Keep the tracked file LF-only so an update on Windows does not produce a
    # whole-file line-ending diff.
    $json = $document | ConvertTo-Json -Depth 8
    $json = $json.Replace("`r`n", "`n")
    if (-not $json.EndsWith("`n")) {
        $json += "`n"
    }
    [System.IO.File]::WriteAllText(
        $anchorPath, $json, [System.Text.UTF8Encoding]::new($false))
}

$hashes = @{}
# Run Vulkan first: on a hybrid display host, starting Vulkan immediately after
# an OpenGL core exits can leave the new device without a valid context. The
# order does not affect the picture comparison.
foreach ($renderer in @('VULKAN', 'OPENGL')) {
    $rendererWork = Join-Path $workRelative $renderer.ToLowerInvariant()
    if (-not $ReuseExisting) {
        $snapshotArguments = @(
            '-Renderer', $renderer,
            '-Disc', $discPath,
            '-BootSeconds', $BootSeconds,
            '-FirmwareDir', $FirmwareDir,
            '-Hdd', $Hdd,
            '-WorkDir', $rendererWork
        )
        if ($ShowWindow) {
            $snapshotArguments += '-ShowWindow'
        }
        if ($SkipSnapshot) {
            $snapshotArguments += '-SkipSnapshot'
        }
        & $pwshPath -File (Join-Path $PSScriptRoot 'snapshot-render-check.ps1') @snapshotArguments
        if ($LASTEXITCODE -ne 0) {
            throw "The $renderer snapshot run failed."
        }

        # Give the GPU driver a moment to tear down the previous context before
        # the next renderer starts; a hybrid display/driver can otherwise drop the
        # new device during its first submission.
        Start-Sleep -Seconds 2
    }

    $picture = Join-Path (Join-Path $work $renderer.ToLowerInvariant()) 'before.png'
    if (-not (Test-Path -LiteralPath $picture)) {
        throw "The $renderer run did not capture before.png."
    }

    $hashes[$renderer] = (Get-FileHash -LiteralPath $picture -Algorithm SHA256).Hash
}
if ($ReuseExisting) {
    Write-Output 'reusing the existing still captures'
}

Write-Output "scene: $sceneId ($platform) boot=${BootSeconds}s"
Write-Output "GL  sha256=$($hashes['OPENGL'])"
Write-Output "VK  sha256=$($hashes['VULKAN'])"

$parityOk = $hashes['OPENGL'] -eq $hashes['VULKAN']
$diffSummary = 'identical'
if (-not $parityOk) {
    $glPicture = Join-Path (Join-Path $work 'opengl') 'before.png'
    $vkPicture = Join-Path (Join-Path $work 'vulkan') 'before.png'
    Write-Output 'screenshots are not byte-identical; measuring the picture diff:'
    try {
        $diffLine = Get-CropDiff $glPicture $vkPicture @(0.0, 0.0, 1.0, 1.0)
    }
    catch {
        Write-Output "RESULT: FAIL (could not measure the still picture diff: $($_.Exception.Message))"
        exit 1
    }

    Write-Output $diffLine
    $diffMatch = [regex]::Match(
        $diffLine,
        '^dmean=\(([0-9.]+),([0-9.]+),([0-9.]+)\) peak=([0-9]+) changed=([0-9.]+)%')
    if (-not $diffMatch.Success) {
        Write-Output 'RESULT: FAIL (could not parse the still picture diff)'
        exit 1
    }

    $mean = @(
        [double]$diffMatch.Groups[1].Value,
        [double]$diffMatch.Groups[2].Value,
        [double]$diffMatch.Groups[3].Value)
    $peak = [int]$diffMatch.Groups[4].Value
    $changed = [double]$diffMatch.Groups[5].Value
    $maxMean = ($mean | Measure-Object -Maximum).Maximum
    $diffSummary = [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        'mean {0:F2}, peak {1}, changed {2:F2}%', $maxMean, $peak, $changed)
    $parityOk = $maxMean -le $MaxMeanDifference -and
        $peak -le $MaxPeakDifference -and
        $changed -le $MaxChangedPercent
}

$anchorMatched = $true
if (-not $SkipAnchors) {
    $anchors = Read-Anchors
    $anchor = Find-Anchor $anchors $sceneId $platform
    if ($UpdateAnchors) {
        if (-not $parityOk) {
            Write-Output 'RESULT: FAIL (not recording an anchor because the backends disagree)'
            exit 1
        }

        $entry = [ordered]@{
            scene = $sceneId
            platform = $platform
            bootSeconds = $BootSeconds
            renderers = [ordered]@{
                OPENGL = $hashes['OPENGL']
                VULKAN = $hashes['VULKAN']
            }
            discName = $discName
            discBytes = $discBytes
            discSha256 = $discHash
            tolerance = [ordered]@{
                maxMeanDifference = $MaxMeanDifference
                maxPeakDifference = $MaxPeakDifference
                maxChangedPercent = $MaxChangedPercent
            }
            recordedUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
        }
        $anchors.scenes = @($anchors.scenes | Where-Object {
            -not ([string]$_.scene -eq $sceneId -and [string]$_.platform -eq $platform)
        }) + [pscustomobject]$entry
        Save-Anchors $anchors
        Write-Output "anchor: recorded $sceneId on $platform"
    }
    elseif ($anchor) {
        if ($anchor.discSha256 -and $discHash -and
            ([string]$anchor.discSha256 -ne $discHash)) {
            Write-Output "anchor: the disc differs from the recorded scene ($($anchor.discName))"
            $anchorMatched = $false
        }
        elseif ([string]$anchor.renderers.OPENGL -ne $hashes['OPENGL']) {
            Write-Output "anchor: OPENGL changed (recorded $($anchor.renderers.OPENGL), got $($hashes['OPENGL']))"
            $anchorMatched = $false
        }
        elseif ([string]$anchor.renderers.VULKAN -ne $hashes['VULKAN']) {
            if ($parityOk) {
                Write-Output 'anchor: OPENGL matches; VULKAN differs, so the cross-renderer tolerance decides'
            }
            else {
                Write-Output "anchor: VULKAN changed (recorded $($anchor.renderers.VULKAN), got $($hashes['VULKAN']))"
                $anchorMatched = $false
            }
        }
        else {
            Write-Output "anchor: matches $($anchor.recordedUtc) on $platform"
        }
    }
    else {
        Write-Output "anchor: none for $sceneId on $platform (record one with -UpdateAnchors)"
    }
}

if (-not $parityOk) {
    Write-Output "RESULT: FAIL (the OpenGL and Vulkan captures differ beyond the tolerance: $diffSummary)"
    exit 1
}

if (-not $anchorMatched) {
    Write-Output 'RESULT: FAIL (the picture changed from the recorded anchor)'
    exit 1
}

if ($diffSummary -eq 'identical') {
    Write-Output 'PASS: the OpenGL and Vulkan captures are byte-identical'
}
else {
    Write-Output "PASS: the OpenGL and Vulkan captures are within the tolerance ($diffSummary)"
}
exit 0
