# Visual and functional check for the optional Vulkan shader-preset stack.
#
# Launches the core with a visible Vulkan window, captures the presented window
# with PrintWindow (the core owns the picture; no shell frame path is used), and
# verifies the bundled presets render, accept parameters and restore the base
# picture. It also launches a copy of the core without librashader.dll to check
# the missing-runtime fallback. The captures and result.json stay under
# wt-data/present-preset for review.
#
# Usage (Windows GPU host, after building the core and fetching librashader):
#   pwsh -File scripts/fetch-librashader.ps1
#   pwsh -File scripts/present-preset-check.ps1
#   pwsh -File scripts/present-preset-check.ps1 -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd'
#       -Hdd D:\Images\scratch-hdd.qcow2
#
# The check requires a real Windows desktop session and a Vulkan-capable GPU.
# Firmware, game images and the HDD image stay local; pass a scratch HDD or let
# the script create a small qcow2 overlay when qemu-img is available (otherwise
# it copies the HDD image into the work directory).
param(
    [string]$Core = '',
    [string]$FirmwareDir = 'data/xemu',
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/present-preset',
    [int]$Width = 960,
    [int]$Height = 720,
    [int]$BootSeconds = 4,
    [int]$TimeoutSeconds = 60,
    [switch]$Keep
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $IsWindows) {
    throw 'present-preset-check.ps1 needs a Windows desktop session for PrintWindow and the bundled Windows runtime.'
}

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
Add-Type -AssemblyName System.Drawing
. (Join-Path $PSScriptRoot 'frame-compare.ps1')

if (-not ('XGridPresentWindow' -as [type])) {
    Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class XGridPresentWindow
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
}
"@
}

function Resolve-InputPath([string]$path, [string]$label) {
    if ([string]::IsNullOrWhiteSpace($path)) {
        throw "$label is required."
    }
    $full = if ([IO.Path]::IsPathRooted($path)) { $path } else { Join-Path $root $path }
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Missing $label`: $full"
    }
    return (Resolve-Path -LiteralPath $full).Path
}

function Toml([string]$path) {
    return $path.Replace('\', '/').Replace("'", "''")
}

function New-ScratchHdd([string]$source, [string]$workDirectory) {
    if ($source.EndsWith('.qcow2', [StringComparison]::OrdinalIgnoreCase)) {
        $qemuImg = Join-Path $root 'core/build/qemu-img.exe'
        if (-not (Test-Path -LiteralPath $qemuImg)) {
            $command = Get-Command qemu-img -ErrorAction SilentlyContinue
            $qemuImg = if ($null -ne $command) { $command.Source } else { '' }
        }
        if (-not [string]::IsNullOrWhiteSpace($qemuImg) -and (Test-Path -LiteralPath $qemuImg)) {
            $mingw = 'C:\msys64\mingw64\bin'
            if (Test-Path -LiteralPath $mingw) {
                $env:PATH = "$mingw;$env:PATH"
            }
            $overlay = Join-Path $workDirectory 'hdd.qcow2'
            $backing = $source.Replace('\', '/')
            $output = & $qemuImg create -f qcow2 -b $backing -F qcow2 $overlay 2>&1
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $overlay)) {
                throw "qemu-img could not create the HDD overlay: $($output -join ' ')"
            }
            return [pscustomobject]@{ Path = $overlay; Created = $true }
        }
    }

    $copy = Join-Path $workDirectory ("hdd" + [IO.Path]::GetExtension($source))
    Copy-Item -LiteralPath $source -Destination $copy -Force
    return [pscustomobject]@{ Path = $copy; Created = $true }
}

function Write-CoreConfig([string]$path, [hashtable]$settings) {
    $presetLine = ''
    if (-not [string]::IsNullOrEmpty($settings.Preset)) {
        $presetLine = "shader_preset = '$(Toml $settings.Preset)'`n"
    }
    $paramsLine = ''
    if (-not [string]::IsNullOrEmpty($settings.PresetParams)) {
        $paramsLine = "shader_preset_params = '$(Toml $settings.PresetParams)'`n"
    }
    $content = @"
[general]
show_welcome = false
skip_boot_anim = true
screenshot_dir = '$(Toml $settings.Shots)'

[general.updates]
check = false

[display]
renderer = 'VULKAN'

[display.quality]
surface_scale = 1
$presetLine$paramsLine
[display.window]
startup_size = 'last_used'
last_width = $($settings.Width)
last_height = $($settings.Height)
vsync = false

[display.ui]
show_menubar = false
show_notifications = false

[audio]
use_dsp = false

[sys]
mem_limit = '64'
avpack = 'hdtv'

[sys.files]
bootrom_path = '$(Toml $settings.Mcpx)'
flashrom_path = '$(Toml $settings.Bios)'
eeprom_path = '$(Toml $settings.Eeprom)'
hdd_path = '$(Toml $settings.Hdd)'
dvd_path = '$(Toml $settings.Disc)'
"@
    Set-Content -LiteralPath $path -Value $content -NoNewline
}

function Get-ImageStats([string]$path) {
    $bitmap = [System.Drawing.Bitmap]::new($path)
    try {
        $sum = 0.0
        $count = 0
        $bright = 0
        for ($y = 0; $y -lt $bitmap.Height; $y += 4) {
            for ($x = 0; $x -lt $bitmap.Width; $x += 4) {
                $color = $bitmap.GetPixel($x, $y)
                $luma = ($color.R + $color.G + $color.B) / 3.0
                $sum += $luma
                $count++
                if ($luma -ge 24.0) { $bright++ }
            }
        }
        return [pscustomobject]@{
            Width = $bitmap.Width
            Height = $bitmap.Height
            Mean = $sum / $count
            BrightFraction = $bright / [double]$count
        }
    }
    finally {
        $bitmap.Dispose()
    }
}

function Get-PictureDiff([string]$first, [string]$second) {
    $text = Get-CropDiff $first $second @(0.0, 0.0, 1.0, 1.0)
    $match = [regex]::Match(
        $text,
        '^dmean=\(([0-9.]+),([0-9.]+),([0-9.]+)\) peak=([0-9]+) changed=([0-9.]+)%')
    if (-not $match.Success) {
        throw "Could not parse the picture diff '$text'."
    }
    $means = @(
        [double]$match.Groups[1].Value,
        [double]$match.Groups[2].Value,
        [double]$match.Groups[3].Value)
    return [pscustomobject]@{
        Text = $text
        MaxMean = ($means | Measure-Object -Maximum).Maximum
        Peak = [int]$match.Groups[4].Value
        ChangedPercent = [double]$match.Groups[5].Value
    }
}

$script:CoreProcess = $null
$script:CoreReader = $null
$script:CoreWriter = $null
$script:CoreClient = $null
$script:CoreStderr = ''
$script:CoreStdout = ''

function Stop-CurrentCore {
    if ($null -ne $script:CoreWriter) {
        try { $script:CoreWriter.WriteLine('STOP') } catch { }
    }
    if ($null -ne $script:CoreReader) { try { $script:CoreReader.Dispose() } catch { } }
    if ($null -ne $script:CoreWriter) { try { $script:CoreWriter.Dispose() } catch { } }
    if ($null -ne $script:CoreClient) { try { $script:CoreClient.Dispose() } catch { } }
    $script:CoreReader = $null
    $script:CoreWriter = $null
    $script:CoreClient = $null
    if ($null -ne $script:CoreProcess) {
        if (-not $script:CoreProcess.HasExited) {
            if (-not $script:CoreProcess.WaitForExit(8000)) {
                try { $script:CoreProcess.Kill($true) } catch { }
                $null = $script:CoreProcess.WaitForExit(5000)
            }
        }
        $script:CoreProcess.Dispose()
        $script:CoreProcess = $null
    }
}

function Start-TestCore([string]$exe, [string]$config, [string]$portFile, [string]$token,
    [string]$stdout, [string]$stderr) {
    Stop-CurrentCore
    $script:CoreStderr = $stderr
    $script:CoreStdout = $stdout
    Remove-Item -LiteralPath $portFile -Force -ErrorAction SilentlyContinue
    $env:XGRID_CONTROL_FILE = $portFile
    $env:XGRID_CONTROL_TOKEN = $token
    $env:XGRID_DISABLE_STATISTICS = '1'
    $env:XGRID_DISABLE_UPDATE_CHECK = '1'
    $env:XGRID_DISABLE_BUG_REPORTS = '1'
    $env:XGRID_PRESET = $null
    $env:XGRID_PRESET_PARAMS = $null

    $script:CoreProcess = Start-Process -FilePath $exe `
        -ArgumentList @('-config_path', $config, '--audio', 'none') `
        -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (Test-Path -LiteralPath $portFile) -and (Get-Date) -lt $deadline) {
        if ($script:CoreProcess.HasExited) {
            $detail = Get-Content -LiteralPath $stderr -Tail 20 -ErrorAction SilentlyContinue
            throw "The core exited while starting (exit $($script:CoreProcess.ExitCode)):`n$($detail -join "`n")"
        }
        Start-Sleep -Milliseconds 150
    }
    if (-not (Test-Path -LiteralPath $portFile)) {
        throw 'The core did not write the control port.'
    }

    $port = [int](Get-Content -LiteralPath $portFile -Raw).Trim()
    $script:CoreClient = [Net.Sockets.TcpClient]::new()
    $script:CoreClient.Connect('127.0.0.1', $port)
    $stream = $script:CoreClient.GetStream()
    $utf8 = [Text.UTF8Encoding]::new($false)
    $script:CoreReader = [IO.StreamReader]::new($stream, $utf8)
    $script:CoreWriter = [IO.StreamWriter]::new($stream, $utf8)
    $script:CoreWriter.NewLine = "`n"
    $script:CoreWriter.AutoFlush = $true
    $script:CoreWriter.WriteLine("HELLO $token")
    if ($script:CoreReader.ReadLine() -ne 'OK') {
        throw 'Control authentication failed.'
    }
}

function Send-Line([string]$line) {
    $script:CoreWriter.WriteLine($line)
    $reply = $script:CoreReader.ReadLine()
    if ($null -eq $reply) { throw "No reply for '$line'." }
    if ($reply -eq 'OK') { return '' }
    if ($reply.StartsWith('OK ')) { return $reply.Substring(3) }
    throw "Command failed: $line -> $reply"
}

function Read-CoreLog {
    try {
        if (Test-Path -LiteralPath $script:CoreStderr) {
            $stream = [IO.FileStream]::new(
                $script:CoreStderr,
                [IO.FileMode]::Open,
                [IO.FileAccess]::Read,
                [IO.FileShare]::ReadWrite)
            try {
                $reader = [IO.StreamReader]::new($stream)
                try {
                    return $reader.ReadToEnd()
                }
                finally {
                    $reader.Dispose()
                }
            }
            finally {
                $stream.Dispose()
            }
        }
    }
    catch { }
    return ''
}

function Wait-CoreLog([string]$pattern, [int]$timeoutSeconds, [string]$what) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $text = Read-CoreLog
        if ($text -match $pattern) { return $true }
        if ($script:CoreProcess.HasExited) {
            throw "The core exited while waiting for $what."
        }
        Start-Sleep -Milliseconds 100
    }
    $tail = @((Read-CoreLog) -split "`r?`n" | Select-Object -Last 12) -join "`n"
    throw "Timed out waiting for $what.`n$tail"
}

function Get-Stats {
    $payload = Send-Line 'STATS'
    $bytes = [Convert]::FromBase64String($payload)
    if ($bytes.Length -lt 264) {
        throw "STATS returned $($bytes.Length) bytes; expected the 264-byte version 11 snapshot."
    }
    return [pscustomobject]@{
        Version = [BitConverter]::ToUInt32($bytes, 4)
        FrameCount = [BitConverter]::ToUInt64($bytes, 8)
        PresentedFrames = [BitConverter]::ToUInt64($bytes, 208)
        PresentedSamples = [BitConverter]::ToUInt32($bytes, 216)
        PresentedP50Us = [BitConverter]::ToUInt32($bytes, 220)
        PresentedP95Us = [BitConverter]::ToUInt32($bytes, 224)
        PresentedP99Us = [BitConverter]::ToUInt32($bytes, 228)
        PresentedMaxUs = [BitConverter]::ToUInt32($bytes, 232)
        PresentedMeanUs = [BitConverter]::ToUInt32($bytes, 236)
    }
}

function Wait-PresentedFrames([uint64]$before, [int]$advance = 10, [int]$timeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $stats = Get-Stats
        if ($stats.PresentedFrames -ge ($before + [uint64]$advance)) {
            return $stats
        }
        Start-Sleep -Milliseconds 100
    }
    throw "Timed out waiting for $advance presented frames."
}

function Save-CoreCapture([string]$path) {
    $script:CoreProcess.Refresh()
    $hwnd = $script:CoreProcess.MainWindowHandle
    if ($hwnd -eq [IntPtr]::Zero) {
        throw 'The core window handle is not available.'
    }
    $rect = New-Object XGridPresentWindow+RECT
    if (-not [XGridPresentWindow]::GetWindowRect($hwnd, [ref]$rect)) {
        throw 'GetWindowRect failed for the core window.'
    }
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) {
        throw "The core window has an invalid size ${width}x${height}."
    }
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $hdc = $graphics.GetHdc()
        try {
            if (-not [XGridPresentWindow]::PrintWindow($hwnd, $hdc, 2)) {
                throw 'PrintWindow failed for the core window.'
            }
        }
        finally {
            $graphics.ReleaseHdc($hdc)
        }
    }
    finally {
        $graphics.Dispose()
    }
    try {
        $client = New-Object XGridPresentWindow+RECT
        if (-not [XGridPresentWindow]::GetClientRect($hwnd, [ref]$client)) {
            throw 'GetClientRect failed for the core window.'
        }
        $origin = New-Object XGridPresentWindow+POINT
        if (-not [XGridPresentWindow]::ClientToScreen($hwnd, [ref]$origin)) {
            throw 'ClientToScreen failed for the core window.'
        }
        $cropX = $origin.X - $rect.Left
        $cropY = $origin.Y - $rect.Top
        $cropWidth = $client.Right - $client.Left
        $cropHeight = $client.Bottom - $client.Top
        if ($cropX -lt 0 -or $cropY -lt 0 -or
            $cropWidth -le 0 -or $cropHeight -le 0 -or
            ($cropX + $cropWidth) -gt $width -or
            ($cropY + $cropHeight) -gt $height) {
            throw "The core client area ${cropWidth}x${cropHeight} at $cropX,$cropY is outside the window capture ${width}x${height}."
        }
        $cropped = $bitmap.Clone(
            [System.Drawing.Rectangle]::new($cropX, $cropY, $cropWidth, $cropHeight),
            $bitmap.PixelFormat)
        try {
            $cropped.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $cropped.Dispose()
        }
    }
    finally {
        $bitmap.Dispose()
    }
}

function Assert-Picture([string]$path, [string]$label) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "No capture was written for $label."
    }
    $stats = Get-ImageStats $path
    if ($stats.Mean -lt 4.0 -or $stats.BrightFraction -lt 0.01) {
        throw "$label looks blank (mean $([math]::Round($stats.Mean, 1)), bright $([math]::Round($stats.BrightFraction, 3)))."
    }
    return $stats
}

function Wait-PresetReady([string]$preset) {
    $pattern = "shader preset '" + [regex]::Escape($preset) + "' ready"
    $null = Wait-CoreLog $pattern $TimeoutSeconds "the preset '$preset'"
    Start-Sleep -Milliseconds 150
}

function Add-Check([string]$name, [string]$detail) {
    $checks.Add([ordered]@{ name = $name; result = 'PASS'; detail = $detail })
    Write-Host "PASS: $name ($detail)"
}

$corePath = if ([string]::IsNullOrWhiteSpace($Core)) {
    Join-Path $root 'core/dist/XGridCore.exe'
} else {
    Resolve-InputPath $Core 'core executable'
}
$coreDirectory = Split-Path -Parent $corePath
$firmware = Resolve-InputPath $FirmwareDir 'firmware folder'
$bios = Resolve-InputPath (Join-Path $firmware 'Complex_4627.bin') 'BIOS image'
$mcpx = Resolve-InputPath (Join-Path $firmware 'mcpx_1.0.bin') 'MCPX boot ROM'
$eeprom = Resolve-InputPath (Join-Path $firmware 'eeprom.bin') 'EEPROM image'
$disc = Resolve-InputPath $Disc 'disc image'
$hddSource = Resolve-InputPath $Hdd 'HDD image'

$runtimePath = $env:XGRID_LIBRASHADER
if ([string]::IsNullOrWhiteSpace($runtimePath)) {
    $runtimePath = Join-Path $coreDirectory 'librashader.dll'
}
if (-not (Test-Path -LiteralPath $runtimePath)) {
    throw "librashader.dll was not found at $runtimePath. Run scripts/fetch-librashader.ps1 -Destination $coreDirectory first."
}

if ([string]::IsNullOrWhiteSpace($WorkDir)) { $WorkDir = 'wt-data/present-preset' }
$work = if ([IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
if (-not $Keep) {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force $work | Out-Null
$shots = Join-Path $work 'shots'
New-Item -ItemType Directory -Force $shots | Out-Null

$savedEnvironment = @{}
foreach ($name in 'XGRID_LIBRASHADER', 'XGRID_CONTROL_FILE', 'XGRID_CONTROL_TOKEN',
    'XGRID_DISABLE_STATISTICS', 'XGRID_DISABLE_UPDATE_CHECK', 'XGRID_DISABLE_BUG_REPORTS',
    'XGRID_PRESET', 'XGRID_PRESET_PARAMS') {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

$checks = [System.Collections.Generic.List[object]]::new()
$failure = ''
$scratchHdd = $null
$tempNoRuntime = Join-Path $work 'core-no-runtime'
try {
    $scratchHdd = New-ScratchHdd $hddSource $work
    $token = [Guid]::NewGuid().ToString('N')

    # Main run: live preset switching, parameter override/reset and disable.
    $mainConfig = Join-Path $work 'xemu.toml'
    Write-CoreConfig $mainConfig @{
        Shots = $shots
        Width = $Width
        Height = $Height
        Bios = $bios
        Mcpx = $mcpx
        Eeprom = $eeprom
        Hdd = $scratchHdd.Path
        Disc = $disc
        Preset = ''
        PresetParams = ''
    }
    Start-TestCore $corePath $mainConfig (Join-Path $work 'control.port') $token `
        (Join-Path $work 'stdout.log') (Join-Path $work 'stderr.log')
    $null = Wait-CoreLog 'first frame presented' $TimeoutSeconds 'the first presented frame'
    Start-Sleep -Seconds $BootSeconds

    $baseline = Join-Path $work 'baseline.png'
    Save-CoreCapture $baseline
    $baselineStats = Assert-Picture $baseline 'the baseline picture'
    Add-Check 'baseline' ("$($baselineStats.Width)x$($baselineStats.Height) mean=$([math]::Round($baselineStats.Mean, 1))")

    $stats = Get-Stats
    if ($stats.Version -ne 10) {
        throw "The core reports statistics layout version $($stats.Version); expected 10."
    }
    $presented = $stats.PresentedFrames

    $presets = @(
        [ordered]@{ Name = 'crt/crt-lottes.slangp'; File = 'crt-lottes.png'; ExpectChange = $true; ParamTest = $true; Params = 'hardScan = -2.0 ; brightBoost = 1.5' },
        [ordered]@{ Name = 'crt/crt-geom.slangp'; File = 'crt-geom.png'; ExpectChange = $true; ParamTest = $false; Params = '' },
        [ordered]@{ Name = 'crt/crt-guest-advanced.slangp'; File = 'crt-guest-advanced.png'; ExpectChange = $true; ParamTest = $false; Params = '' },
        [ordered]@{ Name = 'subframe-bfi/crt-beam-simulator.slangp'; File = 'crt-beam-simulator.png'; ExpectChange = $false; ParamTest = $false; Params = '' },
        [ordered]@{ Name = 'signal/ntsc-composite.slangp'; File = 'signal-ntsc-composite.png'; ExpectChange = $true; ParamTest = $true; Params = 'u_gain = 0.0'; ResetChangedLimit = 50.0; ResetMeanLimit = 2.5 },
        [ordered]@{ Name = 'signal/ntsc-svideo.slangp'; File = 'signal-ntsc-svideo.png'; ExpectChange = $true; ParamTest = $false; Params = '' },
        [ordered]@{ Name = 'signal/ntsc-rf.slangp'; File = 'signal-ntsc-rf.png'; ExpectChange = $true; ParamTest = $false; Params = '' },
        [ordered]@{ Name = 'signal/pal-composite.slangp'; File = 'signal-pal-composite.png'; ExpectChange = $true; ParamTest = $false; Params = '' }
    )
    foreach ($preset in $presets) {
        $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($preset.Name))
        $null = Send-Line "DISPLAY PRESET $encoded"
        Wait-PresetReady $preset.Name
        $stats = Wait-PresentedFrames $presented 12 $TimeoutSeconds
        $presented = $stats.PresentedFrames
        Start-Sleep -Milliseconds 250

        $capture = Join-Path $work $preset.File
        Save-CoreCapture $capture
        $stats = Assert-Picture $capture "the $($preset.Name) capture"
        if ($preset.ExpectChange) {
            $diff = Get-PictureDiff $baseline $capture
            if ($diff.ChangedPercent -lt 5.0 -or $diff.MaxMean -lt 1.0) {
                throw "The $($preset.Name) picture did not differ enough from the baseline ($($diff.Text))."
            }
            Add-Check $preset.Name ("changed=$([math]::Round($diff.ChangedPercent, 2))% dmean=$([math]::Round($diff.MaxMean, 2))")
        }
        else {
            Add-Check $preset.Name 'loaded and rendered'
        }

        if ($preset.ParamTest) {
            $defaultCapture = $capture
            $params = $preset.Params
            $paramStem = [IO.Path]::GetFileNameWithoutExtension($preset.File)
            $encodedParams = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($params))
            $null = Send-Line "DISPLAY PRESET-PARAMS $encodedParams"
            $stats = Wait-PresentedFrames $presented 12 $TimeoutSeconds
            $presented = $stats.PresentedFrames
            Start-Sleep -Milliseconds 250

            $paramCapture = Join-Path $work ($paramStem + '-params.png')
            Save-CoreCapture $paramCapture
            $null = Assert-Picture $paramCapture 'the parameter override capture'
            $diff = Get-PictureDiff $defaultCapture $paramCapture
            if ($diff.ChangedPercent -lt 1.0 -or $diff.MaxMean -lt 0.5) {
                throw "Preset parameters did not change the picture ($($diff.Text))."
            }
            Add-Check ("preset-params:" + $preset.Name) ("changed=$([math]::Round($diff.ChangedPercent, 2))% dmean=$([math]::Round($diff.MaxMean, 2))")

            $null = Send-Line 'DISPLAY PRESET-PARAMS'
            $stats = Wait-PresentedFrames $presented 12 $TimeoutSeconds
            $presented = $stats.PresentedFrames
            Start-Sleep -Milliseconds 250
            $resetCapture = Join-Path $work ($paramStem + '-reset.png')
            Save-CoreCapture $resetCapture
            $null = Assert-Picture $resetCapture 'the parameter reset capture'
            $resetDiff = Get-PictureDiff $defaultCapture $resetCapture
            # The signal shader alternates line phase with FrameCount, so two
            # default captures of consecutive frames already differ in chroma
            # dots; allow that temporal tolerance while a changed u_gain still
            # differs far more.
            $resetChangedLimit = if ($preset.Contains('ResetChangedLimit')) { $preset.ResetChangedLimit } else { 1.0 }
            $resetMeanLimit = if ($preset.Contains('ResetMeanLimit')) { $preset.ResetMeanLimit } else { 1.0 }
            if ($resetDiff.ChangedPercent -gt $resetChangedLimit -or $resetDiff.MaxMean -gt $resetMeanLimit) {
                throw "Resetting preset parameters did not restore the default preset picture ($($resetDiff.Text))."
            }
            Add-Check ("preset-params-reset:" + $preset.Name) ("changed=$([math]::Round($resetDiff.ChangedPercent, 2))%")
        }
    }

    $null = Send-Line 'DISPLAY PRESET'
    $stats = Wait-PresentedFrames $presented 12 $TimeoutSeconds
    $presented = $stats.PresentedFrames
    Start-Sleep -Milliseconds 250
    $disabled = Join-Path $work 'disabled.png'
    Save-CoreCapture $disabled
    $null = Assert-Picture $disabled 'the disabled-preset capture'
    $disabledDiff = Get-PictureDiff $baseline $disabled
    if ($disabledDiff.ChangedPercent -gt 1.5 -or $disabledDiff.MaxMean -gt 1.5) {
        throw "Disabling the preset did not restore the baseline picture ($($disabledDiff.Text))."
    }
    Add-Check 'preset-disable' ("changed=$([math]::Round($disabledDiff.ChangedPercent, 2))%")
    Stop-CurrentCore

    # Missing-runtime run: copy the core without librashader.dll and configure
    # a preset; the core must warn and present through the built-in filter.
    New-Item -ItemType Directory -Force $tempNoRuntime | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $coreDirectory -File) {
        if ($file.Name -eq 'librashader.dll') { continue }
        if ($file.Extension -in '.exe', '.dll', '.json') {
            Copy-Item -LiteralPath $file.FullName -Destination $tempNoRuntime -Force
        }
    }
    $presetSource = Join-Path $coreDirectory 'presets'
    if (-not (Test-Path -LiteralPath $presetSource)) {
        $presetSource = Join-Path $root 'core/xgrid-core/presets'
    }
    if (Test-Path -LiteralPath $presetSource) {
        Copy-Item -LiteralPath $presetSource -Destination (Join-Path $tempNoRuntime 'presets') -Recurse -Force
    }
    $missingConfig = Join-Path $work 'xemu-no-runtime.toml'
    Write-CoreConfig $missingConfig @{
        Shots = $shots
        Width = $Width
        Height = $Height
        Bios = $bios
        Mcpx = $mcpx
        Eeprom = $eeprom
        Hdd = $scratchHdd.Path
        Disc = $disc
        Preset = 'crt/crt-lottes.slangp'
        PresetParams = ''
    }
    $env:XGRID_LIBRASHADER = $null
    Start-TestCore (Join-Path $tempNoRuntime 'XGridCore.exe') $missingConfig `
        (Join-Path $work 'control-no-runtime.port') ([Guid]::NewGuid().ToString('N')) `
        (Join-Path $work 'stdout-no-runtime.log') (Join-Path $work 'stderr-no-runtime.log')
    $null = Wait-CoreLog 'needs librashader' $TimeoutSeconds 'the missing-runtime warning'
    $null = Wait-CoreLog 'first frame presented' $TimeoutSeconds 'the fallback frame'
    Start-Sleep -Seconds 2
    $stats = Get-Stats
    if ($stats.Version -ne 10) {
        throw "The fallback core reports statistics layout version $($stats.Version); expected 10."
    }
    $null = Wait-PresentedFrames $stats.PresentedFrames 8 $TimeoutSeconds
    $fallback = Join-Path $work 'missing-runtime.png'
    Save-CoreCapture $fallback
    $fallbackStats = Assert-Picture $fallback 'the missing-runtime fallback picture'
    $log = Read-CoreLog
    if ($log -match "shader preset 'crt/crt-lottes.slangp' ready") {
        throw 'The core without librashader.dll unexpectedly built the preset chain.'
    }
    $fallbackDiff = Get-PictureDiff $baseline $fallback
    if ($fallbackDiff.ChangedPercent -gt 2.0 -or $fallbackDiff.MaxMean -gt 2.0) {
        throw "The missing-runtime fallback picture differs from the baseline ($($fallbackDiff.Text))."
    }
    Add-Check 'missing-runtime-fallback' ("warned and rendered; changed=$([math]::Round($fallbackDiff.ChangedPercent, 2))% mean=$([math]::Round($fallbackStats.Mean, 1))")
    Stop-CurrentCore
}
catch {
    $failure = $_.Exception.Message
    Write-Host "FAIL: $failure"
}
finally {
    Stop-CurrentCore
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
    if ($null -ne $scratchHdd -and $scratchHdd.Created -and (Test-Path -LiteralPath $scratchHdd.Path)) {
        Remove-Item -LiteralPath $scratchHdd.Path -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $tempNoRuntime -Recurse -Force -ErrorAction SilentlyContinue
}

$result = [ordered]@{
    generatedUtc = (Get-Date).ToUniversalTime().ToString('o')
    hostName = $env:COMPUTERNAME
    disc = [IO.Path]::GetFileName($disc)
    result = if ($failure) { 'FAIL' } else { 'PASS' }
    failure = $failure
    checks = $checks
}
$resultPath = Join-Path $work 'result.json'
$result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $resultPath -Encoding utf8
if ($failure) {
    Write-Output "RESULT: FAIL ($failure)"
    exit 1
}
Write-Output "captures: $work"
Write-Output 'RESULT: PASS'
exit 0
