# Fixed-scene GL/Vulkan frame parity check.
#
# Runs the same guest-frame-limited scene twice, once with OpenGL and once with
# Vulkan, and asks the core to capture the last frame through its own screenshot
# path. Byte-identical PNGs pass immediately. Otherwise the picture diff must
# stay within the small tolerance below: per-channel mean, peak channel error
# and the share of pixels that differ by more than two levels. The compared
# region must be static at -GuestFrames: choose a title screen or another still
# point, because an animated frame is a timing test, not a renderer comparison.
#
# The guest-frame limit pauses the core before capture, so both backends
# photograph a rendered guest frame rather than a host presentation-rate
# sample. Screenshots are written by the core; the shell only reads their files.
# A frame-limited run is capped by -TimeoutSeconds (default 600) so a scene
# that never flips fails instead of hanging forever.
#
# -PressFrames drives a scene that needs input, for example
# "27000:start,29000:a". Each value is <frame>:<button>[:<hold-ms>].
#
# -Crop L,T,R,B compares only a fractional region of the picture. Use it when a
# scene is still except for a timing-dependent overlay (the 4x4 Evo 2 title's
# blinking "Press START" prompt). The guest counters may differ with a crop;
# the compared pixels must still match within the tolerance. The anchor then
# records the crop and a pixel hash of the compared region, so it does not depend
# on the PNG encoder. OpenGL is the strict anchor; Vulkan is accepted within the
# cross-renderer tolerance.
#
# Tighten -MaxMeanDifference, -MaxPeakDifference or -MaxChangedPercent when a
# scene needs a stricter comparison than the defaults. When the two guest frame
# counters differ and the PNGs are not byte-identical, the scene moved between
# the captures; the check fails and asks for a still point instead of recording
# an animated frame as an anchor.
#
# Usage (from the repository root, after a Release build and a native core):
#   pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 600
#   pwsh -File scripts/frame-parity-check.ps1 -Disc 'D:\Games\Halo.iso' -GuestFrames 900 -Keep
#   pwsh -File scripts/frame-parity-check.ps1 -Disc '...' -GuestFrames 600 -UpdateAnchors
#   pwsh -File scripts/frame-parity-check.ps1 -Disc '...' -GuestFrames 28000 -Crop '0,0,1,0.72'
#
# With -UpdateAnchors the run records the per-backend SHA-256 in
# scripts/frame-parity-anchors.json for this scene and platform. A later run of
# the same scene fails if either renderer's picture changed, even when both
# backends changed together. Use -SkipAnchors on a different GPU/host, then
# record a new anchor there.
#
# Requires firmware, an HDD image and a disc whose picture is still at the
# chosen guest frame. The dashboard can be used without -Disc when it is static
# on the host.
param(
    [string]$Disc = '',
    [long]$GuestFrames = 600,
    [int]$TimeoutSeconds = 600,
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$Frontend = 'src/XGrid.Frontend.Avalonia/bin/Release/net11.0/XGrid.exe',
    [string]$WorkDir = 'wt-data/frame-parity',
    [double]$MaxMeanDifference = 1.0,
    [int]$MaxPeakDifference = 2,
    [double]$MaxChangedPercent = 0.5,
    [string]$Scene = '',
    [string]$PressFrames = '',
    [int]$PressHoldMs = 150,
    [int]$PressPad = -1,
    [string]$Crop = '',
    [string]$AnchorFile = 'scripts/frame-parity-anchors.json',
    [switch]$UpdateAnchors,
    [switch]$SkipAnchors,
    [switch]$ReuseExisting,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if ($GuestFrames -lt 1 -or $GuestFrames -gt 100000000) {
    throw "GuestFrames must be from 1 to 100000000, not $GuestFrames"
}
$cropActive = -not [string]::IsNullOrWhiteSpace($Crop)
if ($cropActive) {
    $cropParts = @($Crop.Split(',') |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_ })
    if ($cropParts.Count -ne 4) {
        throw "-Crop takes four fractions: left,top,right,bottom"
    }
    $cropValues = foreach ($part in $cropParts) {
        $value = 0.0
        if (-not [double]::TryParse(
                $part,
                [System.Globalization.NumberStyles]::Float,
                [System.Globalization.CultureInfo]::InvariantCulture,
                [ref]$value)) {
            throw "-Crop values must be numbers: $Crop"
        }
        $value
    }
    $cropValues = @($cropValues)
    if ($cropValues[0] -lt 0 -or $cropValues[1] -lt 0 -or
        $cropValues[2] -gt 1 -or $cropValues[3] -gt 1 -or
        $cropValues[0] -ge $cropValues[2] -or $cropValues[1] -ge $cropValues[3]) {
        throw "-Crop needs 0 <= left < right <= 1 and 0 <= top < bottom <= 1: $Crop"
    }
    $Crop = ($cropValues | ForEach-Object {
        $_.ToString('0.#####', [System.Globalization.CultureInfo]::InvariantCulture)
    }) -join ','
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
$reuse = $ReuseExisting -and
    (Test-Path (Join-Path $work 'gl.png')) -and
    (Test-Path (Join-Path $work 'vk.png'))
if (-not $Keep -and -not $reuse) {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force $work | Out-Null
if (-not $reuse) {
    foreach ($dataName in @('data-gl', 'data-vk')) {
        Remove-Item (Join-Path $work $dataName) -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$firmware = (Resolve-Path $FirmwareDir).Path
$sourceHdd = (Resolve-Path $Hdd).Path
$discPath = if ($Disc) { (Resolve-Path $Disc).Path } else { '' }

$platform = if ([System.OperatingSystem]::IsWindows()) { 'win' }
elseif ([System.OperatingSystem]::IsLinux()) { 'linux' }
elseif ([System.OperatingSystem]::IsMacOS()) { 'osx' }
else { 'unknown' }
$platform = $platform + '-' + [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$sceneId = if ($Scene) {
    $Scene
}
elseif ($discPath) {
    [System.IO.Path]::GetFileNameWithoutExtension($discPath) + '@' + $GuestFrames
}
else {
    'dashboard@' + $GuestFrames
}
$anchorPath = [System.IO.Path]::GetFullPath((Join-Path $root $AnchorFile))

$discName = if ($discPath) { [System.IO.Path]::GetFileName($discPath) } else { '' }
$discBytes = if ($discPath) { (Get-Item $discPath).Length } else { 0 }
$discHash = if ($discPath) { (Get-FileHash $discPath -Algorithm SHA256).Hash } else { '' }

function Read-Anchors {
    if (-not (Test-Path $anchorPath)) {
        return [pscustomobject]@{ version = 1; scenes = @() }
    }

    $document = Get-Content $anchorPath -Raw | ConvertFrom-Json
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

# Hashes the tightly packed RGB bytes of a fractional crop. System.Drawing is
# available on the Windows GPU host, so the check does not need Python.
function Get-CropPixelHash([string]$path, [double[]]$fractions) {
    Add-Type -AssemblyName System.Drawing
    $bitmap = [System.Drawing.Bitmap]::new($path)
    try {
        if ($bitmap.PixelFormat -ne [System.Drawing.Imaging.PixelFormat]::Format24bppRgb) {
            throw "The screenshot $path is $($bitmap.PixelFormat); expected 24bpp RGB."
        }

        $left = [int][Math]::Floor($bitmap.Width * $fractions[0])
        $top = [int][Math]::Floor($bitmap.Height * $fractions[1])
        $right = [int][Math]::Floor($bitmap.Width * $fractions[2])
        $bottom = [int][Math]::Floor($bitmap.Height * $fractions[3])
        $width = $right - $left
        $height = $bottom - $top
        if ($width -le 0 -or $height -le 0) {
            throw "The crop is empty: $Crop"
        }

        $rect = [System.Drawing.Rectangle]::new(0, 0, $bitmap.Width, $bitmap.Height)
        $data = $bitmap.LockBits(
            $rect,
            [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        try {
            $rowBytes = $width * 3
            $buffer = [byte[]]::new($rowBytes * $height)
            for ($row = 0; $row -lt $height; $row++) {
                $source = [IntPtr]::Add(
                    $data.Scan0,
                    (($top + $row) * $data.Stride) + ($left * 3))
                [System.Runtime.InteropServices.Marshal]::Copy(
                    $source, $buffer, $row * $rowBytes, $rowBytes)
            }
        }
        finally {
            $bitmap.UnlockBits($data)
        }

        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $hash = $sha.ComputeHash($buffer)
        }
        finally {
            $sha.Dispose()
        }

        return -join ($hash | ForEach-Object { $_.ToString('X2') })
    }
    finally {
        $bitmap.Dispose()
    }
}

# Measures the same crop without Python.
function Get-CropDiff([string]$first, [string]$second, [double[]]$fractions) {
    Add-Type -AssemblyName System.Drawing
    $a = [System.Drawing.Bitmap]::new($first)
    $b = [System.Drawing.Bitmap]::new($second)
    try {
        if ($a.Width -ne $b.Width -or $a.Height -ne $b.Height) {
            return 'size mismatch'
        }

        $left = [int][Math]::Floor($a.Width * $fractions[0])
        $top = [int][Math]::Floor($a.Height * $fractions[1])
        $right = [int][Math]::Floor($a.Width * $fractions[2])
        $bottom = [int][Math]::Floor($a.Height * $fractions[3])
        $width = $right - $left
        $height = $bottom - $top
        if ($width -le 0 -or $height -le 0) {
            return 'empty crop'
        }

        $rectA = [System.Drawing.Rectangle]::new(0, 0, $a.Width, $a.Height)
        $rectB = [System.Drawing.Rectangle]::new(0, 0, $b.Width, $b.Height)
        $dataA = $a.LockBits(
            $rectA, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $dataB = $b.LockBits(
            $rectB, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        try {
            $rowBytes = $width * 3
            $rowA = [byte[]]::new($rowBytes)
            $rowB = [byte[]]::new($rowBytes)
            [long]$sumR = 0
            [long]$sumG = 0
            [long]$sumB = 0
            [long]$changed = 0
            [int]$peak = 0
            $total = [long]$width * $height
            for ($y = 0; $y -lt $height; $y++) {
                $offsetA = [IntPtr]::Add(
                    $dataA.Scan0, (($top + $y) * $dataA.Stride) + ($left * 3))
                $offsetB = [IntPtr]::Add(
                    $dataB.Scan0, (($top + $y) * $dataB.Stride) + ($left * 3))
                [System.Runtime.InteropServices.Marshal]::Copy(
                    $offsetA, $rowA, 0, $rowBytes)
                [System.Runtime.InteropServices.Marshal]::Copy(
                    $offsetB, $rowB, 0, $rowBytes)
                for ($x = 0; $x -lt $rowBytes; $x += 3) {
                    $dbv = [Math]::Abs([int]$rowA[$x] - [int]$rowB[$x])
                    $dgv = [Math]::Abs([int]$rowA[$x + 1] - [int]$rowB[$x + 1])
                    $drv = [Math]::Abs([int]$rowA[$x + 2] - [int]$rowB[$x + 2])
                    $sumB += $dbv
                    $sumG += $dgv
                    $sumR += $drv
                    $value = [Math]::Max($drv, [Math]::Max($dgv, $dbv))
                    if ($value -gt $peak) {
                        $peak = $value
                    }
                    if ($value -gt 2) {
                        $changed++
                    }
                }
            }
        }
        finally {
            $a.UnlockBits($dataA)
            $b.UnlockBits($dataB)
        }
    }
    finally {
        $a.Dispose()
        $b.Dispose()
    }

    return [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        'dmean=({0:F2},{1:F2},{2:F2}) peak={3} changed={4:F2}%',
        $sumR / $total, $sumG / $total, $sumB / $total, $peak,
        $changed * 100.0 / $total)
}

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
        '--seconds', $TimeoutSeconds.ToString([System.Globalization.CultureInfo]::InvariantCulture),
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

    if ($PressFrames) {
        $arguments += @('--press-hold-ms', $PressHoldMs.ToString(
            [System.Globalization.CultureInfo]::InvariantCulture))
        if ($PressPad -ge 0) {
            $arguments += @('--press-pad', $PressPad.ToString(
                [System.Globalization.CultureInfo]::InvariantCulture))
        }
        foreach ($press in ($PressFrames -split ',' | Where-Object { $_ })) {
            $arguments += @('--press-frame', $press.Trim())
        }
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
        $detail = if (Test-Path $summary) {
            (Get-Content $summary -Raw | ConvertFrom-Json).stop
        } else {
            'no summary'
        }
        throw "The $renderer run failed with exit code $($process.ExitCode) (stop=$detail)."
    }
}

$glPng = Join-Path $work 'gl.png'
$glJson = Join-Path $work 'gl.json'
$vkPng = Join-Path $work 'vk.png'
$vkJson = Join-Path $work 'vk.json'
if ($reuse) {
    Write-Output 'reusing the existing run screenshots'
}
else {
    $glHdd = Copy-Hdd 'hdd-gl.qcow2'
    Invoke-Run 'OPENGL' $glHdd $glPng $glJson (Join-Path $work 'data-gl')

    $vkHdd = Copy-Hdd 'hdd-vk.qcow2'
    Invoke-Run 'VULKAN' $vkHdd $vkPng $vkJson (Join-Path $work 'data-vk')
}

if (-not (Test-Path $glPng) -or -not (Test-Path $vkPng)) {
    Write-Output 'RESULT: FAIL (a run did not capture a screenshot)'
    exit 1
}

$glFullHash = (Get-FileHash $glPng -Algorithm SHA256).Hash
$vkFullHash = (Get-FileHash $vkPng -Algorithm SHA256).Hash
$glGuest = if (Test-Path $glJson) { (Get-Content $glJson -Raw | ConvertFrom-Json).guestFrames } else { $null }
$vkGuest = if (Test-Path $vkJson) { (Get-Content $vkJson -Raw | ConvertFrom-Json).guestFrames } else { $null }

$glHash = $glFullHash
$vkHash = $vkFullHash
$glBytes = (Get-Item $glPng).Length
$vkBytes = (Get-Item $vkPng).Length
if ($cropActive) {
    $glHash = Get-CropPixelHash $glPng $cropValues
    $vkHash = Get-CropPixelHash $vkPng $cropValues
}

Write-Output "scene: $sceneId ($platform)"
if ($cropActive) {
    Write-Output "crop: $Crop"
    Write-Output "GL  guestFrames=$glGuest fullSha256=$glFullHash cropPixelSha256=$glHash bytes=$glBytes"
    Write-Output "VK  guestFrames=$vkGuest fullSha256=$vkFullHash cropPixelSha256=$vkHash bytes=$vkBytes"
}
else {
    Write-Output "GL  guestFrames=$glGuest sha256=$glHash bytes=$glBytes"
    Write-Output "VK  guestFrames=$vkGuest sha256=$vkHash bytes=$vkBytes"
}

if (($null -eq $glGuest) -or ($null -eq $vkGuest) -or
    ([long]$glGuest -lt $GuestFrames) -or ([long]$vkGuest -lt $GuestFrames)) {
    Write-Output "RESULT: FAIL (the guest frame limit was not reached; timeout=$TimeoutSeconds s, GL=$glGuest VK=$vkGuest expected=$GuestFrames; choose a scene that flips frames or increase -TimeoutSeconds)"
    exit 1
}

$parityOk = $false
$diffSummary = 'identical'
if ($glHash -eq $vkHash) {
    $parityOk = $true
}
else {
    if (($null -ne $glGuest) -and ($null -ne $vkGuest) -and
        ([long]$glGuest -ne [long]$vkGuest)) {
        if (-not $cropActive) {
            Write-Output "RESULT: FAIL (the guest frame counters differ: GL=$glGuest VK=$vkGuest; the scene moved between captures, so choose a still point or a -Crop region)"
            exit 1
        }

        Write-Output "note: the guest frame counters differ (GL=$glGuest VK=$vkGuest); comparing only $Crop"
    }

    Write-Output 'screenshots are not byte-identical; measuring the picture diff:'
    if (Get-Command python -ErrorAction SilentlyContinue) {
        $diffArguments = @($glPng, $vkPng)
        if ($cropActive) {
            $diffArguments += @('--crop', $Crop)
        }
        $diffLines = & python (Join-Path $root 'scripts/frame-diff.py') @diffArguments 2>&1
    }
    elseif ($cropActive) {
        try {
            $diffLines = @(Get-CropDiff $glPng $vkPng $cropValues)
        }
        catch {
            Write-Output "RESULT: FAIL (could not measure the cropped picture: $($_.Exception.Message))"
            exit 1
        }
    }
    else {
        Write-Output 'RESULT: FAIL (screenshots differ and no picture-diff tool is available)'
        exit 1
    }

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
            guestFrames = $GuestFrames
            renderers = [ordered]@{ OPENGL = $glHash; VULKAN = $vkHash }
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
        if ($cropActive) {
            $entry.crop = $Crop
            $entry.pixelHash = $true
        }

        $anchors.scenes = @($anchors.scenes | Where-Object {
            -not ([string]$_.scene -eq $sceneId -and [string]$_.platform -eq $platform)
        }) + [pscustomobject]$entry
        Save-Anchors $anchors
        Write-Output "anchor: recorded $sceneId on $platform"
    }
    elseif ($anchor) {
        $anchorCrop = if ($anchor.PSObject.Properties['crop']) {
            [string]$anchor.crop
        } else {
            ''
        }
        $anchorPixelHash = if ($anchor.PSObject.Properties['pixelHash']) {
            [bool]$anchor.pixelHash
        } else {
            $false
        }
        if ($anchorCrop -ne $Crop) {
            Write-Output "anchor: the recorded crop differs (recorded '$anchorCrop', got '$Crop')"
            $anchorMatched = $false
        }
        elseif ($cropActive -and -not $anchorPixelHash) {
            Write-Output 'anchor: the recorded crop predates the pixel hash; re-record it with -UpdateAnchors'
            $anchorMatched = $false
        }
        elseif ($anchor.discSha256 -and $discHash -and
            ([string]$anchor.discSha256 -ne $discHash)) {
            Write-Output "anchor: the disc differs from the recorded scene ($($anchor.discName))"
            $anchorMatched = $false
        }
        elseif ([string]$anchor.renderers.OPENGL -ne $glHash) {
            Write-Output "anchor: OPENGL changed (recorded $($anchor.renderers.OPENGL), got $glHash)"
            $anchorMatched = $false
        }
        elseif (-not $cropActive -and ([string]$anchor.renderers.VULKAN -ne $vkHash)) {
            Write-Output "anchor: VULKAN changed (recorded $($anchor.renderers.VULKAN), got $vkHash)"
            $anchorMatched = $false
        }
        else {
            if ($cropActive -and ([string]$anchor.renderers.VULKAN -ne $vkHash)) {
                Write-Output 'anchor: OPENGL matches; VULKAN differs, so the cross-renderer tolerance decides'
            }
            else {
                Write-Output "anchor: matches $($anchor.recordedUtc) on $platform"
            }
        }
    }
    else {
        Write-Output "anchor: none for $sceneId on $platform (record one with -UpdateAnchors)"
    }
}

if (-not $parityOk) {
    Write-Output "RESULT: FAIL ($diffSummary; mean > $MaxMeanDifference, peak > $MaxPeakDifference or changed > $MaxChangedPercent%)"
    exit 1
}

if (-not $anchorMatched) {
    Write-Output 'RESULT: FAIL (the picture changed from the recorded anchor)'
    exit 1
}

$regionText = if ($cropActive) { " in crop $Crop" } else { '' }
if ($diffSummary -eq 'identical') {
    Write-Output "RESULT: PASS (identical picture at guest frame $GuestFrames$regionText)"
}
else {
    Write-Output ([string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        'RESULT: PASS (within tolerance at guest frame {0}{1}: {2})',
        $GuestFrames, $regionText, $diffSummary))
}
exit 0

