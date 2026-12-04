# Long-running core soak: snapshots, disc changes, presentation switches and
# OpenGL/Vulkan relaunches with a bounded-memory check.
#
# The core runs from a private copy of the HDD image, so snapshots and disc
# changes never touch the development data. Each cycle saves and reloads a
# snapshot, optionally ejects and reloads the disc, changes the presentation
# filter and overlay, and samples the process's private memory. After
# -CyclesPerSegment cycles the core is stopped and relaunched with the next
# renderer; the saved snapshot is loaded into the new process.
#
# The first -WarmupCycles samples of every segment are ignored. A segment fails
# when its private memory grows by more than -MaxGrowthMB after warmup. Set
# -MaxMemoryMB to add an absolute cap; 0 disables it.
#
# Known finding (December 2026): the OpenGL renderer grows by about 147 MB per
# snapshot load in a save/load loop, while Vulkan and NULL stay flat. The growth
# check reports it; use -Renderers VULKAN for a bounded long run until the
# OpenGL growth is fixed.
#
# Usage (from the repository root, after a Release build and a native core):
#   pwsh -File scripts/core-soak.ps1 -Minutes 20
#   pwsh -File scripts/core-soak.ps1 -Minutes 2 -CyclesPerSegment 2 -WarmupCycles 0 -Keep
#   pwsh -File scripts/core-soak.ps1 -Cycles 100 -Renderers OPENGL -NoDiscChanges
#
# The core path is xemu/dist/XGridCore.exe on Windows and xemu/dist/XGridCore
# elsewhere. Run scripts/build-native-xemu.* first.
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Firmware = 'data/xemu',
    [string]$Hdd = '',
    [int]$Minutes = 20,
    [int]$Cycles = 0,
    [int]$CyclesPerSegment = 25,
    [int]$WarmupCycles = 3,
    [int]$BootSeconds = 10,
    [string]$Renderers = 'OPENGL,VULKAN',
    [string]$Snapshot = 'xgrid-soak',
    [int]$DiscEvery = 1,
    [switch]$NoDiscChanges,
    [switch]$NoPresentationChanges,
    [int]$MaxGrowthMB = 256,
    [int]$MaxMemoryMB = 0,
    [string]$WorkDir = 'wt-data/core-soak',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if ($Minutes -lt 1 -and $Cycles -lt 1) {
    throw 'Set -Minutes or -Cycles to a positive value.'
}
if ($CyclesPerSegment -lt 1 -or $DiscEvery -lt 1 -or $WarmupCycles -lt 0) {
    throw 'CyclesPerSegment and DiscEvery must be positive; WarmupCycles cannot be negative.'
}
if ($BootSeconds -lt 1) {
    throw 'BootSeconds must be positive.'
}
if ($Snapshot.Length -eq 0 -or $Snapshot.Length -gt 255) {
    throw 'Snapshot must be from 1 to 255 characters.'
}
$rendererList = @($Renderers.Split(',') |
    ForEach-Object { $_.Trim().ToUpperInvariant() } |
    Where-Object { $_.Length -gt 0 })
if ($rendererList.Count -eq 0) {
    throw 'Renderers is empty.'
}
foreach ($renderer in $rendererList) {
    if ($renderer -notin @('OPENGL', 'VULKAN', 'NULL')) {
        throw "Unsupported renderer '$renderer' (use OPENGL, VULKAN or NULL)."
    }
}

$core = if ($IsWindows) { 'xemu/dist/XGridCore.exe' } else { 'xemu/dist/XGridCore' }
if (-not (Test-Path $core)) {
    throw "Missing core: $core. Build it first with scripts/build-native-xemu.*."
}
$fw = (Resolve-Path $Firmware).Path
$hddSource = if ($Hdd) { (Resolve-Path $Hdd).Path } else { Join-Path $fw 'xbox_hdd.qcow2' }
foreach ($file in @(
    (Join-Path $fw 'Complex_4627.bin'),
    (Join-Path $fw 'mcpx_1.0.bin'),
    (Join-Path $fw 'eeprom.bin'),
    $hddSource)) {
    if (-not (Test-Path $file)) {
        throw "Missing $file"
    }
}
$discPath = if ($Disc) {
    (Resolve-Path $Disc).Path
} else {
    ''
}

$work = Join-Path $root $WorkDir
if (-not $Keep) {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force $work | Out-Null
$dumps = Join-Path $work 'dumps'
New-Item -ItemType Directory -Force $dumps | Out-Null
$hdd = Join-Path $work 'xbox_hdd.qcow2'
if (-not (Test-Path $hdd)) {
    Write-Host "copying the hard disk image to $hdd ..."
    Copy-Item $hddSource $hdd -Force
}
$configPath = Join-Path $work 'xemu.toml'
$portFile = Join-Path $work 'control.port'
$token = [Guid]::NewGuid().ToString('N')
$script:process = $null
$script:client = $null
$script:reader = $null
$script:writer = $null

function ConvertTo-TomlPath([string]$path) {
    return $path.Replace('\', '/').Replace("'", "''")
}

function Write-CoreConfig([string]$renderer) {
    $bootRom = ConvertTo-TomlPath (Join-Path $fw 'mcpx_1.0.bin')
    $flashRom = ConvertTo-TomlPath (Join-Path $fw 'Complex_4627.bin')
    $eeprom = ConvertTo-TomlPath (Join-Path $fw 'eeprom.bin')
    $hddToml = ConvertTo-TomlPath $hdd
    $discToml = if ($discPath) { ConvertTo-TomlPath $discPath } else { '' }
    @"
[general]
show_welcome = false
[general.updates]
check = false
[display]
renderer = '$renderer'
[display.window]
startup_size = 'last_used'
last_width = 640
last_height = 480
vsync = false
[display.ui]
show_menubar = false
show_notifications = false
[audio]
use_dsp = true
[sys]
mem_limit = '64'
avpack = 'hdtv'
[sys.files]
bootrom_path = '$bootRom'
flashrom_path = '$flashRom'
eeprom_path = '$eeprom'
hdd_path = '$hddToml'
"@ | Set-Content -Path $configPath -NoNewline
    if ($discToml) {
        Add-Content -Path $configPath -Value "`ndvd_path = '$discToml'" -NoNewline
    }
}

function Encode([string]$text) {
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
}

function Decode([string]$text) {
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($text))
}

function Send([string]$line) {
    if ($null -eq $script:writer) {
        throw 'the control channel is not connected'
    }
    $script:writer.WriteLine($line)
    $reply = $script:reader.ReadLine()
    if ($null -eq $reply) {
        throw "the core closed the control channel after '$line'"
    }
    if ($reply -eq 'OK') {
        return [pscustomobject]@{ Ok = $true; Payload = '' }
    }
    if ($reply.StartsWith('OK ')) {
        return [pscustomobject]@{ Ok = $true; Payload = $reply.Substring(3) }
    }
    if ($reply.StartsWith('ERR ')) {
        return [pscustomobject]@{ Ok = $false; Payload = $reply.Substring(4) }
    }
    throw "unexpected control reply for '$line': $reply"
}

function Get-ErrorText([string]$query) {
    $result = Send $query
    if ($result.Ok -and $result.Payload) {
        return Decode $result.Payload
    }
    return ''
}

function Wait-CoreState([string]$query, [string]$errorQuery, [int]$timeoutSeconds) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    do {
        $result = Send $query
        if (-not $result.Ok) {
            throw "$query failed: $($result.Payload)"
        }
        $state = [int]$result.Payload
        if ($state -eq 3) {
            $detail = Get-ErrorText $errorQuery
            throw "$query failed: $detail"
        }
        if ($state -eq 2) {
            return
        }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "$query timed out after $timeoutSeconds seconds"
}

function Start-SnapshotRequest([string]$action, [string]$name) {
    $line = "SNAPSHOT $action $(Encode $name)"
    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        $result = Send $line
        if ($result.Ok) {
            break
        }
        if ($result.Payload -eq '-1' -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
            continue
        }
        throw "SNAPSHOT $action failed: $($result.Payload)"
    }
    Wait-CoreState 'SNAPSHOT STATUS' 'SNAPSHOT ERROR' 180
}

function Start-DiscRequest([string]$action, [string]$path = '') {
    $line = "DISC $action"
    if ($path) {
        $line += " $(Encode $path)"
    }
    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        $result = Send $line
        if ($result.Ok) {
            break
        }
        if ($result.Payload -eq '-1' -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
            continue
        }
        throw "DISC $action failed: $($result.Payload)"
    }
    Wait-CoreState 'DISC STATUS' 'DISC ERROR' 60
}

function Start-Core([string]$renderer, [int]$segment) {
    Write-CoreConfig $renderer
    Remove-Item $portFile -Force -ErrorAction SilentlyContinue
    $env:XGRID_CONTROL_FILE = $portFile
    $env:XGRID_CONTROL_TOKEN = $token
    $env:XGRID_DISABLE_STATISTICS = '1'
    $env:XGRID_DISABLE_UPDATE_CHECK = '1'
    $env:XGRID_CRASH_DIR = $dumps
    $arguments = @(
        '-config_path', $configPath,
        '--audio', 'none'
    )
    $startInfo = @{
        FilePath = (Resolve-Path $core).Path
        ArgumentList = $arguments
        PassThru = $true
        RedirectStandardOutput = (Join-Path $work "core-$segment.out")
        RedirectStandardError = (Join-Path $work "core-$segment.err")
    }
    if ($IsWindows) {
        $startInfo.WindowStyle = 'Minimized'
    }
    $script:process = Start-Process @startInfo

    $deadline = (Get-Date).AddSeconds(90)
    while (-not (Test-Path $portFile) -and (Get-Date) -lt $deadline) {
        if ($script:process.HasExited) {
            throw "the core exited while starting ($renderer, exit $($script:process.ExitCode))"
        }
        Start-Sleep -Milliseconds 250
    }
    if (-not (Test-Path $portFile)) {
        $log = Join-Path $work "core-$segment.err"
        throw "the core did not write the control port ($renderer); see $log"
    }

    $port = [int](Get-Content $portFile -Raw).Trim()
    $script:client = [Net.Sockets.TcpClient]::new()
    $script:client.Connect('127.0.0.1', $port)
    $stream = $script:client.GetStream()
    $utf8 = [Text.UTF8Encoding]::new($false)
    $script:reader = [IO.StreamReader]::new($stream, $utf8)
    $script:writer = [IO.StreamWriter]::new($stream, $utf8)
    $script:writer.NewLine = "`n"
    $script:writer.AutoFlush = $true
    $script:writer.WriteLine("HELLO $token")
    if ($script:reader.ReadLine() -ne 'OK') {
        throw 'control authentication failed'
    }
    Start-Sleep -Seconds $BootSeconds
    Write-Host "started $renderer (segment $segment, pid $($script:process.Id))"
}

function Stop-Core {
    if ($null -ne $script:writer) {
        try { $script:writer.WriteLine('STOP') } catch { }
    }
    if ($null -ne $script:reader) {
        try { $script:reader.Dispose() } catch { }
        $script:reader = $null
    }
    if ($null -ne $script:writer) {
        try { $script:writer.Dispose() } catch { }
        $script:writer = $null
    }
    if ($null -ne $script:client) {
        try { $script:client.Dispose() } catch { }
        $script:client = $null
    }
    if ($null -ne $script:process) {
        if (-not $script:process.HasExited) {
            if (-not $script:process.WaitForExit(20000)) {
                $script:process.Kill($true)
                $null = $script:process.WaitForExit(10000)
            }
        }
        $script:process.Dispose()
        $script:process = $null
    }
    Remove-Item Env:\XGRID_CONTROL_FILE, Env:\XGRID_CONTROL_TOKEN -ErrorAction SilentlyContinue
}

function Get-MemorySample([int]$cycle, [int]$segment, [string]$renderer) {
    if ($null -eq $script:process -or $script:process.HasExited) {
        $code = if ($null -ne $script:process) { $script:process.ExitCode } else { 'none' }
        throw "the core exited during cycle $cycle (exit $code)"
    }
    $script:process.Refresh()
    $working = $script:process.WorkingSet64 / 1MB
    $private = 0.0
    try {
        $private = $script:process.PrivateMemorySize64 / 1MB
    } catch {
        $private = $working
    }
    if ($private -le 0) {
        $private = $working
    }
    return [pscustomobject]@{
        cycle = $cycle
        segment = $segment
        renderer = $renderer
        privateMB = [math]::Round($private, 1)
        workingMB = [math]::Round($working, 1)
        utc = (Get-Date).ToUniversalTime().ToString('o')
    }
}

$samples = [Collections.Generic.List[object]]::new()
$cyclesDone = 0
$segment = 0
$rendererIndex = 0
$segmentCycles = 0
$hasSnapshot = $false
$renderer = ''
$deadline = (Get-Date).AddMinutes($Minutes)
$started = Get-Date

Write-Host "core soak: $Minutes minute(s), $($rendererList -join '/'), snapshot '$Snapshot'"
Write-Host "work: $work"

try {
    while ($true) {
        if ($Cycles -gt 0) {
            if ($cyclesDone -ge $Cycles) { break }
        } elseif ((Get-Date) -ge $deadline) {
            break
        }

        if ($null -eq $script:process -or $script:process.HasExited) {
            $renderer = $rendererList[$rendererIndex]
            $segment++
            $segmentCycles = 0
            Start-Core $renderer $segment
            if ($hasSnapshot) {
                Start-SnapshotRequest 'LOAD' $Snapshot
            } else {
                Start-SnapshotRequest 'SAVE' $Snapshot
                $hasSnapshot = $true
            }
        }

        $cyclesDone++
        $segmentCycles++
        Start-SnapshotRequest 'SAVE' $Snapshot
        if (-not $NoDiscChanges -and $discPath -and
            ($cyclesDone % $DiscEvery) -eq 0) {
            Start-DiscRequest 'EJECT'
            Start-DiscRequest 'LOAD' $discPath
        }
        $filter = $cyclesDone % 13
        if (-not $NoPresentationChanges) {
            $null = Send "DISPLAY FILTER $filter"
            $null = Send "DISPLAY OVERLAY $($cyclesDone % 2)"
            $null = Send "DISPLAY DIAGNOSTIC $(($cyclesDone + 1) % 2)"
        }
        Start-SnapshotRequest 'LOAD' $Snapshot
        Start-Sleep -Milliseconds 500
        $ping = Send 'PING'
        if (-not $ping.Ok) {
            throw "PING failed after cycle $cyclesDone"
        }
        $stats = Send 'STATS'
        if (-not $stats.Ok) {
            throw "STATS failed after cycle $cyclesDone"
        }

        $sample = Get-MemorySample $cyclesDone $segment $renderer
        $samples.Add($sample)
        Write-Host ("cycle {0} seg {1} {2} private={3:F1}MB working={4:F1}MB" -f
            $sample.cycle, $sample.segment, $sample.renderer,
            $sample.privateMB, $sample.workingMB)

        if ($segmentCycles -ge $CyclesPerSegment) {
            Stop-Core
            $rendererIndex = ($rendererIndex + 1) % $rendererList.Count
            Start-Sleep -Seconds 2
        }
    }
} finally {
    Stop-Core
}

if ($samples.Count -eq 0) {
    throw 'The soak produced no samples.'
}

$failures = [Collections.Generic.List[string]]::new()
$segments = @()
foreach ($group in ($samples | Group-Object segment)) {
    $post = @($group.Group | Select-Object -Skip $WarmupCycles)
    if ($post.Count -eq 0) {
        $segments += [pscustomobject]@{
            segment = [int]$group.Name
            renderer = $group.Group[0].renderer
            samples = $group.Count
            growthMB = 0.0
            peakMB = ($group.Group | Measure-Object privateMB -Maximum).Maximum
            measured = $false
        }
        continue
    }
    $first = [double]$post[0].privateMB
    $last = [double]$post[-1].privateMB
    $min = ($post | Measure-Object privateMB -Minimum).Minimum
    $max = ($post | Measure-Object privateMB -Maximum).Maximum
    $growth = [math]::Round($max - $min, 1)
    $peak = [math]::Round($max, 1)
    $delta = [math]::Round($last - $first, 1)
    $segments += [pscustomobject]@{
        segment = [int]$group.Name
        renderer = $group.Group[0].renderer
        samples = $group.Count
        growthMB = $growth
        deltaMB = $delta
        peakMB = $peak
        measured = $true
    }
    if ($growth -gt $MaxGrowthMB -or $delta -gt $MaxGrowthMB) {
        $failures.Add(
            "segment $($group.Name) grew by $growth MB " +
            "(delta $delta MB, limit $MaxGrowthMB MB)")
    }
    if ($MaxMemoryMB -gt 0 -and $peak -gt $MaxMemoryMB) {
        $failures.Add("segment $($group.Name) peaked at $peak MB (limit $MaxMemoryMB MB)")
    }
}

$summary = [ordered]@{
    result = if ($failures.Count -eq 0) { 'pass' } else { 'fail' }
    startedUtc = $started.ToUniversalTime().ToString('o')
    finishedUtc = (Get-Date).ToUniversalTime().ToString('o')
    durationSeconds = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
    cycles = $cyclesDone
    segments = $segments.Count
    renderers = @($rendererList)
    snapshot = $Snapshot
    discChanges = -not $NoDiscChanges
    limits = [ordered]@{
        maxGrowthMB = $MaxGrowthMB
        maxMemoryMB = $MaxMemoryMB
        warmupCycles = $WarmupCycles
    }
    failures = @($failures)
    segmentSummary = $segments
    samples = $samples
}
$reportPath = Join-Path $work 'soak.json'
$summary | ConvertTo-Json -Depth 8 | Set-Content $reportPath
Write-Host "report: $reportPath"

$segments | Format-Table segment, renderer, samples, growthMB, peakMB
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Output "FAIL: $_" }
    throw "The core soak exceeded its memory bound. See $reportPath."
}

Write-Host ("PASS: {0} cycles over {1} segment(s), peak {2:F1} MB, growth {3:F1} MB" -f
    $cyclesDone, $segments.Count,
    ($segments | Measure-Object peakMB -Maximum).Maximum,
    ($segments | Measure-Object growthMB -Maximum).Maximum)
