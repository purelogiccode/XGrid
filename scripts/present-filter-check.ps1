# present-filter-check.ps1 - verify every core presentation filter draws a picture.
#
# The shell never sees a frame; every filter runs in the core's final blit.
# This check launches the packaged core headlessly once per renderer/filter,
# captures the core-owned screenshot and requires the result to contain visible
# pixels. A filter that renders black (for example a broken FSR intermediate
# target) fails the check.
#
# Usage (from the repository root, after packaging or after building the
# native core into the test bundle):
#   pwsh -File scripts/present-filter-check.ps1
#   pwsh -File scripts/present-filter-check.ps1 -Renderers OPENGL
#   pwsh -File scripts/present-filter-check.ps1 -Filters fsr,nearest -Keep
#
# Disc, firmware and HDD data stay local; nothing is committed.

param(
    [string]$CoreRoot = "src\XGrid.Frontend.Avalonia\bin\Release\XGrid-win-x64",
    [string]$DataRoot = "wt-data\present-filter-check",
    [string]$FirmwareRoot = "data\xemu",
    [string]$Disc = "E:\Microsoft Xbox\4x4 Evo 2 (USA).chd",
    [string[]]$Renderers = @("OPENGL", "VULKAN"),
    [string[]]$Filters = @(
        "nearest", "bilinear", "scanline", "crt", "sharp-bilinear",
        "crt-curved", "bicubic", "lanczos", "scale2x", "crt-slot",
        "crt-shadow", "cas", "fsr"),
    [int]$GuestFrames = 300,
    [int]$TimeoutSeconds = 600,
    [double]$MinimumBrightFraction = 0.002,
    [int]$MinimumMaximumLuma = 64,
    [switch]$Keep
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# `pwsh -File` can deliver an array parameter as one comma-separated string.
$Renderers = @($Renderers | ForEach-Object { $_ -split ',' } |
    Where-Object { $_ } | ForEach-Object { $_.Trim().ToUpperInvariant() })
$Filters = @($Filters | ForEach-Object { $_ -split ',' } |
    Where-Object { $_ } | ForEach-Object { $_.Trim().ToLowerInvariant() })
foreach ($renderer in $Renderers) {
    if ($renderer -notin @("OPENGL", "VULKAN")) {
        Write-Error "Unknown renderer '$renderer'. Use OPENGL or VULKAN."
        exit 2
    }
}

$bundle = (Resolve-Path $CoreRoot).Path
$exe = Join-Path $bundle "XGrid.exe"
if (-not (Test-Path $exe)) {
    Write-Error "XGrid.exe was not found under $bundle. Package or build the test bundle first."
    exit 2
}

$firmware = (Resolve-Path $FirmwareRoot).Path
$bios = Join-Path $firmware "Complex_4627.bin"
$mcpx = Join-Path $firmware "mcpx_1.0.bin"
$eeprom = Join-Path $firmware "eeprom.bin"
$hdd = Join-Path $firmware "xbox_hdd.qcow2"
foreach ($path in @($bios, $mcpx, $eeprom, $hdd)) {
    if (-not (Test-Path $path)) {
        Write-Error "Required local data file is missing: $path"
        exit 2
    }
}
if (-not (Test-Path $Disc)) {
    Write-Error "Test disc is missing: $Disc"
    exit 2
}

$output = Join-Path $root $DataRoot
New-Item -ItemType Directory -Force $output | Out-Null

function Get-ImageStats([string]$Path) {
    $bitmap = [System.Drawing.Bitmap]::FromFile($Path)
    try {
        $sum = 0.0
        $count = 0
        $bright = 0
        $maximum = 0
        for ($y = 0; $y -lt $bitmap.Height; $y += 3) {
            for ($x = 0; $x -lt $bitmap.Width; $x += 3) {
                $color = $bitmap.GetPixel($x, $y)
                $luma = [int](($color.R + $color.G + $color.B) / 3)
                $sum += $luma
                $count++
                if ($luma -ge 24) { $bright++ }
                if ($luma -gt $maximum) { $maximum = $luma }
            }
        }
        return [pscustomobject]@{
            Width = $bitmap.Width
            Height = $bitmap.Height
            Average = [math]::Round($sum / $count, 1)
            BrightFraction = [math]::Round($bright / $count, 5)
            Maximum = $maximum
        }
    }
    finally {
        $bitmap.Dispose()
    }
}

function Invoke-Filter([string]$Renderer, [string]$Filter) {
    $tag = "$Renderer-$Filter".ToLowerInvariant()
    $data = Join-Path $output "data-$tag"
    $png = Join-Path $output "$tag.png"
    $json = Join-Path $output "$tag.json"
    $log = Join-Path $output "$tag.log"
    Remove-Item $data, $png, $json, $log -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $data | Out-Null

    $arguments = @(
        "--headless",
        "--guest-frames", "$GuestFrames",
        "--seconds", "$TimeoutSeconds",
        "--filter", $Filter,
        "--renderer", $Renderer,
        "--audio", "none",
        "--bios", $bios,
        "--mcpx", $mcpx,
        "--eeprom", $eeprom,
        "--hdd", $hdd,
        "--disc", $Disc,
        "--screenshot", $png,
        "--summary", $json,
        "--data-dir", $data
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $exe
    $start.WorkingDirectory = $bundle
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment["XGRID_DISABLE_STATISTICS"] = "1"
    $start.Environment["XGRID_DISABLE_UPDATE_CHECK"] = "1"
    $start.Environment["XGRID_DISABLE_BUG_REPORTS"] = "1"
    foreach ($argument in $arguments) {
        $start.ArgumentList.Add([string]$argument)
    }

    $process = [System.Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEnd()
    $stderr = $process.StandardError.ReadToEnd()
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        $process.Kill($true)
        $process.WaitForExit()
        $stdout | Set-Content $log
        $stderr | Add-Content $log
        return [pscustomobject]@{
            Renderer = $Renderer; Filter = $Filter; Result = "timeout"
            ExitCode = -1; Width = 0; Height = 0; Average = 0
            BrightFraction = 0; Maximum = 0; Problem = "timed out"
        }
    }

    ($stdout + "`n" + $stderr) | Set-Content $log
    if (-not (Test-Path $png)) {
        return [pscustomobject]@{
            Renderer = $Renderer; Filter = $Filter; Result = "no screenshot"
            ExitCode = $process.ExitCode; Width = 0; Height = 0; Average = 0
            BrightFraction = 0; Maximum = 0; Problem = "the core wrote no PNG"
        }
    }

    $stats = Get-ImageStats $png
    $problem = ""
    if ($stats.Maximum -lt $MinimumMaximumLuma) {
        $problem = "maximum luma $($stats.Maximum) is below $MinimumMaximumLuma"
    }
    elseif ($stats.BrightFraction -lt $MinimumBrightFraction) {
        $problem = "bright-pixel fraction $($stats.BrightFraction) is below $MinimumBrightFraction"
    }

    if ($process.ExitCode -ne 0) {
        $problem = "core exited with $($process.ExitCode)"
    }

    [pscustomobject]@{
        Renderer = $Renderer
        Filter = $Filter
        Result = if ($problem) { "FAIL" } else { "ok" }
        ExitCode = $process.ExitCode
        Width = $stats.Width
        Height = $stats.Height
        Average = $stats.Average
        BrightFraction = $stats.BrightFraction
        Maximum = $stats.Maximum
        Problem = $problem
    }
}

$results = [System.Collections.Generic.List[object]]::new()
foreach ($renderer in $Renderers) {
    foreach ($filter in $Filters) {
        Write-Output "Checking $renderer / $filter ..."
        $result = Invoke-Filter $renderer $filter
        $results.Add($result) | Out-Null
        Write-Output ("  {0}: {1}x{2} avg={3} bright={4} max={5} {6}" -f `
            $result.Result, $result.Width, $result.Height, $result.Average, `
            $result.BrightFraction, $result.Maximum, $result.Problem)
    }
}

Write-Output ""
$results |
    Select-Object Renderer, Filter, Result, Width, Height, Average,
        BrightFraction, Maximum, Problem |
    Format-Table -AutoSize

$failed = @($results | Where-Object { $_.Result -ne "ok" })
if (-not $Keep) {
    foreach ($renderer in $Renderers) {
        foreach ($filter in $Filters) {
            $tag = "$renderer-$filter".ToLowerInvariant()
            $data = Join-Path $output "data-$tag"
            Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($failed.Count -gt 0) {
    Write-Output ""
    Write-Output "$($failed.Count) presentation filter check(s) failed."
    exit 1
}

Write-Output ""
Write-Output "All $($results.Count) presentation filter checks produced a picture."
exit 0
