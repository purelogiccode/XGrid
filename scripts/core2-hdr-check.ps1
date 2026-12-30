# Verify Core2 HDR presentation and SDR capture parity.
#
# Runs the same still scene in SDR, HDR10 and scRGB through XGridCore2, reads
# the swapchain log to check the requested HDR mode and format, and requires
# the core-owned SDR screenshot to be byte-identical across modes. On a host
# without Windows HDR enabled for the display, pass -AllowSdrFallback to accept
# the logged SDR fallback while still checking screenshot parity. On an
# HDR-enabled display omit it to require HDR10 and scRGB to reach the swapchain.
#
# Usage (Windows, after enabling Windows HDR for the game display):
#   pwsh -File scripts/core2-hdr-check.ps1
#   pwsh -File scripts/core2-hdr-check.ps1 -AllowSdrFallback
param(
    [string]$Exe = '',
    [string]$Disc = 'data/test-samples/corpus/xgu-distance_fog_ffp.iso',
    [int]$BootSeconds = 3,
    [string]$WorkDir = 'wt-data/core2-hdr',
    [int]$PaperWhiteNits = 200,
    [int]$PeakWhiteNits = 1000,
    [switch]$AllowSdrFallback
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $IsWindows) {
    throw 'HDR presentation is a Windows Vulkan path; run this check on the HDR host.'
}
if ($PaperWhiteNits -lt 100 -or $PaperWhiteNits -gt 1000) {
    throw 'Use paper white between 100 and 1000 nits.'
}
if ($PeakWhiteNits -lt 400 -or $PeakWhiteNits -gt 4000 -or $PeakWhiteNits -lt $PaperWhiteNits) {
    throw 'Use peak white between 400 and 4000 nits and at least paper white.'
}
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root 'core/dist/xgrid2/XGridCore2.exe'
}
elseif (-not [System.IO.Path]::IsPathRooted($Exe)) {
    $Exe = Join-Path $root $Exe
}
if (-not (Test-Path $Exe)) {
    throw "Missing Core2 executable: $Exe. Build it with scripts/build-native-xbased.ps1."
}
$Exe = (Resolve-Path $Exe).Path
if (-not [System.IO.Path]::IsPathRooted($Disc)) {
    $Disc = Join-Path $root $Disc
}
if (-not (Test-Path $Disc)) {
    throw "Missing test disc: $Disc."
}
$Disc = (Resolve-Path $Disc).Path
$work = if ([System.IO.Path]::IsPathRooted($WorkDir)) { $WorkDir } else { Join-Path $root $WorkDir }
New-Item -ItemType Directory -Force $work | Out-Null

function Decode-ControlText([string]$Reply) {
    if (-not $Reply.StartsWith('OK ')) {
        throw "Expected an OK text reply, got: $Reply"
    }
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Reply.Substring(3)))
}

function Stop-Core([System.Diagnostics.Process]$Process) {
    if ($Process.HasExited) { return }
    $Process.Kill()
    $Process.WaitForExit(5000) | Out-Null
}

function Invoke-CoreRun([string]$Name, [string]$Mode, [int]$Code, [int[]]$Formats) {
    $modeWork = Join-Path $work $Name
    if (Test-Path $modeWork) {
        Remove-Item -Recurse -Force $modeWork
    }
    $dataDir = Join-Path $modeWork 'data'
    $shotsDir = Join-Path $modeWork 'shots'
    New-Item -ItemType Directory -Force $dataDir, $shotsDir | Out-Null
    $portFile = Join-Path $modeWork 'control.port'
    $token = [Guid]::NewGuid().ToString('N')
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $Exe
    $psi.WorkingDirectory = $modeWork
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    foreach ($argument in @(
        '--data-dir', $dataDir,
        '--screenshot-dir', $shotsDir,
        '--width', '960', '--height', '540',
        '--hdr-mode', $Mode,
        '--paper-white', [string]$PaperWhiteNits,
        '--peak-white', [string]$PeakWhiteNits,
        $Disc)) {
        $psi.ArgumentList.Add($argument)
    }
    $psi.Environment['XGRID_CONTROL_FILE'] = $portFile
    $psi.Environment['XGRID_CONTROL_TOKEN'] = $token

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $psi
    $stdoutTask = $null
    $stderrTask = $null
    $client = $null
    $reader = $null
    $writer = $null
    $failure = $null
    $started = [DateTime]::UtcNow
    try {
        if (-not $process.Start()) {
            throw 'XGridCore2 did not start.'
        }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        while (-not (Test-Path $portFile) -or (Get-Item $portFile).Length -eq 0) {
            if ($process.HasExited) {
                throw "XGridCore2 exited before opening the control channel (exit $($process.ExitCode))."
            }
            if ([DateTime]::UtcNow -ge $deadline) {
                throw "Timed out waiting for the control channel file $portFile."
            }
            Start-Sleep -Milliseconds 50
        }
        $portText = (Get-Content $portFile -Raw).Trim()
        $port = 0
        if (-not [int]::TryParse($portText, [ref]$port) -or $port -le 0) {
            throw "Invalid control port '$portText'."
        }
        $client = [System.Net.Sockets.TcpClient]::new()
        $client.Connect('127.0.0.1', $port)
        $stream = $client.GetStream()
        $stream.ReadTimeout = 30000
        $stream.WriteTimeout = 30000
        $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8)
        $writer = [System.IO.StreamWriter]::new($stream, [System.Text.UTF8Encoding]::new($false))
        $writer.NewLine = "`n"
        $writer.AutoFlush = $true
        function Send-Control([string]$Line) {
            $writer.WriteLine($Line)
            $reply = $reader.ReadLine()
            if ($null -eq $reply) { throw 'The control channel closed unexpectedly.' }
            return $reply
        }

        $hello = Send-Control "HELLO $token"
        if (-not $hello.StartsWith('OK')) { throw "HELLO failed: $hello" }
        $statsOk = $false
        while ([DateTime]::UtcNow -lt $deadline) {
            $stats = Send-Control 'STATS'
            if ($stats.StartsWith('OK ')) {
                $statsOk = $true
                break
            }
            Start-Sleep -Milliseconds 100
        }
        if (-not $statsOk) { throw 'Timed out waiting for STATS.' }

        Start-Sleep -Seconds $BootSeconds
        $shot = Send-Control 'SCREENSHOT'
        if (-not $shot.StartsWith('OK')) { throw "SCREENSHOT failed: $shot" }
        $shotDeadline = [DateTime]::UtcNow.AddSeconds(10)
        $png = $null
        while ([DateTime]::UtcNow -lt $shotDeadline) {
            $png = Get-ChildItem -LiteralPath $shotsDir -Filter '*.png' -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTimeUtc -Descending |
                Select-Object -First 1
            if ($null -ne $png -and $png.Length -gt 0) { break }
            Start-Sleep -Milliseconds 100
        }
        if ($null -eq $png -or $png.Length -eq 0) {
            throw 'The core did not write a screenshot.'
        }
        # The core's quick-exit teardown needs a moment; wait before stopping it.
        Start-Sleep -Milliseconds 2500
        $quit = Send-Control 'QUIT'
        if (-not $quit.StartsWith('OK')) { throw "QUIT failed: $quit" }
        if (-not $process.WaitForExit(10000)) {
            throw 'XGridCore2 did not exit after QUIT.'
        }
    }
    catch {
        $failure = $_
        if ($null -ne $process -and -not $process.HasExited) {
            Stop-Core $process
        }
    }
    finally {
        if ($null -ne $writer) { $writer.Dispose() }
        if ($null -ne $reader) { $reader.Dispose() }
        if ($null -ne $client) { $client.Dispose() }
        if ($null -ne $process -and -not $process.HasExited) {
            Stop-Core $process
        }
    }

    $stdout = if ($null -ne $stdoutTask) { $stdoutTask.GetAwaiter().GetResult() } else { '' }
    $stderr = if ($null -ne $stderrTask) { $stderrTask.GetAwaiter().GetResult() } else { '' }
    $log = $stderr + $stdout
    $logPath = Join-Path $modeWork 'core.log'
    Set-Content -Path $logPath -Value $log -Encoding utf8
    if ($null -ne $failure) {
        Write-Output (($log -split "`r?`n" | Select-Object -Last 30) -join "`n")
        throw "$Name run failed: $($failure.Exception.Message) Log: $logPath"
    }
    if ($process.ExitCode -ne 0) {
        throw "$Name run exited with $($process.ExitCode). Log: $logPath"
    }

    $swapchain = Select-String -Path $logPath -Pattern 'present: swapchain .* format (\d+) hdr=(\d+)' |
        Select-Object -Last 1
    if ($null -eq $swapchain) {
        throw "$Name run did not report a swapchain. Log: $logPath"
    }
    $actualHdr = [int]$swapchain.Matches[0].Groups[2].Value
    $actualFormat = [int]$swapchain.Matches[0].Groups[1].Value
    if ($actualHdr -ne $Code) {
        $fellBackToSdr = $AllowSdrFallback -and $actualHdr -eq 0 -and
            ($log -match 'HDR is not enabled for this display' -or
             $log -match '(HDR10|scRGB) surface format unavailable')
        if (-not ($Code -ne 0 -and $fellBackToSdr)) {
            $tail = ($log -split "`r?`n" | Select-Object -Last 20) -join "`n"
            throw ("$Name requested HDR mode $Code but selected $actualHdr.`n$tail")
        }
    }
    if ($actualHdr -ne 0 -and $Formats.Count -gt 0 -and $actualFormat -notin $Formats) {
        throw "$Name selected swapchain format $actualFormat, expected one of $($Formats -join ', ')."
    }
    if ($actualHdr -eq 0 -and $Code -ne 0 -and -not $AllowSdrFallback) {
        throw "$Name did not activate HDR and -AllowSdrFallback was not set."
    }

    $hash = (Get-FileHash -LiteralPath $png.FullName -Algorithm SHA256).Hash
    return [pscustomobject]@{
        Name = $Name
        Hdr = $actualHdr
        Format = $actualFormat
        Swapchain = $swapchain.Line.Trim()
        Sha256 = $hash
        Log = $logPath
    }
}

$modes = @(
    [pscustomobject]@{ Name = 'sdr'; Mode = 'off'; Code = 0; Formats = @() },
    [pscustomobject]@{ Name = 'hdr10'; Mode = 'hdr10'; Code = 1; Formats = @(58, 64) },
    [pscustomobject]@{ Name = 'scrg'; Mode = 'scrg'; Code = 2; Formats = @(97) }
)
$results = @()
foreach ($mode in $modes) {
    Write-Output "== $($mode.Name) run =="
    Start-Sleep -Seconds 2
    $results += Invoke-CoreRun $mode.Name $mode.Mode $mode.Code $mode.Formats
}

$reference = $results[0].Sha256
$mismatch = @($results | Where-Object { $_.Sha256 -ne $reference })
foreach ($result in $results) {
    Write-Output ("{0,-6} hdr={1} format={2} sha256={3}" -f
        $result.Name, $result.Hdr, $result.Format, $result.Sha256)
}
if ($mismatch.Count -gt 0) {
    Write-Output 'RESULT: FAIL (the SDR capture changed when HDR output was enabled)'
    exit 1
}
if ($results[1].Hdr -eq 1 -and $results[2].Hdr -eq 2) {
    Write-Output 'RESULT: PASS (HDR10 and scRGB active; SDR captures byte-identical)'
}
else {
    Write-Output 'RESULT: PASS (requested HDR modes fell back to SDR; SDR captures byte-identical)'
}
exit 0
