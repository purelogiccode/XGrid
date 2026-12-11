# Product-level compatibility check: launch the shell, boot a disc with the
# separate core process, capture the console picture with F8, and optionally
# probe input and save states.
#
# This is the Windows full-integration leg. Linux and macOS use the same
# separate-process path; use the platform-specific capture scripts there.
#
# Usage:
#   pwsh -File scripts/compat-shell-check.ps1 -Disc "E:\Microsoft Xbox\Game.chd" `
#       -Hdd "D:\Emulators\Xemu\xbox_hdd.qcow2"
#   pwsh -File scripts/compat-shell-check.ps1 -Disc <chd> -Hdd <qcow2> -InputProbe -SaveState
param(
    [Parameter(Mandatory = $true)][string]$Disc,
    [Parameter(Mandatory = $true)][string]$Hdd,
    [string]$Frontend = '',
    [string]$Core = '',
    [string]$FirmwareDir = '',
    [string]$WorkDir = '',
    [string]$Name = '',
    [int]$SettleSeconds = 25,
    [int]$TimeoutSeconds = 120,
    [switch]$InputProbe,
    [switch]$SaveState,
    [string]$Keys = 'START,A'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace Compat -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool PostMessage(System.IntPtr hWnd, uint Msg, System.IntPtr wParam, System.IntPtr lParam);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool SetForegroundWindow(System.IntPtr hWnd);
'@

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Frontend)) {
    $Frontend = Join-Path $root 'src\XGrid.Frontend.Avalonia\bin\Release\net11.0\XGrid.exe'
}
if ([string]::IsNullOrWhiteSpace($Core)) {
    $Core = Join-Path $root 'core\dist\XGridCore.exe'
}
if ([string]::IsNullOrWhiteSpace($FirmwareDir)) {
    $FirmwareDir = Join-Path $root 'data\xemu'
}
if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    $WorkDir = Join-Path $root 'wt-data\compat'
}
elseif (-not [System.IO.Path]::IsPathRooted($WorkDir)) {
    $WorkDir = Join-Path $root $WorkDir
}
foreach ($path in @($Disc, $Hdd, $Frontend, $Core)) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing $path" }
}
$firmware = @('Complex_4627.bin', 'mcpx_1.0.bin', 'eeprom.bin')
foreach ($file in $firmware) {
    if (-not (Test-Path (Join-Path $FirmwareDir $file))) { throw "Missing firmware: $file" }
}

$disc = (Resolve-Path -LiteralPath $Disc).Path
$hdd = (Resolve-Path -LiteralPath $Hdd).Path
$frontend = (Resolve-Path -LiteralPath $Frontend).Path
$core = (Resolve-Path -LiteralPath $Core).Path

if ([string]::IsNullOrWhiteSpace($Name)) {
    $Name = [System.IO.Path]::GetFileNameWithoutExtension($disc) -replace '[^A-Za-z0-9._-]+', '_'
}
if ($Name.Length -gt 80) { $Name = $Name.Substring(0, 80) }
$out = Join-Path $WorkDir $Name
$dataDir = Join-Path $out 'data'
$logs = Join-Path $out 'logs'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out, $dataDir, $logs | Out-Null
$stdout = Join-Path $out 'shell-stdout.txt'
$stderr = Join-Path $out 'shell-stderr.txt'

$env:XGRID_FRONTEND_DATA_DIR = $dataDir
$env:XGRID_LOG_DIRECTORY = $logs
$env:XGRID_FRONTEND_TRACE = '1'
$env:XGRID_DISABLE_BUG_REPORTS = '1'
$env:XGRID_DISABLE_STATISTICS = '1'
$env:XGRID_DISABLE_UPDATE_CHECKS = '1'

function Send-Key([IntPtr]$handle, [int]$virtualKey, [int]$holdMilliseconds = 70) {
    [void][Compat.Native]::PostMessage($handle, 0x0100, [IntPtr]$virtualKey, [IntPtr]1)
    Start-Sleep -Milliseconds $holdMilliseconds
    [void][Compat.Native]::PostMessage($handle, 0x0101, [IntPtr]$virtualKey, [IntPtr]0xC0000001)
}

function Get-VirtualKey([string]$name) {
    switch ($name.ToUpperInvariant()) {
        'START' { return 0x0D }
        'A' { return 0x41 }
        'B' { return 0x42 }
        'X' { return 0x58 }
        'Y' { return 0x59 }
        'UP' { return 0x26 }
        'DOWN' { return 0x28 }
        'LEFT' { return 0x25 }
        'RIGHT' { return 0x27 }
        'F6' { return 0x75 }
        'F7' { return 0x76 }
        'F8' { return 0x77 }
        default { throw "Unknown key: $name" }
    }
}

function Wait-Log([string]$pattern, [int]$seconds) {
    $coreLog = Join-Path $dataDir 'xemu\xgrid.log'
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($file in @($stderr, $coreLog) + @(Get-ChildItem $logs -Filter 'xgrid-*.log' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })) {
            if ((Test-Path $file) -and ((Get-Content $file -Raw -ErrorAction SilentlyContinue) -match [regex]::Escape($pattern))) {
                return $true
            }
        }
        Start-Sleep -Milliseconds 250
    }
    return $false
}

function Save-Screenshot([IntPtr]$handle, [string]$target) {
    $shotDir = Join-Path $dataDir 'screenshots'
    $existing = @()
    if (Test-Path $shotDir) {
        $existing = @(Get-ChildItem $shotDir -Filter *.png | ForEach-Object { $_.Name })
    }
    $requestedAt = Get-Date
    $deadline = (Get-Date).AddSeconds(30)
    Send-Key $handle 0x77
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $shotDir) {
            # The core names screenshots by second, so a capture can overwrite
            # an existing name; treat a file that advanced after the request
            # as the new capture as well as a new name.
            $new = Get-ChildItem $shotDir -Filter *.png |
                Where-Object { $existing -notcontains $_.Name -or $_.LastWriteTime -gt $requestedAt } |
                Sort-Object LastWriteTime | Select-Object -First 1
            if ($new) {
                Start-Sleep -Milliseconds 400
                Copy-Item $new.FullName $target -Force
                return $true
            }
        }
        Start-Sleep -Milliseconds 200
    }
    return $false
}

function Measure-Frame([string]$path) {
    $png = [System.Drawing.Bitmap]::FromFile($path)
    try {
        $colours = [System.Collections.Generic.HashSet[int]]::new()
        $black = 0
        $samples = 0
        for ($y = 0; $y -lt $png.Height; $y += 4) {
            for ($x = 0; $x -lt $png.Width; $x += 4) {
                $c = $png.GetPixel($x, $y).ToArgb()
                [void]$colours.Add($c)
                if (($c -band 0x00FFFFFF) -eq 0) { $black++ }
                $samples++
            }
        }
        return [pscustomobject]@{
            Width = $png.Width
            Height = $png.Height
            Colours = $colours.Count
            BlackPercent = if ($samples -gt 0) { 100.0 * $black / $samples } else { 100.0 }
        }
    }
    finally { $png.Dispose() }
}

function Test-Rendered([string]$path) {
    $stats = Measure-Frame $path
    return ($stats.Colours -gt 200)
}

$process = $null
$result = [ordered]@{
    title = $Name
    disc = $disc
    platform = 'windows'
    result = 'fail'
    boot = $false
    rendered = $false
    screenshot = $null
    colours = 0
    blackPercent = 100.0
    input = 'not run'
    saveState = 'not run'
    notes = ''
}

try {
    $arguments = @(
        '--autostart',
        '--data-dir', ('"' + $dataDir + '"'),
        '--core', ('"' + $core + '"'),
        '--bios', ('"' + (Join-Path $FirmwareDir 'Complex_4627.bin') + '"'),
        '--mcpx', ('"' + (Join-Path $FirmwareDir 'mcpx_1.0.bin') + '"'),
        '--eeprom', ('"' + (Join-Path $FirmwareDir 'eeprom.bin') + '"'),
        '--hdd', ('"' + $hdd + '"'),
        '--disc', ('"' + $disc + '"'),
        '--renderer', 'OPENGL'
    ) -join ' '
    $process = Start-Process -FilePath $frontend -ArgumentList $arguments `
        -WorkingDirectory (Split-Path -Parent $frontend) `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $result.pid = $process.Id

    if (-not (Wait-Log 'xgrid-core: machine ready' $TimeoutSeconds)) {
        throw 'the core never reached machine ready'
    }
    $result.boot = $true

    $handle = [IntPtr]::Zero
    for ($attempt = 0; $attempt -lt 120 -and $handle -eq [IntPtr]::Zero; $attempt++) {
        $process.Refresh()
        $handle = $process.MainWindowHandle
        if ($handle -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 250 }
    }
    if ($handle -eq [IntPtr]::Zero) { throw 'the shell window was not found' }
    [void][Compat.Native]::SetForegroundWindow($handle)
    Start-Sleep -Seconds $SettleSeconds

    $shot = Join-Path $out 'boot.png'
    $captured = $false
    for ($attempt = 1; $attempt -le 8 -and -not $captured; $attempt++) {
        if (-not (Save-Screenshot $handle $shot)) { throw 'the core did not write a screenshot' }
        $stats = Measure-Frame $shot
        $result.colours = $stats.Colours
        $result.blackPercent = [math]::Round($stats.BlackPercent, 1)
        if (Test-Rendered $shot) { $captured = $true } else { Start-Sleep -Seconds 3 }
    }
    $result.screenshot = $shot
    $result.rendered = $captured
    if (-not $captured) { throw 'the console never presented a rendered frame' }

    if ($InputProbe) {
        $before = Join-Path $out 'input-before.png'
        $after = Join-Path $out 'input-after.png'
        if (-not (Save-Screenshot $handle $before)) { throw 'the input probe could not capture the before frame' }
        foreach ($key in $Keys.Split(',')) {
            Send-Key $handle (Get-VirtualKey $key.Trim())
            Start-Sleep -Milliseconds 250
        }
        Start-Sleep -Seconds 3
        if (-not (Save-Screenshot $handle $after)) { throw 'the input probe could not capture the after frame' }
        $hashBefore = (Get-FileHash $before -Algorithm SHA256).Hash
        $hashAfter = (Get-FileHash $after -Algorithm SHA256).Hash
        $result.input = if ($hashBefore -ne $hashAfter) { 'changed' } else { 'unchanged' }
    }

    if ($SaveState) {
        $slot = Join-Path $out 'save-slot.png'
        if (-not (Save-Screenshot $handle $slot)) { throw 'the save-state probe could not capture the slot frame' }
        Send-Key $handle 0x75
        if (-not (Wait-Log 'save state Save slot 1: ok' $TimeoutSeconds)) { throw 'the shell did not report save slot 1' }
        # The core finishes writing the snapshot just after the log line; a
        # load sent too early is refused as "still working". Retry until the
        # shell accepts the load instead of assuming a fixed delay.
        $accepted = $false
        for ($attempt = 0; $attempt -lt 15 -and -not $accepted; $attempt++) {
            Send-Key $handle 0x76
            if (Wait-Log 'Loading state from slot 1' 3) { $accepted = $true }
        }
        if (-not $accepted) { throw 'the shell never accepted load slot 1' }
        if (-not (Wait-Log 'save state Load slot 1: ok' $TimeoutSeconds)) { throw 'the shell did not report load slot 1' }
        $restored = Join-Path $out 'save-restored.png'
        if (-not (Save-Screenshot $handle $restored)) { throw 'the save-state probe could not capture the restored frame' }
        $result.saveState = 'pass'
    }

    $result.result = 'pass'
}
catch {
    $result.notes = $_.Exception.Message
    if (Test-Path $stderr) {
        $result.logTail = @(Get-Content $stderr -Tail 12 | ForEach-Object { [string]$_ })
    }
}
finally {
    if ($null -ne $process -and -not $process.HasExited) {
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(15000)) { $process.Kill() }
    }
    Remove-Item Env:\XGRID_FRONTEND_DATA_DIR -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_LOG_DIRECTORY -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_FRONTEND_TRACE -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_DISABLE_BUG_REPORTS -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_DISABLE_STATISTICS -ErrorAction SilentlyContinue
    Remove-Item Env:\XGRID_DISABLE_UPDATE_CHECKS -ErrorAction SilentlyContinue
}

$json = $result | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $out 'result.json'), $json, (New-Object System.Text.UTF8Encoding($false)))
$result | ConvertTo-Json -Depth 4
if ($result.result -ne 'pass') { exit 1 }
