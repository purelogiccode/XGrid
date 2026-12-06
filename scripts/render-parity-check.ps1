# Deterministic GL/Vulkan picture parity on a still test scene.
#
# frame-parity-check.ps1 uses a guest-frame limit, which is ideal for a title
# with a fixed still point. A test ISO can render a still 3D scene without
# flipping the guest display at all, so this check uses the snapshot harness's
# wall-clock boot instead: run OPENGL and VULKAN on the same sample, capture the
# pre-save picture with the core's own screenshot path and require the two PNGs
# to be byte-identical.
#
# Usage:
#   pwsh -File scripts/render-parity-check.ps1
#   pwsh -File scripts/render-parity-check.ps1 -Disc 'D:\Samples\scene.iso'
#   pwsh -File scripts/render-parity-check.ps1 -BootSeconds 12

param(
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [int]$BootSeconds = 8,
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/render-parity'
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

$hashes = @{}
# Run Vulkan first: on a hybrid display host, starting Vulkan immediately after
# an OpenGL core exits can leave the new device without a valid context. The
# order does not affect the picture comparison.
foreach ($renderer in @('VULKAN', 'OPENGL')) {
    $rendererWork = Join-Path $workRelative $renderer.ToLowerInvariant()
    & pwsh -File (Join-Path $PSScriptRoot 'snapshot-render-check.ps1') `
        -Renderer $renderer `
        -Disc $discPath `
        -BootSeconds $BootSeconds `
        -FirmwareDir $FirmwareDir `
        -Hdd $Hdd `
        -WorkDir $rendererWork
    if ($LASTEXITCODE -ne 0) {
        throw "The $renderer snapshot run failed."
    }

    # Give the GPU driver a moment to tear down the previous context before
    # the next renderer starts; a hybrid display/driver can otherwise drop the
    # new device during its first submission.
    Start-Sleep -Seconds 2

    $picture = Join-Path (Join-Path $work $renderer.ToLowerInvariant()) 'before.png'
    if (-not (Test-Path -LiteralPath $picture)) {
        throw "The $renderer run did not capture before.png."
    }

    $hashes[$renderer] = (Get-FileHash -LiteralPath $picture -Algorithm SHA256).Hash
}

Write-Output "scene: $([IO.Path]::GetFileName($discPath)) boot=${BootSeconds}s"
Write-Output "GL  sha256=$($hashes['OPENGL'])"
Write-Output "VK  sha256=$($hashes['VULKAN'])"

if ($hashes['OPENGL'] -eq $hashes['VULKAN']) {
    Write-Output 'PASS: the OpenGL and Vulkan captures are byte-identical'
    exit 0
}

Write-Output 'RESULT: FAIL (the OpenGL and Vulkan captures differ; compare the PNGs in the work folder)'
exit 1
