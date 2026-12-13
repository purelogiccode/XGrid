# Render a still scene, save and load a snapshot, and compare the picture.
#
# A snapshot restores guest VRAM and the PGRAPH registers. The host renderer
# must rebuild its caches from that state without changing the presented frame.
# This check pauses on the still scene, captures the core's own screenshot,
# saves and loads a snapshot, steps one frame and captures again. The two PNGs
# must be byte-identical or within the small frame-diff tolerance.
#
# The default sample is a static nxdk scene. A title that keeps animating needs
# a still point and a larger -BootSeconds; an animated frame is not a valid
# comparison.
#
# Usage (from the repository root, after a Release build and a native core):
#   pwsh -File scripts/snapshot-render-check.ps1
#   pwsh -File scripts/snapshot-render-check.ps1 -Renderer VULKAN
#   pwsh -File scripts/snapshot-render-check.ps1 -Disc 'D:\Games\Halo.iso' -BootSeconds 30
#   pwsh -File scripts/snapshot-render-check.ps1 -Width 960 -Height 540
#   pwsh -File scripts/snapshot-render-check.ps1 -CoreConfig 'present.hdr-mode=1;present.paper-white=200'
param(
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [ValidateSet('OPENGL', 'VULKAN')]
    [string]$Renderer = 'OPENGL',
    [int]$BootSeconds = 8,
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/snapshot-render',
    [int]$Width = 640,
    [int]$Height = 480,
    [double]$MaxMeanDifference = 1.0,
    [int]$MaxPeakDifference = 2,
    [double]$MaxChangedPercent = 0.5,
    [string]$CoreConfig = '',
    [switch]$SkipSnapshot,
    [switch]$ShowWindow,
    [switch]$KeepHdd
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$core = if ($IsWindows) { 'core/dist/XGridCore.exe' } else { 'core/dist/XGridCore' }
$firmware = (Resolve-Path $FirmwareDir).Path
$hddSource = (Resolve-Path $Hdd).Path
$discPath = if ($Disc) { (Resolve-Path $Disc).Path } else { '' }
foreach ($file in @(
        $core,
        (Join-Path $firmware 'Complex_4627.bin'),
        (Join-Path $firmware 'mcpx_1.0.bin'),
        (Join-Path $firmware 'eeprom.bin'),
        $hddSource)) {
    if (-not (Test-Path $file)) {
        throw "Missing $file. Build the core and install the firmware first."
    }
}
if ($BootSeconds -lt 1) {
    throw 'BootSeconds must be positive.'
}
$python = Get-Command python -ErrorAction SilentlyContinue
if (-not $python) {
    $python = Get-Command python3 -ErrorAction SilentlyContinue
}

$work = Join-Path $root $WorkDir
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null
$shots = Join-Path $work 'shots'
New-Item -ItemType Directory -Force $shots | Out-Null
$hdd = Join-Path $work 'hdd.qcow2'
Copy-Item $hddSource $hdd -Force
$configPath = Join-Path $work 'xemu.toml'
$snapshotStore = Join-Path $work 'xbox_snapshots.qcow2'
$portFile = Join-Path $work 'control.port'
$token = [Guid]::NewGuid().ToString('N')

function Toml([string]$path) {
    return $path.Replace('\', '/').Replace("'", "''")
}

@"
[general]
show_welcome = false
skip_boot_anim = true
screenshot_dir = '$(Toml $shots)'

[general.updates]
check = false

[display]
renderer = '$Renderer'

[display.window]
startup_size = 'last_used'
last_width = $Width
last_height = $Height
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
bootrom_path = '$(Toml (Join-Path $firmware 'mcpx_1.0.bin'))'
flashrom_path = '$(Toml (Join-Path $firmware 'Complex_4627.bin'))'
eeprom_path = '$(Toml (Join-Path $firmware 'eeprom.bin'))'
hdd_path = '$(Toml $hdd)'
snapshot_store_path = '$(Toml $snapshotStore)'
dvd_path = '$(Toml $discPath)'
"@ | Set-Content $configPath -NoNewline

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

$env:XGRID_CONTROL_FILE = $portFile
$env:XGRID_CONTROL_TOKEN = $token
$env:XGRID_DISABLE_STATISTICS = '1'
$env:XGRID_DISABLE_UPDATE_CHECK = '1'
Remove-Item $portFile -Force -ErrorAction SilentlyContinue
$coreArguments = @('-config_path', $configPath, '--audio', 'none')
foreach ($setting in ($CoreConfig -split ';' | Where-Object { $_ })) {
    $coreArguments += @('-xgrid-config', $setting)
}
$coreStdout = Join-Path $work 'core.stdout.log'
$coreStderr = Join-Path $work 'core.stderr.log'
$startArgs = @{
    FilePath = $core
    ArgumentList = $coreArguments
    PassThru = $true
    RedirectStandardOutput = $coreStdout
    RedirectStandardError = $coreStderr
}
if (-not $ShowWindow -and $IsWindows) {
    $startArgs.WindowStyle = 'Minimized'
}
$process = Start-Process @startArgs
$client = $null
$reader = $null
$writer = $null
try {
    $deadline = (Get-Date).AddSeconds(90)
    while (-not (Test-Path $portFile) -and (Get-Date) -lt $deadline) {
        if ($process.HasExited) {
            $detail = Get-Content $coreStderr -Tail 20 -ErrorAction SilentlyContinue
            throw "The core exited while starting (exit $($process.ExitCode)).`n$($detail -join "`n")"
        }
        Start-Sleep -Milliseconds 250
    }
    if (-not (Test-Path $portFile)) {
        throw 'The core did not write the control port.'
    }

    $port = [int](Get-Content $portFile -Raw).Trim()
    $client = [Net.Sockets.TcpClient]::new()
    $client.Connect('127.0.0.1', $port)
    $stream = $client.GetStream()
    $utf8 = [Text.UTF8Encoding]::new($false)
    $reader = [IO.StreamReader]::new($stream, $utf8)
    $writer = [IO.StreamWriter]::new($stream, $utf8)
    $writer.NewLine = "`n"
    $writer.AutoFlush = $true
    $writer.WriteLine("HELLO $token")
    if ($reader.ReadLine() -ne 'OK') { throw 'Control authentication failed.' }

    function Send([string]$line) {
        $writer.WriteLine($line)
        $reply = $reader.ReadLine()
        if ($null -eq $reply) { throw "No reply for '$line'." }
        if ($reply -eq 'OK') { return '' }
        if ($reply.StartsWith('OK ')) { return $reply.Substring(3) }
        throw "Command failed: $line -> $reply"
    }

    function WaitSnapshot([string]$action) {
        $deadline = (Get-Date).AddSeconds(180)
        while ((Get-Date) -lt $deadline) {
            $payload = Send 'SNAPSHOT STATUS'
            if ($payload) {
                $status = [int]$payload
                if ($status -eq 2) { return }
                if ($status -eq 3) {
                    $detail = Send 'SNAPSHOT ERROR'
                    throw "Snapshot $action failed: $detail"
                }
            }
            Start-Sleep -Milliseconds 250
        }
        throw "Snapshot $action timed out."
    }

    function StartSnapshot([string]$action, [string]$name) {
        $line = "SNAPSHOT $action $(Encode $name)"
        $deadline = (Get-Date).AddSeconds(30)
        while ($true) {
            $payload = Send $line
            if ($payload -eq '-1' -and (Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 500
                continue
            }
            break
        }
        WaitSnapshot $action
    }

    function Capture([string]$name) {
        $before = (Get-Date).AddSeconds(-1)
        $null = Send 'SCREENSHOT'
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline) {
            $shot = Get-ChildItem $shots -Filter '*.png' |
                Where-Object { $_.LastWriteTime -ge $before } |
                Sort-Object LastWriteTime -Descending |
                Select-Object -First 1
            if ($shot -and $shot.Length -gt 4096) {
                Copy-Item $shot.FullName (Join-Path $work $name) -Force
                Remove-Item $shot.FullName -Force -ErrorAction SilentlyContinue
                return
            }
            Start-Sleep -Milliseconds 150
        }
        throw "No screenshot was written for $name."
    }

    Start-Sleep -Seconds $BootSeconds
    Capture 'before.png'
    if (-not $SkipSnapshot) {
        StartSnapshot 'SAVE' 'snapshot-render'
        StartSnapshot 'LOAD' 'snapshot-render'
        Start-Sleep -Seconds 2
        $null = Send 'PAUSE 1'
        Start-Sleep -Milliseconds 500
        $null = Send 'STEP'
        Start-Sleep -Seconds 1
        $null = Send 'PAUSE 1'
        Start-Sleep -Milliseconds 500
        Capture 'after.png'
    }
}
finally {
    try { if ($null -ne $writer) { $writer.WriteLine('STOP') } } catch { }
    try { if ($null -ne $reader) { $reader.Dispose() } } catch { }
    try { if ($null -ne $writer) { $writer.Dispose() } } catch { }
    try { if ($null -ne $client) { $client.Dispose() } } catch { }
    if ($null -ne $process -and -not $process.HasExited) {
        if (-not $process.WaitForExit(20000)) { $process.Kill($true) }
    }
    Remove-Item Env:\XGRID_CONTROL_FILE, Env:\XGRID_CONTROL_TOKEN `
        -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_DISABLE_STATISTICS, `
        Env:\XGRID_DISABLE_UPDATE_CHECK -ErrorAction SilentlyContinue
}

# The HDD copy is only needed while the core runs. Keeping four or five copies
# for a matrix fills the test disk; retain it only when a failure needs
# inspection.
if (-not $KeepHdd -and (Test-Path -LiteralPath $hdd)) {
    Remove-Item -LiteralPath $hdd -Force -ErrorAction SilentlyContinue
}

$before = Join-Path $work 'before.png'
$after = Join-Path $work 'after.png'
$beforeHash = (Get-FileHash $before -Algorithm SHA256).Hash
if ($SkipSnapshot) {
    Write-Output "renderer: $Renderer"
    Write-Output "before: sha256=$beforeHash"
    Write-Output 'RESULT: PASS (captured the still picture; snapshot check skipped)'
    exit 0
}
$afterHash = (Get-FileHash $after -Algorithm SHA256).Hash
Write-Output "renderer: $Renderer"
Write-Output "before: sha256=$beforeHash"
Write-Output "after:  sha256=$afterHash"
if ($beforeHash -eq $afterHash) {
    Write-Output 'RESULT: PASS (snapshot load left the picture byte-identical)'
    exit 0
}

if (-not $python) {
    throw 'Python and Pillow are required when the before/after pictures differ.'
}
$diffLines = & $python.Source (Join-Path $root 'scripts/frame-diff.py') $before $after 2>&1
$diffLines | ForEach-Object { Write-Output $_ }
$diffLine = $diffLines |
    Select-String -Pattern '^dmean=\(([0-9.]+),([0-9.]+),([0-9.]+)\) peak=([0-9]+) changed=([0-9.]+)%' |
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
if ($maxMean -le $MaxMeanDifference -and
    $peak -le $MaxPeakDifference -and
    $changed -le $MaxChangedPercent) {
    Write-Output ('RESULT: PASS (mean {0:F2}, peak {1}, changed {2:F2}%)' -f
        $maxMean, $peak, $changed)
    exit 0
}

Write-Output ('RESULT: FAIL (mean {0:F2}, peak {1}, changed {2:F2}%; limits {3:F2}, {4}, {5:F2}%)' -f
    $maxMean, $peak, $changed, $MaxMeanDifference, $MaxPeakDifference,
    $MaxChangedPercent)
exit 1
