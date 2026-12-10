# Verify that the core reports the presentation mode it actually selected.
#
# STATS must not echo the requested present.mode. A VRR request that falls back
# to mailbox or FIFO has to report mailbox or vsync; only an immediate
# presentation selected for a VRR request reports VRR. For each mode the script
# starts the core with a visible Vulkan window, reads the swapchain log line and
# the extended STATS block, and requires the two to agree.
#
# Usage:
#   pwsh -File scripts/present-mode-check.ps1
#   pwsh -File scripts/present-mode-check.ps1 -Modes vsync,vrr -Seconds 6
param(
    [string[]]$Modes = @('vsync', 'mailbox', 'immediate', 'vrr'),
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$WorkDir = 'wt-data/present-mode',
    [string]$Core = 'core/dist/XGridCore.exe',
    [int]$Seconds = 4,
    [switch]$KeepHdd
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# `pwsh -File` passes "-Modes vsync,vrr" as one literal string.
$Modes = @($Modes |
    ForEach-Object { $_ -split ',' } |
    ForEach-Object { $_.Trim() } |
    Where-Object { $_ })
foreach ($mode in $Modes) {
    if ($mode -notin @('vsync', 'mailbox', 'immediate', 'vrr')) {
        throw "Unsupported presentation mode '$mode'."
    }
}

if (-not (Test-Path $Core)) {
    throw "Missing core: $Core"
}
if (-not (Test-Path (Join-Path $FirmwareDir 'Complex_4627.bin'))) {
    throw "Missing firmware in $FirmwareDir"
}
if (-not (Test-Path $Hdd)) {
    throw "Missing hard-disk image: $Hdd"
}
if ($Seconds -lt 1) {
    throw 'Seconds must be positive.'
}

$firmware = (Resolve-Path $FirmwareDir).Path
$hddSource = (Resolve-Path $Hdd).Path
$work = if ([IO.Path]::IsPathRooted($WorkDir)) {
    $WorkDir
} else {
    Join-Path $root $WorkDir
}
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null

$expected = @{
    vsync = 1
    mailbox = 2
    immediate = 3
}
$results = @()

foreach ($mode in $Modes) {
    $run = Join-Path $work $mode
    New-Item -ItemType Directory -Force $run | Out-Null
    $hddPath = Join-Path $run 'hdd.qcow2'
    Copy-Item $hddSource $hddPath -Force
    $config = Join-Path $run 'xemu.toml'
    $portFile = Join-Path $run 'control.port'
    $stdout = Join-Path $run 'stdout.log'
    $stderr = Join-Path $run 'stderr.log'
    $token = [Guid]::NewGuid().ToString('N')
    function Toml([string]$path) {
        return $path.Replace('\', '/').Replace("'", "''")
    }
    @"
[general]
show_welcome = false
skip_boot_anim = true

[display]
renderer = 'VULKAN'

[display.window]
startup_size = '640x480'
last_width = 640
last_height = 480
vsync = false

[audio]
use_dsp = false

[sys]
mem_limit = '64'
avpack = 'hdtv'

[sys.files]
bootrom_path = '$(Toml (Join-Path $firmware 'mcpx_1.0.bin'))'
flashrom_path = '$(Toml (Join-Path $firmware 'Complex_4627.bin'))'
eeprom_path = '$(Toml (Join-Path $firmware 'eeprom.bin'))'
hdd_path = '$(Toml $hddPath)'
"@ | Set-Content $config -NoNewline

    $env:XGRID_CONTROL_FILE = $portFile
    $env:XGRID_CONTROL_TOKEN = $token
    $env:XGRID_DISABLE_STATISTICS = '1'
    $env:XGRID_DISABLE_UPDATE_CHECK = '1'
    Remove-Item $portFile -Force -ErrorAction SilentlyContinue
    $process = Start-Process -FilePath (Resolve-Path $Core).Path `
        -ArgumentList @(
            '-config_path', $config,
            '--audio', 'none',
            '-xgrid-config', "present.mode=$mode",
            '-xgrid-config', 'present.fps-limit=0'
        ) `
        -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $client = $null
    $reader = $null
    $writer = $null
    try {
        $deadline = (Get-Date).AddSeconds(90)
        while (-not (Test-Path $portFile) -and (Get-Date) -lt $deadline) {
            if ($process.HasExited) {
                $tail = Get-Content $stderr -Tail 20 -ErrorAction SilentlyContinue
                throw "The core exited while starting ($($process.ExitCode)).`n$($tail -join "`n")"
            }
            Start-Sleep -Milliseconds 200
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
        if ($reader.ReadLine() -ne 'OK') {
            throw 'Control authentication failed.'
        }

        Start-Sleep -Seconds $Seconds
        $writer.WriteLine('STATS')
        $reply = $reader.ReadLine()
        if ($null -eq $reply -or -not $reply.StartsWith('OK ')) {
            throw "The core did not return STATS: $reply"
        }
        $stats = [Convert]::FromBase64String($reply.Substring(3))
        if ($stats.Length -lt 176) {
            throw "The STATS payload is $($stats.Length) bytes, expected at least 176."
        }
        $presentMode = [BitConverter]::ToUInt32($stats, 168)
        $hdrMode = [BitConverter]::ToUInt32($stats, 172)

        $null = $writer.WriteLine('STOP')
        $writer.Dispose()
        $writer = $null
        if (-not $process.WaitForExit(15000)) {
            $process.Kill($true)
        }

        $log = Get-Content $stderr -Raw -ErrorAction SilentlyContinue
        $swapchain = [regex]::Matches(
            $log,
            '\[vk present\] swapchain \d+x\d+ format=\d+ images=\d+ mode=(\w+) requested=(\w+) hdr=(\d+) wait=(\d+)')
        if ($swapchain.Count -eq 0) {
            throw 'The core did not log a Vulkan swapchain.'
        }
        $last = $swapchain[$swapchain.Count - 1]
        $resolvedName = $last.Groups[1].Value
        $requestedName = $last.Groups[2].Value
        $resolvedHdr = [int]$last.Groups[3].Value
        if ($requestedName -ne $mode) {
            throw "The core logged requested=$requestedName for $mode."
        }

        $expectedMode = if ($resolvedName -eq 'immediate' -and $mode -eq 'vrr') {
            4
        } elseif ($resolvedName -eq 'vsync' -or $resolvedName -eq 'fifo') {
            1
        } elseif ($resolvedName -eq 'mailbox') {
            2
        } elseif ($resolvedName -eq 'immediate') {
            3
        } else {
            throw "Unknown resolved presentation mode '$resolvedName'."
        }
        if ($presentMode -ne $expectedMode) {
            throw "STATS reported present mode $presentMode, expected $expectedMode for '$resolvedName'."
        }
        if ($hdrMode -ne $resolvedHdr) {
            throw "STATS reported HDR mode $hdrMode, expected $resolvedHdr."
        }

        $results += [pscustomobject]@{
            Requested = $mode
            Resolved = $resolvedName
            StatsMode = $presentMode
            Wait = [int]$last.Groups[4].Value
        }
    }
    finally {
        try { if ($null -ne $writer) { $writer.WriteLine('STOP'); $writer.Dispose() } } catch { }
        try { if ($null -ne $reader) { $reader.Dispose() } } catch { }
        try { if ($null -ne $client) { $client.Dispose() } } catch { }
        if ($process -and -not $process.HasExited) {
            if (-not $process.WaitForExit(10000)) {
                $process.Kill($true)
            }
        }
        if (-not $KeepHdd -and (Test-Path -LiteralPath $hddPath)) {
            Remove-Item -LiteralPath $hddPath -Force -ErrorAction SilentlyContinue
        }
        Remove-Item Env:\XGRID_CONTROL_FILE, Env:\XGRID_CONTROL_TOKEN, `
            Env:\XGRID_DISABLE_STATISTICS, Env:\XGRID_DISABLE_UPDATE_CHECK `
            -ErrorAction SilentlyContinue
    }

    Start-Sleep -Seconds 2
}

$results | Format-Table Requested, Resolved, StatsMode, Wait -AutoSize | Out-String | Write-Output
Write-Output 'RESULT: PASS (STATS reports the resolved presentation mode)'
exit 0
