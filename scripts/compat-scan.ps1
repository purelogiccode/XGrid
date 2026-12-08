# compat-scan.ps1 - render every CHD in the library and build a GitHub Pages gallery.
#
# The scan launches the packaged frontend in headless mode once per CHD with the
# simplest picture configuration (OpenGL, 1x, nearest, no audio, no overlays),
# captures the picture at 20 seconds and again at 30 seconds, and records one of
# two outcomes: render or not render. Both screenshots are kept as evidence, and
# the Xbox boot animation is not counted as a render. Results live in a
# resumable state file, so a stopped scan continues where it left off.
#
# Usage (from the repository root):
#   pwsh -File scripts/compat-scan.ps1
#   pwsh -File scripts/compat-scan.ps1 -MaxGames 3 -Only '*Halo*'
#   pwsh -File scripts/compat-scan.ps1 -RetryFailed
#   pwsh -File scripts/compat-scan.ps1 -Reset
#   pwsh -File scripts/compat-scan.ps1 -PageOnly
#
# The generated page is docs/compatibility.html; thumbnails are written under
# docs/assets/compatibility and are safe to commit. The raw PNGs, logs, state
# and isolated HDD copy stay in wt-data/compat and are not committed.

param(
    [string]$Library = "E:\Microsoft Xbox",
    [string]$CoreRoot = "src\XGrid.Frontend.Avalonia\bin\Release\XGrid-win-x64",
    [string]$WorkRoot = "wt-data\compat",
    [string]$OutputRoot = "docs",
    [string]$Bios = "data\xemu\Complex_4627.bin",
    [string]$Mcpx = "data\xemu\mcpx_1.0.bin",
    [string]$Eeprom = "data\xemu\eeprom.bin",
    [string]$Hdd = "data\xemu\xbox_hdd.qcow2",
    [string]$QemuImg = "xemu\build\qemu-img.exe",
    [string]$MsysPath = "C:\msys64\mingw64\bin",
    [int]$FirstCaptureSeconds = 20,
    [int]$SecondCaptureSeconds = 30,
    [int]$RetryFirstSeconds = 45,
    [int]$RetrySecondSeconds = 60,
    [int]$TimeoutSeconds = 240,
    [int]$DashboardDistance = 8,
    [int]$MaxGames = 0,
    [string]$Only = "",
    [switch]$RetryFailed,
    [switch]$Force,
    [switch]$Reset,
    [switch]$NoTitleProbe,
    [switch]$NoIsolatedHdd,
    [switch]$NoDashboardProbe,
    [switch]$NoPage,
    [switch]$IncludePending,
    [switch]$PageOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$bundle = (Resolve-Path $CoreRoot).Path
$frontend = Join-Path $bundle "XGrid.exe"
$cli = Join-Path $bundle "XGrid.Cli.exe"
if (-not (Test-Path $frontend)) {
    Write-Error "XGrid.exe was not found under $bundle. Build or extract the test bundle first."
    exit 2
}
if (-not (Test-Path $cli)) {
    Write-Warning "XGrid.Cli.exe was not found; title probing is disabled."
    $NoTitleProbe = $true
}

$libraryPath = (Resolve-Path $Library).Path
$biosPath = (Resolve-Path $Bios).Path
$mcpxPath = (Resolve-Path $Mcpx).Path
$eepromSource = (Resolve-Path $Eeprom).Path
$hddSource = (Resolve-Path $Hdd).Path

$work = Join-Path $root $WorkRoot
$dataDir = Join-Path $work "data"
$screensDir = Join-Path $work "screens"
$logsDir = Join-Path $work "logs"
$assetsDir = Join-Path $root $OutputRoot "assets\compatibility"
$statePath = Join-Path $work "state.json"
$lockPath = Join-Path $work "scan.lock"
$pagePath = Join-Path $root $OutputRoot "compatibility.html"
$jsonPath = Join-Path $root $OutputRoot "compatibility.json"

New-Item -ItemType Directory -Force $work, $dataDir, $screensDir, $logsDir, $assetsDir | Out-Null

$qemuImgPath = if ([IO.Path]::IsPathRooted($QemuImg)) { $QemuImg } else { Join-Path $root $QemuImg }
if (-not $NoIsolatedHdd) {
    if (-not (Test-Path $qemuImgPath)) {
        throw "qemu-img was not found at $qemuImgPath. Build qemu-img or pass -QemuImg."
    }
    $env:PATH = "$MsysPath;$env:PATH"
    $hddBase = Join-Path $work "hdd-base.qcow2"
    if (-not (Test-Path $hddBase)) {
        Write-Output "Creating a pristine HDD base copy at $hddBase ..."
        Copy-Item $hddSource $hddBase -Force
    }
}
else {
    $hddBase = $hddSource
}
$eepromBase = Join-Path $work "eeprom-base.bin"
if (-not (Test-Path $eepromBase)) {
    Copy-Item $eepromSource $eepromBase -Force
}

$allCaptureSeconds = @($FirstCaptureSeconds, $SecondCaptureSeconds, $RetryFirstSeconds, $RetrySecondSeconds)

# ---------------------------------------------------------------------------
# Small helpers
# ---------------------------------------------------------------------------

function Write-Log([string]$Message) {
    Write-Output ("[{0}] {1}" -f (Get-Date -Format "HH:mm:ss"), $Message)
}

function Get-Slug([string]$Text) {
    $slug = $Text.ToLowerInvariant() -replace "[^a-z0-9]+", "-"
    $slug = $slug.Trim("-")
    if ($slug.Length -gt 56) { $slug = $slug.Substring(0, 56).TrimEnd("-") }
    if ($slug.Length -eq 0) { $slug = "game" }
    return $slug
}

function Get-ShortHash([string]$Text) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
        $hash = $sha.ComputeHash($bytes)
        return ([System.BitConverter]::ToString($hash) -replace "-", "").Substring(0, 8).ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Save-State($State) {
    $State.updatedAt = [DateTime]::UtcNow.ToString("o")
    $temporary = "$statePath.tmp"
    $State | ConvertTo-Json -Depth 12 | Set-Content -Path $temporary -Encoding utf8
    Move-Item $temporary $statePath -Force
}

function New-State {
    return [ordered]@{
        version = 1
        startedAt = [DateTime]::UtcNow.ToString("o")
        updatedAt = [DateTime]::UtcNow.ToString("o")
        settings = [ordered]@{
            renderer = "OPENGL"
            scale = 1
            filter = "nearest"
            audio = "none"
            firstCaptureSeconds = $FirstCaptureSeconds
            secondCaptureSeconds = $SecondCaptureSeconds
            retryFirstSeconds = $RetryFirstSeconds
            retrySecondSeconds = $RetrySecondSeconds
            timeoutSeconds = $TimeoutSeconds
        }
        games = [ordered]@{}
    }
}

function Load-State {
    if (-not (Test-Path $statePath)) {
        return New-State
    }
    $loaded = Get-Content $statePath -Raw | ConvertFrom-Json -AsHashtable
    if ($null -eq $loaded.games) { $loaded.games = [ordered]@{} }
    if ($null -eq $loaded.settings) { $loaded.settings = (New-State).settings }
    return $loaded
}

function Enter-ScanLock {
    if (Test-Path $lockPath) {
        $text = Get-Content $lockPath -Raw -ErrorAction SilentlyContinue
        $owner = 0
        if ($text -and [int]::TryParse(($text -split "`n")[0].Trim(), [ref]$owner)) {
            if (Get-Process -Id $owner -ErrorAction SilentlyContinue) {
                throw "Another compatibility scan is already running (PID $owner). Stop it first, or remove $lockPath if it is stale."
            }
        }
        Remove-Item $lockPath -Force -ErrorAction SilentlyContinue
    }
    "$PID`n$([DateTime]::UtcNow.ToString('o'))" | Set-Content $lockPath -Encoding utf8
}

function Exit-ScanLock {
    Remove-Item $lockPath -Force -ErrorAction SilentlyContinue
}

function Invoke-ProcessFile([string]$File, [string[]]$Arguments, [int]$Timeout,
                            [hashtable]$Environment, [string]$LogPath) {
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $File
    $start.WorkingDirectory = Split-Path $File -Parent
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($entry in $Environment.GetEnumerator()) {
        $start.Environment[$entry.Key] = [string]$entry.Value
    }
    foreach ($argument in $Arguments) {
        $start.ArgumentList.Add([string]$argument)
    }

    $process = [System.Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $timedOut = $false
    if (-not $process.WaitForExit($Timeout * 1000)) {
        $timedOut = $true
        try { $process.Kill($true) } catch { }
        $process.WaitForExit()
    }
    $outText = $stdout.GetAwaiter().GetResult()
    $errText = $stderr.GetAwaiter().GetResult()
    ($outText + "`n" + $errText) | Set-Content -Path $LogPath -Encoding utf8
    return [pscustomobject]@{
        ExitCode = if ($timedOut) { -1 } else { $process.ExitCode }
        TimedOut = $timedOut
        Output = $outText
        Error = $errText
        Log = $LogPath
    }
}

function Get-TitleInfo([string]$Path) {
    $result = Invoke-ProcessFile $cli @("disc", "title", $Path, "--json") 30 `
        @{ "XGRID_DISABLE_STATISTICS" = "1"; "XGRID_DISABLE_UPDATE_CHECK" = "1"; "XGRID_DISABLE_BUG_REPORTS" = "1" } `
        (Join-Path $logsDir "title-probe.log")
    if ($result.ExitCode -ne 0) { return $null }
    try {
        $json = ($result.Output | ConvertFrom-Json)
    }
    catch {
        return $null
    }
    if (-not $json.ok) { return $null }
    $id = [uint32]$json.titleId
    return [ordered]@{
        titleId = if ($id -eq 0) { "" } else { "0x{0:X8}" -f $id }
        titleName = [string]$json.titleName
        region = [int]$json.gameRegion
        discNumber = [int]$json.discNumber
        multiDisc = [bool]$json.multiDisc
        certificateVersion = [int]$json.certificateVersion
    }
}

function Get-ImageStats([string]$Path) {
    $bitmap = [System.Drawing.Bitmap]::FromFile($Path)
    try {
        $sum = 0.0
        $count = 0
        $bright = 0
        $green = 0
        $maximum = 0
        $step = 3
        for ($y = 0; $y -lt $bitmap.Height; $y += $step) {
            for ($x = 0; $x -lt $bitmap.Width; $x += $step) {
                $color = $bitmap.GetPixel($x, $y)
                $r = [int]$color.R
                $g = [int]$color.G
                $b = [int]$color.B
                $luma = [int](($r + $g + $b) / 3)
                $sum += $luma
                $count++
                if ($luma -ge 24) { $bright++ }
                if ($luma -gt $maximum) { $maximum = $luma }
                if ($g -ge 70 -and $g -gt ($r * 1.35) -and $g -gt ($b * 1.35)) {
                    $green++
                }
            }
        }
        return [pscustomobject]@{
            Width = $bitmap.Width
            Height = $bitmap.Height
            Average = [math]::Round($sum / $count, 1)
            BrightFraction = [math]::Round($bright / $count, 4)
            GreenFraction = [math]::Round($green / [math]::Max(1, $bright), 4)
            Maximum = $maximum
        }
    }
    finally {
        $bitmap.Dispose()
    }
}

function Save-Thumbnail([string]$Source, [string]$Destination) {
    $sourceBitmap = [System.Drawing.Bitmap]::FromFile($Source)
    try {
        $width = 480
        $height = [int][math]::Round(($sourceBitmap.Height * $width) / $sourceBitmap.Width)
        if ($height -lt 1) { $height = 1 }
        $target = New-Object System.Drawing.Bitmap($width, $height)
        try {
            $graphics = [System.Drawing.Graphics]::FromImage($target)
            try {
                $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $graphics.DrawImage($sourceBitmap, 0, 0, $width, $height)
            }
            finally {
                $graphics.Dispose()
            }
            $encoder = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() |
                Where-Object { $_.MimeType -eq "image/jpeg" } | Select-Object -First 1
            $parameters = New-Object System.Drawing.Imaging.EncoderParameters(1)
            $parameters.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter(
                [System.Drawing.Imaging.Encoder]::Quality, 78L)
            $target.Save($Destination, $encoder, $parameters)
            $parameters.Dispose()
        }
        finally {
            $target.Dispose()
        }
    }
    finally {
        $sourceBitmap.Dispose()
    }
}

# ---------------------------------------------------------------------------
# One headless boot, with a screenshot at each requested guest frame.
# ---------------------------------------------------------------------------

function Get-DHash([string]$Path) {
    $bitmap = [System.Drawing.Bitmap]::FromFile($Path)
    try {
        $small = New-Object System.Drawing.Bitmap(9, 8)
        try {
            $graphics = [System.Drawing.Graphics]::FromImage($small)
            try {
                $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBilinear
                $graphics.DrawImage($bitmap, 0, 0, 9, 8)
            }
            finally {
                $graphics.Dispose()
            }
            $values = New-Object 'int[,]' 8, 9
            for ($y = 0; $y -lt 8; $y++) {
                for ($x = 0; $x -lt 9; $x++) {
                    $color = $small.GetPixel($x, $y)
                    $values[$y, $x] = [int](0.299 * $color.R + 0.587 * $color.G + 0.114 * $color.B)
                }
            }
            [uint64]$hash = 0
            $bit = 0
            for ($y = 0; $y -lt 8; $y++) {
                for ($x = 0; $x -lt 8; $x++) {
                    if ($values[$y, $x] -gt $values[$y, ($x + 1)]) {
                        $hash = $hash -bor ([uint64]1 -shl $bit)
                    }
                    $bit++
                }
            }
            return $hash
        }
        finally {
            $small.Dispose()
        }
    }
    finally {
        $bitmap.Dispose()
    }
}

function Get-Hamming([uint64]$Left, [uint64]$Right) {
    $value = $Left -bxor $Right
    $count = 0
    while ($value -ne 0) {
        $count += [int]($value -band 1)
        $value = $value -shr 1
    }
    return $count
}

function Get-FramePng([string]$Base, [int]$Seconds) {
    $directory = Split-Path $Base -Parent
    $name = [IO.Path]::GetFileNameWithoutExtension($Base)
    $extension = [IO.Path]::GetExtension($Base)
    if ([string]::IsNullOrEmpty($extension)) { $extension = ".png" }
    return Join-Path $directory ("{0}-{1}s{2}" -f $name, $Seconds, $extension)
}

function Invoke-Sequence([string]$File, [int[]]$Seconds, [string]$BasePng,
                         [string]$Summary, [string]$Log, [string]$Hdd,
                         [string]$Eeprom) {
    $arguments = @(
        "--headless",
        "--seconds", "$TimeoutSeconds",
        "--filter", "nearest",
        "--renderer", "OPENGL",
        "--scale", "1",
        "--audio", "none",
        "--bios", $biosPath,
        "--mcpx", $mcpxPath,
        "--eeprom", $Eeprom,
        "--hdd", $Hdd,
        "--screenshot", $BasePng,
        "--screenshot-at", ($Seconds -join ","),
        "--summary", $Summary,
        "--data-dir", $dataDir
    )
    if (-not [string]::IsNullOrWhiteSpace($File)) {
        $arguments += @("--disc", $File)
    }
    $environment = @{
        "XGRID_DISABLE_STATISTICS" = "1"
        "XGRID_DISABLE_UPDATE_CHECK" = "1"
        "XGRID_DISABLE_BUG_REPORTS" = "1"
    }
    $result = Invoke-ProcessFile $frontend $arguments ($TimeoutSeconds + 30) $environment $Log
    $captures = [ordered]@{}
    foreach ($second in $Seconds) {
        $png = Get-FramePng $BasePng $second
        if (-not (Test-Path $png)) {
            $captures["$second"] = [pscustomobject]@{
                Ok = $false
                Stats = $null
                Boot = $false
                Valid = $false
                Hash = [uint64]0
                Result = $result
            }
            continue
        }
        $stats = Get-ImageStats $png
        $boot = ($stats.GreenFraction -gt 0.85 -and $stats.BrightFraction -lt 0.30 -and $stats.Average -lt 45)
        $valid = ($stats.Maximum -ge 32 -and $stats.BrightFraction -ge 0.005 -and -not $boot)
        $captures["$second"] = [pscustomobject]@{
            Ok = $true
            Stats = $stats
            Boot = $boot
            Valid = $valid
            Hash = Get-DHash $png
            Result = $result
        }
    }
    return [pscustomobject]@{
        Result = $result
        Captures = $captures
    }
}

# ---------------------------------------------------------------------------
# GitHub Pages writer. A tested game is render, or one of the not-render
# buckets (dashboard, black, no capture, boot, unknown).
# ---------------------------------------------------------------------------

function Write-CompatibilityPage($State) {
    $entries = [System.Collections.Generic.List[object]]::new()
    $pending = 0
    $rendered = 0
    $noRender = 0
    $dashboard = 0
    $black = 0
    $noCapture = 0
    $boot = 0
    $unknown = 0
    $unidentified = 0

    foreach ($key in $State.games.Keys) {
        $game = $State.games[$key]
        $status = [string]$game.status
        if ($status -in @("pending", "running")) {
            $pending++
            if (-not $IncludePending) { continue }
            $status = "pending"
        }
        elseif ($status -eq "rendered") {
            $rendered++
            $status = "rendered"
        }
        else {
            $noRender++
            $status = "failed"
            $phase = [string]$game.phase
            $noCaptureFrame = @($game.phase20, $game.phase30, $game.phase45, $game.phase60) -contains "no capture"
            if ($phase -eq "dashboard") { $dashboard++ }
            elseif ($noCaptureFrame) { $noCapture++ }
            elseif ($phase -eq "boot") { $boot++ }
            elseif ($phase -eq "black") { $black++ }
            else { $unknown++ }
        }

        if ([string]::IsNullOrWhiteSpace([string]$game.titleId)) { $unidentified++ }

        $entries.Add([ordered]@{
            name = $game.name
            relativePath = $game.relativePath
            titleId = $game.titleId
            titleName = $game.titleName
            region = $game.region
            discNumber = $game.discNumber
            status = $status
            render = [bool]$game.render
            render20 = [bool]$game.render20
            render30 = [bool]$game.render30
            render45 = [bool]$game.render45
            render60 = [bool]$game.render60
            phase = $game.phase
            phase20 = $game.phase20
            phase30 = $game.phase30
            phase45 = $game.phase45
            phase60 = $game.phase60
            screenshot = $game.screenshot
            screenshot20 = $game.screenshot20
            screenshot30 = $game.screenshot30
            screenshot45 = $game.screenshot45
            screenshot60 = $game.screenshot60
            average = $game.average
            average20 = $game.average20
            average30 = $game.average30
            brightFraction = $game.brightFraction
            maximum = $game.maximum
            max20 = $game.max20
            max30 = $game.max30
            durationSeconds = $game.durationSeconds
            frames = $game.frames
            error = $game.error
            updatedAt = $game.updatedAt
        }) | Out-Null
    }

    $entries = @($entries | Sort-Object { $_.name })
    $summary = [ordered]@{
        total = $State.games.Count
        tested = $rendered + $noRender
        rendered = $rendered
        noRender = $noRender
        dashboard = $dashboard
        black = $black
        noCapture = $noCapture
        boot = $boot
        unknown = $unknown
        unidentified = $unidentified
        pending = $pending
    }
    $payload = [ordered]@{
        generatedAt = [DateTime]::UtcNow.ToString("o")
        settings = $State.settings
        summary = $summary
        games = $entries
    }
    $json = $payload | ConvertTo-Json -Depth 10
    $json | Set-Content -Path $jsonPath -Encoding utf8

    $jsonForScript = $json.Replace("</", "<\/")
    $generated = [DateTime]::UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'")
    $settings = $State.settings
    $html = @'
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>XGrid render gallery</title>
<style>
:root { color-scheme: dark; --bg:#0b1110; --panel:#131d1b; --line:#263b36; --ink:#e8f2ef; --muted:#9bb3ad; --green:#39d98a; --red:#ff6b6b; --amber:#f6c453; }
* { box-sizing:border-box; }
body { margin:0; background:var(--bg); color:var(--ink); font:15px/1.5 system-ui,-apple-system,"Segoe UI",sans-serif; }
header { padding:2.5rem 1.5rem 1.5rem; border-bottom:1px solid var(--line); background:linear-gradient(180deg,#10201d,#0b1110); }
.wrap { max-width:1180px; margin:0 auto; }
h1 { margin:0 0 .4rem; font-size:clamp(1.7rem,3vw,2.5rem); letter-spacing:-.02em; }
.crumbs { display:flex; align-items:center; gap:.45rem; margin-bottom:.9rem; color:var(--muted); font-size:.85rem; }
.crumbs a { color:var(--green); text-decoration:none; }
.crumbs a:hover { text-decoration:underline; }
p.lead { margin:.2rem 0; color:var(--muted); max-width:72ch; }
.chips { display:flex; flex-wrap:wrap; gap:.5rem; margin-top:1.2rem; }
.chip { padding:.35rem .7rem; border:1px solid var(--line); border-radius:999px; background:var(--panel); color:var(--muted); font-size:.85rem; }
.chip b { color:var(--ink); }
.controls { display:flex; flex-wrap:wrap; gap:.7rem; padding:1.2rem 1.5rem; max-width:1180px; margin:0 auto; }
input, select { background:var(--panel); color:var(--ink); border:1px solid var(--line); border-radius:8px; padding:.65rem .8rem; font:inherit; }
input { flex:1 1 260px; }
select { flex:0 1 230px; }
main { max-width:1180px; margin:0 auto; padding:0 1.5rem 3rem; }
.note { margin:1.2rem auto 0; padding:1rem 1.2rem; border:1px solid var(--line); border-radius:12px; background:var(--panel); }
.note h2 { margin:0 0 .5rem; font-size:1rem; }
.note-grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(240px,1fr)); gap:1rem; }
.note h3 { margin:0 0 .25rem; font-size:.9rem; }
.note p { margin:0; color:var(--muted); font-size:.85rem; }
.grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(250px,1fr)); gap:1rem; }
.card { background:var(--panel); border:1px solid var(--line); border-radius:12px; overflow:hidden; display:flex; flex-direction:column; }
.shots { display:grid; grid-template-columns:1fr 1fr; gap:2px; background:#000; }
.shots a { position:relative; display:block; }
.shots img { display:block; width:100%; aspect-ratio:4/3; object-fit:cover; background:#000; }
.shots span { position:absolute; left:4px; bottom:4px; padding:1px 4px; border-radius:4px; background:rgba(0,0,0,.65); color:#dce; font-size:.65rem; }
.shots .missing { aspect-ratio:4/3; display:grid; place-items:center; color:#52645f; font-size:.7rem; background:#000; }
.card .body { padding:.8rem .9rem 1rem; }
.card h2 { font-size:1rem; margin:0 0 .35rem; line-height:1.3; }
.meta { color:var(--muted); font-size:.8rem; }
.row { display:flex; align-items:center; justify-content:space-between; gap:.5rem; margin-top:.55rem; }
.badge { display:inline-block; padding:.15rem .5rem; border-radius:999px; font-size:.75rem; font-weight:600; }
.yes { background:rgba(57,217,138,.15); color:var(--green); }
.no { background:rgba(255,107,107,.15); color:var(--red); }
.warn { background:rgba(246,196,83,.15); color:var(--amber); }
.warn-text { color:var(--amber); }
.pending { background:rgba(155,179,173,.15); color:var(--muted); }
.empty { border:1px dashed var(--line); border-radius:12px; padding:2rem; text-align:center; color:var(--muted); }
footer { border-top:1px solid var(--line); color:var(--muted); padding:1.5rem; font-size:.85rem; }
footer a { color:var(--green); }
</style>
</head>
<body>
<header><div class="wrap">
<nav class="crumbs"><a href="index.html">XGrid</a><span>/</span><span>Render gallery</span></nav>
<h1>XGrid render gallery</h1>
<p class="lead">Every tested CHD has one of two outcomes: <b>render</b> or <b>not render</b>. This is a <b>render smoke test, not a playability or compatibility rating</b>. A render can be a publisher logo, title screen, menu or FMV; the scan does not confirm that gameplay was reached.</p>
<p class="lead">Captures use the simplest picture configuration: OpenGL, 1x resolution, nearest filtering, no audio and no overlays. Frames are checked at <b>20s</b> and <b>30s</b>, with a retry at <b>45s</b> and <b>60s</b> when the first two are black or the dashboard. The Xbox boot animation and the EvolutionX dashboard are not counted.</p>
<div class="chips" id="chips"></div>
</div></header>
<section class="note wrap">
<h2>What this page says — and does not say</h2>
<div class="note-grid">
<div><h3>Render</h3><p>A non-black, non-boot, non-dashboard frame appeared. It may be a logo, menu or FMV. It does not prove input, audio, stability or completion.</p></div>
<div><h3>Not render</h3><p>No valid frame was captured. The filter separates <b>did not launch (dashboard)</b>, <b>black frame</b> and <b>no capture</b>. A dashboard result is usually a launch or disc-image issue, not a renderer verdict.</p></div>
</div>
<p style="margin-top:.75rem">xemu's compatibility list is a separate, volunteer playability snapshot. Its percentages are not comparable to this render count. The <b>No title ID</b> filter is an identification check, not a render outcome.</p>
</section>
<div class="controls">
<input id="search" type="search" placeholder="Search a title, title ID or file name..." autocomplete="off">
<select id="status">
<option value="all">All tested files</option>
<option value="rendered">Render</option>
<option value="failed">All not render</option>
<option value="dashboard">Did not launch (dashboard)</option>
<option value="black">Black frame</option>
<option value="nocapture">No capture / timeout</option>
<option value="boot">Boot animation only</option>
<option value="unidentified">No title ID (identification)</option>
</select>
</div>
<main><div id="grid" class="grid"></div><div id="empty" class="empty" hidden>No games match this filter yet.</div></main>
<footer><div class="wrap">
<p><a href="index.html">← Back to XGrid</a></p>
Generated __GENERATED__. <b>This is not a playability or compatibility rating.</b> Render means at least one of the 20s, 30s, 45s or 60s frames is a non-black, non-boot, non-dashboard picture. It may be a publisher logo, title screen, menu or FMV; the scan does not confirm gameplay, input, audio, stability or completion. Not render means every captured frame was black, boot, dashboard, timed out or missing. The scan retries at 45s and 60s only when the first two frames are black or the dashboard; the retry may be skipped for titles that already rendered. OpenGL __SCALE__x, nearest filter, no audio. The scan is resumable with <code>scripts/compat-scan.ps1</code>.
</div></footer>
<script>
const DATA = __DATA__;
const grid = document.getElementById("grid");
const empty = document.getElementById("empty");
const search = document.getElementById("search");
const status = document.getElementById("status");
const chips = document.getElementById("chips");
function esc(value) { return String(value ?? "").replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c])); }
function isPending(game) { return game.status === "pending" || game.status === "running"; }
function isRender(game) { return game.status === "rendered"; }
function bucket(game) {
  if (isPending(game)) return "pending";
  if (isRender(game)) return "rendered";
  if (game.phase === "dashboard") return "dashboard";
  if ([game.phase20, game.phase30, game.phase45, game.phase60].includes("no capture")) return "nocapture";
  if (game.phase === "boot") return "boot";
  if (game.phase === "black") return "black";
  return "unknown";
}
function label(game) {
  switch (bucket(game)) {
    case "rendered": return ["Render", "yes"];
    case "dashboard": return ["No launch", "warn"];
    case "black": return ["Black frame", "no"];
    case "nocapture": return ["No capture", "warn"];
    case "boot": return ["Boot only", "warn"];
    case "pending": return ["Pending", "pending"];
    default: return ["No result", "pending"];
  }
}
function bucketHint(game) {
  switch (bucket(game)) {
    case "dashboard": return "The scan stayed on the EvolutionX dashboard; the disc did not launch.";
    case "black": return "The core produced only black frames.";
    case "nocapture": return "No screenshot was captured; the run timed out or the capture failed.";
    case "boot": return "Only the Xbox boot animation was seen.";
    default: return "";
  }
}
function countBucket(name) { return DATA.games.filter(game => bucket(game) === name).length; }
function chipsHtml() {
  const s = DATA.summary;
  const dashboard = s.dashboard ?? countBucket("dashboard");
  const black = s.black ?? countBucket("black");
  const noCapture = s.noCapture ?? countBucket("nocapture");
  const boot = s.boot ?? countBucket("boot");
  const unknown = s.unknown ?? countBucket("unknown");
  const unidentified = s.unidentified ?? DATA.games.filter(game => !game.titleId).length;
  let chips = `<span class="chip"><b>${s.tested}</b> tested</span>
    <span class="chip"><b>${s.rendered}</b> render</span>
    <span class="chip"><b>${s.noRender}</b> not render</span>
    <span class="chip"><b>${dashboard}</b> no launch</span>
    <span class="chip"><b>${black}</b> black</span>
    <span class="chip"><b>${noCapture}</b> no capture</span>`;
  if (boot) chips += `<span class="chip"><b>${boot}</b> boot only</span>`;
  if (unknown) chips += `<span class="chip"><b>${unknown}</b> no result</span>`;
  if (unidentified) chips += `<span class="chip"><b>${unidentified}</b> no title ID</span>`;
  chips += `<span class="chip"><b>${s.pending}</b> untested</span>
    <span class="chip"><b>${s.total}</b> CHD files</span>`;
  return chips;
}
function shot(game, key, label) {
  const path = game[key];
  if (!path) return `<div class="missing">${label}</div>`;
  return `<a href="${esc(path)}" target="_blank" rel="noopener"><img loading="lazy" src="${esc(path)}" alt="${esc(game.name)} ${label}"><span>${label}</span></a>`;
}
function shots(game) {
  const items = [["screenshot20", "20s"], ["screenshot30", "30s"],
                 ["screenshot45", "45s"], ["screenshot60", "60s"]]
    .filter(([key]) => game[key]);
  return `<div class="shots">${items.map(([key, label]) => shot(game, key, label)).join("")}</div>`;
}
function phaseText(game) {
  const items = [["20s", game.phase20], ["30s", game.phase30],
                 ["45s", game.phase45], ["60s", game.phase60]]
    .filter(([_, phase]) => phase && phase !== "not run");
  return items.map(([label, phase]) => `${label}: ${esc(phase)}`).join(" | ");
}
function testedText(game) {
  const parts = [];
  if (game.updatedAt) {
    const d = new Date(game.updatedAt);
    if (!Number.isNaN(d.getTime())) parts.push(`tested ${d.toISOString().slice(0, 10)}`);
  }
  if (game.durationSeconds) parts.push(`${Number(game.durationSeconds).toFixed(1)}s run`);
  return parts.join(" | ");
}
function detailText(game) {
  const error = String(game.error || "").trim();
  if (!error) return "";
  const normalize = value => String(value || "").replace(/\s+/g, "").replace(/\|/g, ";");
  return normalize(error) === normalize(phaseText(game)) ? "" : error;
}
function matchesFilter(game, wanted) {
  if (wanted === "all") return true;
  if (wanted === "unidentified") return !game.titleId;
  if (wanted === "failed") return !isRender(game) && !isPending(game);
  return bucket(game) === wanted;
}
function render() {
  const query = search.value.trim().toLowerCase();
  const wanted = status.value;
  let shown = 0;
  grid.innerHTML = "";
  for (const game of DATA.games) {
    const [text, cls] = label(game);
    const haystack = `${game.name} ${game.titleName} ${game.titleId} ${game.relativePath}`.toLowerCase();
    if (query && !haystack.includes(query)) continue;
    if (!matchesFilter(game, wanted)) continue;
    shown++;
    const tested = testedText(game);
    const detail = detailText(game);
    const card = document.createElement("article");
    card.className = "card";
    card.innerHTML = `${shots(game)}<div class="body">
      <h2>${esc(game.titleName || game.name)}</h2>
      <div class="meta">${esc(game.titleId || "No title ID")}${game.region ? ` | region ${game.region}` : ""}${game.discNumber ? ` | disc ${game.discNumber}` : ""}${tested ? ` | ${esc(tested)}` : ""}</div>
      <div class="row"><span class="badge ${cls}" title="${esc(bucketHint(game))}">${text}</span><span class="meta">${phaseText(game)}</span></div>
      ${!game.titleId ? `<div class="meta warn-text">The disc reported no title ID; XGrid could not identify the title.</div>` : ""}
      ${detail ? `<div class="meta" style="margin-top:.35rem">${esc(detail)}</div>` : ""}
    </div>`;
    grid.appendChild(card);
  }
  empty.hidden = shown !== 0;
}
chips.innerHTML = chipsHtml();
search.addEventListener("input", render);
status.addEventListener("change", render);
render();
</script>
</body>
</html>
'@
    $html = $html.Replace("__GENERATED__", $generated).
        Replace("__SCALE__", [string]$settings.scale).
        Replace("__DATA__", $jsonForScript)
    $html | Set-Content -Path $pagePath -Encoding utf8
    Write-Log "Page: $pagePath ($($entries.Count) entries, $($summary.total) CHDs, $($summary.pending) pending)"
}

# ---------------------------------------------------------------------------
# Load the inventory and merge it into the resumable state
# ---------------------------------------------------------------------------

Enter-ScanLock
try {
    if ($Reset) {
        Remove-Item $statePath -Force -ErrorAction SilentlyContinue
        Remove-Item $screensDir, $assetsDir -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force $screensDir, $assetsDir | Out-Null
    }

    $state = Load-State
    if ($state.version -ne 1) {
        throw "Unsupported compatibility state version $($state.version)."
    }
    $state.settings.renderer = "OPENGL"
    $state.settings.scale = 1
    $state.settings.filter = "nearest"
    $state.settings.audio = "none"
    $state.settings.firstCaptureSeconds = $FirstCaptureSeconds
    $state.settings.secondCaptureSeconds = $SecondCaptureSeconds
    $state.settings.retryFirstSeconds = $RetryFirstSeconds
    $state.settings.retrySecondSeconds = $RetrySecondSeconds
    $state.settings.timeoutSeconds = $TimeoutSeconds
    foreach ($legacy in @("skipBootSeconds", "captureSeconds", "captureAfterSeconds", "guestFrames", "bootRetries", "firstFrames", "secondFrames")) {
        if ($state.settings.Contains($legacy)) { $state.settings.Remove($legacy) }
    }

    if ($PageOnly) {
        Save-State $state
        Write-CompatibilityPage $state
        return
    }

    $chdFiles = @(Get-ChildItem $libraryPath -Filter *.chd -File -Recurse | Sort-Object FullName)
    Write-Log "Found $($chdFiles.Count) CHD files under $libraryPath."

    foreach ($file in $chdFiles) {
        $relative = [IO.Path]::GetRelativePath($libraryPath, $file.FullName).Replace("\", "/")
        if (-not $state.games.Contains($relative)) {
            $name = [IO.Path]::GetFileNameWithoutExtension($file.Name)
            $slug = (Get-Slug $name) + "-" + (Get-ShortHash $relative)
            $state.games[$relative] = [ordered]@{
                name = $name
                relativePath = $relative
                path = $file.FullName
                slug = $slug
                status = "pending"
                render = $false
                render20 = $false
                render30 = $false
                render45 = $false
                render60 = $false
                phase = "pending"
                phase20 = "pending"
                phase30 = "pending"
                phase45 = "pending"
                phase60 = "pending"
                screenshot = ""
                screenshot20 = ""
                screenshot30 = ""
                screenshot45 = ""
                screenshot60 = ""
                png = ""
                titleId = ""
                titleName = ""
                region = 0
                discNumber = 0
                multiDisc = $false
                average = 0
                average20 = 0
                average30 = 0
                brightFraction = 0
                bright20 = 0
                bright30 = 0
                maximum = 0
                max20 = 0
                max30 = 0
                durationSeconds = 0
                frames = 0
                attempts = 0
                error = ""
                updatedAt = ""
            }
        }
        else {
            $state.games[$relative].name = [IO.Path]::GetFileNameWithoutExtension($file.Name)
            $state.games[$relative].path = $file.FullName
            if (-not $state.games[$relative].slug) {
                $state.games[$relative].slug = (Get-Slug $state.games[$relative].name) + "-" + (Get-ShortHash $relative)
            }
        }
    }

    foreach ($key in @($state.games.Keys)) {
        $game = $state.games[$key]
        if ($game.status -eq "running") {
            $game.status = "pending"
            $game.error = "interrupted by a previous run"
        }
        elseif ($game.status -in @("boot", "black", "timeout")) {
            $game.status = "failed"
            $game.render = $false
        }
    }
    Save-State $state

    $dashboardHashes = @{}
    if (-not $NoDashboardProbe) {
        $dashHdd = Join-Path $work "hdd-dashboard.qcow2"
        $dashEeprom = Join-Path $work "eeprom-dashboard.bin"
        Remove-Item $dashHdd, $dashEeprom -Force -ErrorAction SilentlyContinue
        if (-not $NoIsolatedHdd) {
            & $qemuImgPath create -f qcow2 -F qcow2 -b $hddBase $dashHdd | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "qemu-img could not create the dashboard HDD overlay."
            }
        }
        else {
            $dashHdd = $hddBase
        }
        Copy-Item $eepromBase $dashEeprom -Force
        $dashBase = Join-Path $screensDir "dashboard.png"
        $dashSummary = Join-Path $logsDir "dashboard.json"
        $dashLog = Join-Path $logsDir "dashboard.log"
        Remove-Item $dashBase, $dashSummary, $dashLog -Force -ErrorAction SilentlyContinue
        Write-Log "Capturing the dashboard baseline..."
        $dash = Invoke-Sequence "" $allCaptureSeconds $dashBase $dashSummary $dashLog $dashHdd $dashEeprom
        foreach ($second in $allCaptureSeconds) {
            $capture = $dash.Captures["$second"]
            if ($capture.Ok) {
                $dashboardHashes[$second] = $capture.Hash
            }
        }
        if (-not $NoIsolatedHdd) {
            Remove-Item $dashHdd -Force -ErrorAction SilentlyContinue
        }
        Remove-Item $dashEeprom -Force -ErrorAction SilentlyContinue
        if ($dashboardHashes.Count -lt $allCaptureSeconds.Count) {
            Write-Warning "The dashboard baseline is incomplete; dashboard frames will be counted as render."
        }
    }

    $targets = @($chdFiles | Where-Object {
        if ([string]::IsNullOrWhiteSpace($Only)) { return $true }
        return ($_.Name -like $Only) -or ($_.FullName -like $Only)
    })

    if ($MaxGames -gt 0) {
        $targets = @($targets | Select-Object -First $MaxGames)
    }

    $runCount = 0
    foreach ($file in $targets) {
        $relative = [IO.Path]::GetRelativePath($libraryPath, $file.FullName).Replace("\", "/")
        $game = $state.games[$relative]
        if ($null -eq $game) { continue }

        if (-not $Force) {
            if ($game.status -eq "rendered") { continue }
            if (-not $RetryFailed -and $game.status -eq "failed") { continue }
        }

        $runCount++
        Write-Log "[$runCount] $($game.name)"
        $game.status = "running"
        $game.error = ""
        $game.updatedAt = [DateTime]::UtcNow.ToString("o")
        Save-State $state

        $started = Get-Date
        if (-not $NoTitleProbe -and [string]::IsNullOrWhiteSpace($game.titleId)) {
            try {
                $title = Get-TitleInfo $file.FullName
                if ($title) {
                    $game.titleId = $title.titleId
                    $game.titleName = $title.titleName
                    $game.region = $title.region
                    $game.discNumber = $title.discNumber
                    $game.multiDisc = $title.multiDisc
                }
            }
            catch {
                Write-Warning "Title probe failed for $($game.name): $($_.Exception.Message)"
            }
        }

        $basePng = Join-Path $screensDir "$($game.slug).png"
        $summary = Join-Path $logsDir "$($game.slug).json"
        $runLog = Join-Path $logsDir "$($game.slug).log"
        Remove-Item $basePng, $summary, $runLog -Force -ErrorAction SilentlyContinue
        $png20 = Get-FramePng $basePng $FirstCaptureSeconds
        $png30 = Get-FramePng $basePng $SecondCaptureSeconds
        Remove-Item $png20, $png30 -Force -ErrorAction SilentlyContinue
        $game.attempts = [int]$game.attempts + 1
        Write-Log "  capture $FirstCaptureSeconds s and $SecondCaptureSeconds s ..."
        $runHdd = Join-Path $work "hdd-run.qcow2"
        $runEeprom = Join-Path $work "eeprom-run.bin"
        Remove-Item $runHdd, $runEeprom -Force -ErrorAction SilentlyContinue
        if (-not $NoIsolatedHdd) {
            & $qemuImgPath create -f qcow2 -F qcow2 -b $hddBase $runHdd | Out-Null
            if ($LASTEXITCODE -ne 0) {
                $game.status = "failed"
                $game.render = $false
                $game.phase = "overlay failed"
                $game.error = "qemu-img could not create the per-game HDD overlay"
                Save-State $state
                if (-not $NoPage) { Write-CompatibilityPage $state }
                continue
            }
        }
        else {
            $runHdd = $hddBase
        }
        Copy-Item $eepromBase $runEeprom -Force
        $sequence = Invoke-Sequence $file.FullName @($FirstCaptureSeconds, $SecondCaptureSeconds) $basePng $summary $runLog $runHdd $runEeprom
        if (-not $NoIsolatedHdd) {
            Remove-Item $runHdd -Force -ErrorAction SilentlyContinue
        }
        Remove-Item $runEeprom -Force -ErrorAction SilentlyContinue
        $c20 = $sequence.Captures["$FirstCaptureSeconds"]
        $c30 = $sequence.Captures["$SecondCaptureSeconds"]
        $dashboard20 = $c20.Ok -and $dashboardHashes.ContainsKey($FirstCaptureSeconds) -and
            ((Get-Hamming $c20.Hash $dashboardHashes[$FirstCaptureSeconds]) -le $DashboardDistance)
        $dashboard30 = $c30.Ok -and $dashboardHashes.ContainsKey($SecondCaptureSeconds) -and
            ((Get-Hamming $c30.Hash $dashboardHashes[$SecondCaptureSeconds]) -le $DashboardDistance)
        $valid20 = [bool]($c20.Valid -and -not $dashboard20)
        $valid30 = [bool]($c30.Valid -and -not $dashboard30)
        $valid45 = $false
        $valid60 = $false
        $dashboard45 = $false
        $dashboard60 = $false
        $c45 = $null
        $c60 = $null
        $png45 = ""
        $png60 = ""

        if (-not $valid20 -and -not $valid30) {
            Write-Log "  retrying at $RetryFirstSeconds s and $RetrySecondSeconds s ..."
            $retryBase = Join-Path $screensDir "$($game.slug)-retry.png"
            $retrySummary = Join-Path $logsDir "$($game.slug)-retry.json"
            $retryLog = Join-Path $logsDir "$($game.slug)-retry.log"
            Remove-Item $retryBase, $retrySummary, $retryLog -Force -ErrorAction SilentlyContinue
            Remove-Item $runHdd, $runEeprom -Force -ErrorAction SilentlyContinue
            if (-not $NoIsolatedHdd) {
                & $qemuImgPath create -f qcow2 -F qcow2 -b $hddBase $runHdd | Out-Null
                if ($LASTEXITCODE -ne 0) {
                    $game.status = "failed"
                    $game.render = $false
                    $game.phase = "overlay failed"
                    $game.error = "qemu-img could not create the retry HDD overlay"
                    Save-State $state
                    if (-not $NoPage) { Write-CompatibilityPage $state }
                    continue
                }
            }
            else {
                $runHdd = $hddBase
            }
            Copy-Item $eepromBase $runEeprom -Force
            $retry = Invoke-Sequence $file.FullName @($RetryFirstSeconds, $RetrySecondSeconds) $retryBase $retrySummary $retryLog $runHdd $runEeprom
            if (-not $NoIsolatedHdd) {
                Remove-Item $runHdd -Force -ErrorAction SilentlyContinue
            }
            Remove-Item $runEeprom -Force -ErrorAction SilentlyContinue
            $c45 = $retry.Captures["$RetryFirstSeconds"]
            $c60 = $retry.Captures["$RetrySecondSeconds"]
            $png45 = Get-FramePng $retryBase $RetryFirstSeconds
            $png60 = Get-FramePng $retryBase $RetrySecondSeconds
            $dashboard45 = $c45.Ok -and $dashboardHashes.ContainsKey($RetryFirstSeconds) -and
                ((Get-Hamming $c45.Hash $dashboardHashes[$RetryFirstSeconds]) -le $DashboardDistance)
            $dashboard60 = $c60.Ok -and $dashboardHashes.ContainsKey($RetrySecondSeconds) -and
                ((Get-Hamming $c60.Hash $dashboardHashes[$RetrySecondSeconds]) -le $DashboardDistance)
            $valid45 = [bool]($c45.Valid -and -not $dashboard45)
            $valid60 = [bool]($c60.Valid -and -not $dashboard60)
            $game.render45 = $valid45
            $game.render60 = $valid60
            $game.phase45 = if (-not $c45.Ok) { "no capture" } elseif ($dashboard45) { "dashboard" } elseif ($c45.Boot) { "boot" } elseif ($valid45) { "game" } else { "black" }
            $game.phase60 = if (-not $c60.Ok) { "no capture" } elseif ($dashboard60) { "dashboard" } elseif ($c60.Boot) { "boot" } elseif ($valid60) { "game" } else { "black" }
            if ($c45.Ok) {
                try {
                    Save-Thumbnail $png45 (Join-Path $assetsDir "$($game.slug)-45s.jpg")
                    $game.screenshot45 = "assets/compatibility/$($game.slug)-45s.jpg"
                }
                catch {
                    $game.error = "thumbnail conversion failed: $($_.Exception.Message)"
                }
            }
            if ($c60.Ok) {
                try {
                    Save-Thumbnail $png60 (Join-Path $assetsDir "$($game.slug)-60s.jpg")
                    $game.screenshot60 = "assets/compatibility/$($game.slug)-60s.jpg"
                }
                catch {
                    $game.error = "thumbnail conversion failed: $($_.Exception.Message)"
                }
            }
        }
        $game.durationSeconds = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
        $game.frames = 0
        $game.render20 = $valid20
        $game.render30 = $valid30
        $game.phase20 = if (-not $c20.Ok) { "no capture" } elseif ($dashboard20) { "dashboard" } elseif ($c20.Boot) { "boot" } elseif ($valid20) { "game" } else { "black" }
        $game.phase30 = if (-not $c30.Ok) { "no capture" } elseif ($dashboard30) { "dashboard" } elseif ($c30.Boot) { "boot" } elseif ($valid30) { "game" } else { "black" }
        if ($c20.Ok) {
            $game.average20 = $c20.Stats.Average
            $game.bright20 = $c20.Stats.BrightFraction
            $game.max20 = $c20.Stats.Maximum
        }
        if ($c30.Ok) {
            $game.average30 = $c30.Stats.Average
            $game.bright30 = $c30.Stats.BrightFraction
            $game.max30 = $c30.Stats.Maximum
        }
        $game.average = if ($c30.Ok) { $game.average30 } elseif ($c20.Ok) { $game.average20 } else { 0 }
        $game.brightFraction = if ($c30.Ok) { $game.bright30 } elseif ($c20.Ok) { $game.bright20 } else { 0 }
        $game.maximum = if ($c30.Ok) { $game.max30 } elseif ($c20.Ok) { $game.max20 } else { 0 }

        # Keep both thumbnails; the page shows the 20s and 30s frames side by side.
        $game.screenshot20 = ""
        $game.screenshot30 = ""
        if ($c20.Ok) {
            try {
                Save-Thumbnail $png20 (Join-Path $assetsDir "$($game.slug)-20s.jpg")
                $game.screenshot20 = "assets/compatibility/$($game.slug)-20s.jpg"
            }
            catch {
                $game.error = "thumbnail conversion failed: $($_.Exception.Message)"
            }
        }
        if ($c30.Ok) {
            try {
                Save-Thumbnail $png30 (Join-Path $assetsDir "$($game.slug)-30s.jpg")
                $game.screenshot30 = "assets/compatibility/$($game.slug)-30s.jpg"
            }
            catch {
                $game.error = "thumbnail conversion failed: $($_.Exception.Message)"
            }
        }
        if ($null -eq $c45) { $game.phase45 = "not run" }
        if ($null -eq $c60) { $game.phase60 = "not run" }

        $game.screenshot = if ($game.screenshot20) { $game.screenshot20 } elseif ($game.screenshot30) { $game.screenshot30 } elseif ($game.screenshot45) { $game.screenshot45 } elseif ($game.screenshot60) { $game.screenshot60 } else { "" }

        $game.render = [bool]($valid20 -or $valid30 -or $valid45 -or $valid60)
        $game.phase = if ($valid20) { "game at 20s" } elseif ($valid30) { "game at 30s" } elseif ($valid45) { "game at 45s" } elseif ($valid60) { "game at 60s" } elseif ($dashboard20 -or $dashboard30 -or $dashboard45 -or $dashboard60) { "dashboard" } elseif ($game.phase20 -eq "boot" -or $game.phase30 -eq "boot" -or $game.phase45 -eq "boot" -or $game.phase60 -eq "boot") { "boot" } else { "black" }

        if ($game.render -and ($game.screenshot20 -or $game.screenshot30 -or $game.screenshot45 -or $game.screenshot60)) {
            $game.status = "rendered"
            $game.error = ""
        }
        else {
            $game.status = "failed"
            $game.render = $false
            $phases = @("20s: $($game.phase20)", "30s: $($game.phase30)")
            if ($null -ne $c45) { $phases += "45s: $($game.phase45)" }
            if ($null -ne $c60) { $phases += "60s: $($game.phase60)" }
            $game.error = $phases -join "; "
        }

        $game.updatedAt = [DateTime]::UtcNow.ToString("o")
        Save-State $state
        $phaseText = "20s=$($game.phase20), 30s=$($game.phase30)"
        if ($null -ne $c45) { $phaseText += ", 45s=$($game.phase45), 60s=$($game.phase60)" }
        Write-Log ("  {0}: {1} ({2}s)" -f $game.status, $phaseText, $game.durationSeconds)

        if (-not $NoPage) {
            Write-CompatibilityPage $state
        }
    }

    Save-State $state
    if (-not $NoPage) {
        Write-CompatibilityPage $state
    }

    $renderedCount = @($state.games.Values | Where-Object { $_.status -eq "rendered" }).Count
    $failedCount = @($state.games.Values | Where-Object { $_.status -eq "failed" }).Count
    $pendingCount = @($state.games.Values | Where-Object { $_.status -in @("pending", "running") }).Count
    Write-Output ""
    Write-Log "Scan state: $renderedCount render, $failedCount not render, $pendingCount pending."
    Write-Log "Resume with: pwsh -File scripts/compat-scan.ps1"
}
finally {
    Exit-ScanLock
}
