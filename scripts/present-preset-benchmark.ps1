# Fixed-scene presentation benchmark for the Vulkan shader-preset stack.
#
# The core's headless benchmark never creates the Vulkan swapchain, so it does
# not execute the librashader chain. This harness runs the visible Vulkan
# window on a fixed scene, fast-forwards to a stable presented-frame cadence,
# and records the core's rolling presented-frame p50/p95/p99/mean metrics
# (XGridCoreStatsEx version 10) for the built-in filter and each bundled CRT
# preset. A saved baseline fails on a material regression.
#
# Usage (Windows GPU host, after building the core and fetching librashader):
#   pwsh -File scripts/fetch-librashader.ps1
#   pwsh -File scripts/present-preset-benchmark.ps1
#   pwsh -File scripts/present-preset-benchmark.ps1 -Runs 3 -UpdateBaseline
#   pwsh -File scripts/present-preset-benchmark.ps1 -Baseline benchmarks/present-preset/win-x64.json
param(
    [string]$Core = '',
    [string]$FirmwareDir = 'data/xemu',
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/present-preset-benchmark',
    [int]$Width = 960,
    [int]$Height = 720,
    [int]$Speed = 4,
    [int]$Runs = 3,
    [int]$BootSeconds = 4,
    [int]$TimeoutSeconds = 60,
    [double]$MaxP50RegressionPercent = 15.0,
    [double]$MaxP95RegressionPercent = 50.0,
    [double]$MaxP99RegressionPercent = 100.0,
    [double]$MaxMeanRegressionPercent = 20.0,
    [double]$MaxPresetP50OverheadPercent = 15.0,
    [double]$MaxPresetP99OverheadPercent = 60.0,
    [string]$Baseline = '',
    [switch]$UpdateBaseline,
    [string]$RunnerName = '',
    [string]$SceneName = '',
    [switch]$Keep
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $IsWindows) {
    throw 'present-preset-benchmark.ps1 requires a Windows desktop session and a Vulkan-capable GPU.'
}

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Resolve-InputPath([string]$path, [string]$label) {
    if ([string]::IsNullOrWhiteSpace($path)) { throw "$label is required." }
    $full = if ([IO.Path]::IsPathRooted($path)) { $path } else { Join-Path $root $path }
    if (-not (Test-Path -LiteralPath $full)) { throw "Missing $label`: $full" }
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
            if (Test-Path -LiteralPath $mingw) { $env:PATH = "$mingw;$env:PATH" }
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

$script:CoreProcess = $null
$script:CoreReader = $null
$script:CoreWriter = $null
$script:CoreClient = $null
$script:CoreStderr = ''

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
    if (-not (Test-Path -LiteralPath $portFile)) { throw 'The core did not write the control port.' }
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
    if ($script:CoreReader.ReadLine() -ne 'OK') { throw 'Control authentication failed.' }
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
                $script:CoreStderr, [IO.FileMode]::Open,
                [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
            try {
                $reader = [IO.StreamReader]::new($stream)
                try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
            }
            finally { $stream.Dispose() }
        }
    }
    catch { }
    return ''
}

function Wait-CoreLog([string]$pattern, [int]$timeoutSeconds, [string]$what) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ((Read-CoreLog) -match $pattern) { return $true }
        if ($script:CoreProcess.HasExited) { throw "The core exited while waiting for $what." }
        Start-Sleep -Milliseconds 100
    }
    $tail = @((Read-CoreLog) -split "`r?`n" | Select-Object -Last 12) -join "`n"
    throw "Timed out waiting for $what.`n$tail"
}

function Get-Stats {
    $payload = Send-Line 'STATS'
    $bytes = [Convert]::FromBase64String($payload)
    if ($bytes.Length -lt 240) {
        throw "STATS returned $($bytes.Length) bytes; expected the 240-byte version 10 snapshot."
    }
    return [pscustomobject]@{
        Version = [BitConverter]::ToUInt32($bytes, 4)
        PresentedFrames = [BitConverter]::ToUInt64($bytes, 208)
        PresentedSamples = [BitConverter]::ToUInt32($bytes, 216)
        PresentedP50Us = [BitConverter]::ToUInt32($bytes, 220)
        PresentedP95Us = [BitConverter]::ToUInt32($bytes, 224)
        PresentedP99Us = [BitConverter]::ToUInt32($bytes, 228)
        PresentedMaxUs = [BitConverter]::ToUInt32($bytes, 232)
        PresentedMeanUs = [BitConverter]::ToUInt32($bytes, 236)
    }
}

function Wait-FullCadence([uint64]$startFrames, [int]$timeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $stats = Get-Stats
        if ($stats.PresentedSamples -ge 300 -and
            $stats.PresentedFrames -ge ($startFrames + 330)) {
            return $stats
        }
        Start-Sleep -Milliseconds 100
    }
    throw 'Timed out waiting for a full presented-frame cadence window.'
}

function Convert-StatsToMetrics($stats) {
    $meanMs = $stats.PresentedMeanUs / 1000.0
    $p99Ms = $stats.PresentedP99Us / 1000.0
    return [ordered]@{
        samples = $stats.PresentedSamples
        p50Ms = [math]::Round($stats.PresentedP50Us / 1000.0, 3)
        p95Ms = [math]::Round($stats.PresentedP95Us / 1000.0, 3)
        p99Ms = [math]::Round($p99Ms, 3)
        maxMs = [math]::Round($stats.PresentedMaxUs / 1000.0, 3)
        meanMs = [math]::Round($meanMs, 3)
        fps = if ($meanMs -gt 0) { [math]::Round(1000.0 / $meanMs, 2) } else { 0.0 }
        onePercentLowFps = if ($p99Ms -gt 0) { [math]::Round(1000.0 / $p99Ms, 2) } else { 0.0 }
    }
}

function Get-Median([double[]]$values) {
    $sorted = @($values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if (($sorted.Count % 2) -eq 1) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2.0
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

if ([string]::IsNullOrWhiteSpace($RunnerName)) {
    $RunnerName = 'win-' + [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
}
if ([string]::IsNullOrWhiteSpace($SceneName)) {
    $SceneName = [IO.Path]::GetFileNameWithoutExtension($disc) + "@${Speed}x"
}
if ([string]::IsNullOrWhiteSpace($Baseline)) {
    $Baseline = Join-Path $root "benchmarks/present-preset/$RunnerName.json"
} elseif (-not [IO.Path]::IsPathRooted($Baseline)) {
    $Baseline = Join-Path $root $Baseline
}
if ([string]::IsNullOrWhiteSpace($WorkDir)) { $WorkDir = 'wt-data/present-preset-benchmark' }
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

$presetNames = @(
    'crt/crt-lottes.slangp',
    'crt/crt-geom.slangp',
    'crt/crt-guest-advanced.slangp'
)
$configurations = @('base') + $presetNames
$samples = @{}
foreach ($name in $configurations) {
    $samples[$name] = [System.Collections.Generic.List[object]]::new()
}
$failure = ''
$scratchHdd = $null
try {
    $scratchHdd = New-ScratchHdd $hddSource $work
    for ($run = 1; $run -le $Runs; $run++) {
        Write-Output ("run {0}/{1}: {2} at {3}x" -f $run, $Runs, $SceneName, $Speed)
        $config = Join-Path $work 'xemu.toml'
        Write-CoreConfig $config @{
            Shots = $shots
            Width = $Width
            Height = $Height
            Bios = $bios
            Mcpx = $mcpx
            Eeprom = $eeprom
            Hdd = $scratchHdd.Path
            Disc = $disc
        }
        $token = [Guid]::NewGuid().ToString('N')
        Start-TestCore $corePath $config (Join-Path $work 'control.port') $token `
            (Join-Path $work "stdout-$run.log") (Join-Path $work "stderr-$run.log")
        $null = Wait-CoreLog 'first frame presented' $TimeoutSeconds 'the first presented frame'
        Start-Sleep -Seconds $BootSeconds
        $null = Send-Line "SPEED $Speed"
        $stats = Get-Stats
        if ($stats.Version -ne 10) { throw "Statistics layout version $($stats.Version), expected 10." }
        $stats = Wait-FullCadence $stats.PresentedFrames $TimeoutSeconds
        $samples['base'].Add((Convert-StatsToMetrics $stats))

        foreach ($preset in $presetNames) {
            $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($preset))
            $null = Send-Line "DISPLAY PRESET $encoded"
            $pattern = "shader preset '" + [regex]::Escape($preset) + "' ready"
            $null = Wait-CoreLog $pattern $TimeoutSeconds "the preset '$preset'"
            $stats = Get-Stats
            $stats = Wait-FullCadence $stats.PresentedFrames $TimeoutSeconds
            $samples[$preset].Add((Convert-StatsToMetrics $stats))
        }
        Stop-CurrentCore
    }
}
catch {
    $failure = $_.Exception.Message
}
finally {
    Stop-CurrentCore
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
    if ($null -ne $scratchHdd -and $scratchHdd.Created -and (Test-Path -LiteralPath $scratchHdd.Path)) {
        Remove-Item -LiteralPath $scratchHdd.Path -Force -ErrorAction SilentlyContinue
    }
}

if ($failure) {
    Write-Output "RESULT: FAIL ($failure)"
    exit 1
}

$metricsFields = @('p50Ms', 'p95Ms', 'p99Ms', 'maxMs', 'meanMs', 'fps', 'onePercentLowFps')
$resultConfigurations = [ordered]@{}
foreach ($name in $configurations) {
    $metrics = [ordered]@{}
    foreach ($field in $metricsFields) {
        $values = @($samples[$name] | ForEach-Object { [double]$_.$field })
        $metrics[$field] = [math]::Round((Get-Median $values), 3)
    }
    $resultConfigurations[$name] = $metrics
}

$discStats = Get-Item -LiteralPath $disc
$result = [ordered]@{
    generatedUtc = (Get-Date).ToUniversalTime().ToString('o')
    runner = $RunnerName
    hostName = $env:COMPUTERNAME
    scene = $SceneName
    discBytes = $discStats.Length
    mode = 'presented-frames'
    speed = $Speed
    runs = $Runs
    settings = [ordered]@{
        renderer = 'VULKAN'
        surfaceScale = 1
        window = "${Width}x${Height}"
    }
    configurations = $resultConfigurations
}

$resultPath = Join-Path $work 'last.json'
$json = $result | ConvertTo-Json -Depth 8
$json = $json.Replace("`r`n", "`n") + "`n"
[IO.File]::WriteAllText($resultPath, $json, [Text.UTF8Encoding]::new($false))

$baseMetrics = $resultConfigurations['base']
Write-Output ("base: fps={0:N2} p50={1:N2}ms p95={2:N2}ms p99={3:N2}ms 1%low={4:N2}fps" -f `
    $baseMetrics.fps, $baseMetrics.p50Ms, $baseMetrics.p95Ms, $baseMetrics.p99Ms, $baseMetrics.onePercentLowFps)
foreach ($preset in $presetNames) {
    $m = $resultConfigurations[$preset]
    Write-Output ("{0}: fps={1:N2} p50={2:N2}ms p95={3:N2}ms p99={4:N2}ms 1%low={5:N2}fps" -f `
        $preset, $m.fps, $m.p50Ms, $m.p95Ms, $m.p99Ms, $m.onePercentLowFps)
}

if ($UpdateBaseline) {
    $parent = Split-Path -Parent $Baseline
    if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
    [IO.File]::WriteAllText($Baseline, $json, [Text.UTF8Encoding]::new($false))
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
$failures = [System.Collections.Generic.List[string]]::new()
$comparisons = [ordered]@{}

function Add-Comparison([string]$label, $current, $reference) {
    $comparison = [ordered]@{}
    $fields = @(
        @{ Name = 'p50Ms'; Limit = $MaxP50RegressionPercent },
        @{ Name = 'p95Ms'; Limit = $MaxP95RegressionPercent },
        @{ Name = 'p99Ms'; Limit = $MaxP99RegressionPercent },
        @{ Name = 'meanMs'; Limit = $MaxMeanRegressionPercent }
    )
    foreach ($field in $fields) {
        $before = [double]$reference.($field.Name)
        $after = [double]$current[$field.Name]
        if ($before -le 0) { continue }
        $change = (($after - $before) / $before) * 100.0
        $comparison[$field.Name] = [math]::Round($change, 2)
        if ($change -gt $field.Limit) {
            $failures.Add("$label $($field.Name) rose $([math]::Round($change, 2))% (limit +$($field.Limit)%)")
        }
    }
    $comparisons[$label] = $comparison
}

$savedSettings = $saved.PSObject.Properties['settings']
if ($null -eq $savedSettings -or [int]$saved.speed -ne $Speed) {
    $failures.Add("baseline $Baseline does not match the current scene speed/scene settings")
}
foreach ($name in $configurations) {
    $property = $saved.configurations.PSObject.Properties[$name]
    if ($null -eq $property) {
        $failures.Add("baseline $Baseline has no configuration '$name'")
        continue
    }
    Add-Comparison "$name-vs-baseline" $resultConfigurations[$name] $property.Value
}

foreach ($preset in $presetNames) {
    $p50Overhead = (([double]$resultConfigurations[$preset].p50Ms - [double]$baseMetrics.p50Ms) /
        [double]$baseMetrics.p50Ms) * 100.0
    $p99Overhead = (([double]$resultConfigurations[$preset].p99Ms - [double]$baseMetrics.p99Ms) /
        [double]$baseMetrics.p99Ms) * 100.0
    $comparisons["$preset-vs-base"] = [ordered]@{
        p50Percent = [math]::Round($p50Overhead, 2)
        p99Percent = [math]::Round($p99Overhead, 2)
    }
    if ($p50Overhead -gt $MaxPresetP50OverheadPercent) {
        $failures.Add("$preset p50 rose $([math]::Round($p50Overhead, 2))% over base (limit +$MaxPresetP50OverheadPercent%)")
    }
    if ($p99Overhead -gt $MaxPresetP99OverheadPercent) {
        $failures.Add("$preset p99 rose $([math]::Round($p99Overhead, 2))% over base (limit +$MaxPresetP99OverheadPercent%)")
    }
}
$result['comparisons'] = $comparisons
$jsonWithComparisons = ($result | ConvertTo-Json -Depth 8).Replace("`r`n", "`n") + "`n"
[IO.File]::WriteAllText($resultPath, $jsonWithComparisons, [Text.UTF8Encoding]::new($false))

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Output "FAIL: $_" }
    Write-Output 'RESULT: FAIL'
    exit 1
}
Write-Output 'RESULT: PASS'
exit 0
