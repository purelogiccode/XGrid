# compat-scan.ps1 - render every CHD in the library and build a GitHub Pages gallery.
#
# The scan launches the packaged frontend in headless mode once per CHD with the
# simplest picture configuration (OpenGL, 1x, nearest, no audio, no overlays),
# takes the screenshot after a short wait and records one of two outcomes:
# render or not render. If the Xbox boot animation is still on screen, it
# automatically retries with a longer wait. Results live in a resumable state
# file, so a stopped scan continues where it left off.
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
    [int]$CaptureAfterSeconds = 10,
    [int]$TimeoutSeconds = 240,
    [int]$BootRetries = 1,
    [int]$MaxGames = 0,
    [string]$Only = "",
    [switch]$RetryFailed,
    [switch]$Force,
    [switch]$Reset,
    [switch]$NoTitleProbe,
    [switch]$NoIsolatedHdd,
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

$guestFrames = [int]($CaptureAfterSeconds * 60)
if ($guestFrames -lt 300) {
    $guestFrames = 300
}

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
            captureAfterSeconds = $CaptureAfterSeconds
            guestFrames = $guestFrames
            bootRetries = $BootRetries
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
# GitHub Pages writer. A tested game is either render or not render.
# ---------------------------------------------------------------------------

function Write-CompatibilityPage($State) {
    $entries = [System.Collections.Generic.List[object]]::new()
    $pending = 0
    $rendered = 0
    $noRender = 0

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
        }

        $entries.Add([ordered]@{
            name = $game.name
            relativePath = $game.relativePath
            titleId = $game.titleId
            titleName = $game.titleName
            region = $game.region
            discNumber = $game.discNumber
            status = $status
            render = [bool]$game.render
            phase = $game.phase
            screenshot = $game.screenshot
            average = $game.average
            brightFraction = $game.brightFraction
            maximum = $game.maximum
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
<title>XGrid compatibility gallery</title>
<style>
:root { color-scheme: dark; --bg:#0b1110; --panel:#131d1b; --line:#263b36; --ink:#e8f2ef; --muted:#9bb3ad; --green:#39d98a; --red:#ff6b6b; --amber:#f6c453; }
* { box-sizing:border-box; }
body { margin:0; background:var(--bg); color:var(--ink); font:15px/1.5 system-ui,-apple-system,"Segoe UI",sans-serif; }
header { padding:2.5rem 1.5rem 1.5rem; border-bottom:1px solid var(--line); background:linear-gradient(180deg,#10201d,#0b1110); }
.wrap { max-width:1180px; margin:0 auto; }
h1 { margin:0 0 .4rem; font-size:clamp(1.7rem,3vw,2.5rem); letter-spacing:-.02em; }
p.lead { margin:.2rem 0; color:var(--muted); max-width:72ch; }
.chips { display:flex; flex-wrap:wrap; gap:.5rem; margin-top:1.2rem; }
.chip { padding:.35rem .7rem; border:1px solid var(--line); border-radius:999px; background:var(--panel); color:var(--muted); font-size:.85rem; }
.chip b { color:var(--ink); }
.controls { display:flex; flex-wrap:wrap; gap:.7rem; padding:1.2rem 1.5rem; max-width:1180px; margin:0 auto; }
input, select { background:var(--panel); color:var(--ink); border:1px solid var(--line); border-radius:8px; padding:.65rem .8rem; font:inherit; }
input { flex:1 1 260px; }
select { flex:0 1 190px; }
main { max-width:1180px; margin:0 auto; padding:0 1.5rem 3rem; }
.grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(250px,1fr)); gap:1rem; }
.card { background:var(--panel); border:1px solid var(--line); border-radius:12px; overflow:hidden; display:flex; flex-direction:column; }
.card img { display:block; width:100%; aspect-ratio:4/3; object-fit:cover; background:#000; }
.card .body { padding:.8rem .9rem 1rem; }
.card h2 { font-size:1rem; margin:0 0 .35rem; line-height:1.3; }
.meta { color:var(--muted); font-size:.8rem; }
.row { display:flex; align-items:center; justify-content:space-between; gap:.5rem; margin-top:.55rem; }
.badge { display:inline-block; padding:.15rem .5rem; border-radius:999px; font-size:.75rem; font-weight:600; }
.yes { background:rgba(57,217,138,.15); color:var(--green); }
.no { background:rgba(255,107,107,.15); color:var(--red); }
.pending { background:rgba(155,179,173,.15); color:var(--muted); }
.empty { border:1px dashed var(--line); border-radius:12px; padding:2rem; text-align:center; color:var(--muted); }
footer { border-top:1px solid var(--line); color:var(--muted); padding:1.5rem; font-size:.85rem; }
footer a { color:var(--green); }
</style>
</head>
<body>
<header><div class="wrap">
<h1>XGrid compatibility gallery</h1>
<p class="lead">Every tested CHD has one of two outcomes: <b>render</b> or <b>not render</b>. Each render card is a screenshot the core wrote after the Xbox boot animation, using the simplest picture configuration: OpenGL, 1x resolution, nearest filtering, no audio and no overlays.</p>
<div class="chips" id="chips"></div>
</div></header>
<div class="controls">
<input id="search" type="search" placeholder="Search a title, title ID or file name..." autocomplete="off">
<select id="status">
<option value="all">All tested games</option>
<option value="rendered">Render</option>
<option value="failed">Not render</option>
</select>
</div>
<main><div id="grid" class="grid"></div><div id="empty" class="empty" hidden>No games match this filter yet.</div></main>
<footer><div class="wrap">
Generated __GENERATED__. Render means the core produced a non-black game picture after a __CAPTURE__-second wait; if the Xbox boot animation is still on screen, the scan automatically retries with a longer wait. Not render means it produced a black screen, stayed at the boot animation, timed out or failed. This is not a playability rating. OpenGL __SCALE__x, nearest filter, no audio. The scan is resumable with <code>scripts/compat-scan.ps1</code>.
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
function label(game) {
  if (isRender(game)) return ["Render", "yes"];
  if (isPending(game)) return ["Pending", "pending"];
  return ["Not render", "no"];
}
function chipsHtml() {
  const s = DATA.summary;
  return `<span class="chip"><b>${s.tested}</b> tested</span>
    <span class="chip"><b>${s.rendered}</b> render</span>
    <span class="chip"><b>${s.noRender}</b> not render</span>
    <span class="chip"><b>${s.pending}</b> untested</span>
    <span class="chip"><b>${s.total}</b> CHD files</span>`;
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
    if (wanted === "rendered" && !isRender(game)) continue;
    if (wanted === "failed" && isRender(game) || wanted === "failed" && isPending(game)) continue;
    shown++;
    const card = document.createElement("article");
    card.className = "card";
    const image = game.screenshot
      ? `<a href="${esc(game.screenshot)}" target="_blank" rel="noopener"><img loading="lazy" src="${esc(game.screenshot)}" alt="${esc(game.name)} screenshot"></a>`
      : `<div style="aspect-ratio:4/3;background:#000;display:grid;place-items:center;color:#52645f;font-size:.8rem">no screenshot</div>`;
    card.innerHTML = `${image}<div class="body">
      <h2>${esc(game.titleName || game.name)}</h2>
      <div class="meta">${esc(game.titleId || "unknown title ID")}${game.region ? ` · region ${game.region}` : ""}${game.discNumber ? ` · disc ${game.discNumber}` : ""}</div>
      <div class="row"><span class="badge ${cls}">${text}</span><span class="meta">${esc(game.phase)}${game.durationSeconds ? ` · ${game.durationSeconds}s` : ""}</span></div>
      ${game.error ? `<div class="meta" style="margin-top:.35rem">${esc(game.error)}</div>` : ""}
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
        Replace("__CAPTURE__", [string]$settings.captureAfterSeconds).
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
    $state.settings.captureAfterSeconds = $CaptureAfterSeconds
    $state.settings.guestFrames = $guestFrames
    $state.settings.bootRetries = $BootRetries
    $state.settings.timeoutSeconds = $TimeoutSeconds
    foreach ($legacy in @("skipBootSeconds", "captureSeconds")) {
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
                phase = "pending"
                screenshot = ""
                png = ""
                titleId = ""
                titleName = ""
                region = 0
                discNumber = 0
                multiDisc = $false
                average = 0
                brightFraction = 0
                maximum = 0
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

    if (-not $NoIsolatedHdd) {
        $hddCopy = Join-Path $work "hdd.qcow2"
        if (-not (Test-Path $hddCopy)) {
            Write-Log "Copying the HDD image to $hddCopy (one time)..."
            Copy-Item $hddSource $hddCopy -Force
        }
    }
    else {
        $hddCopy = $hddSource
    }
    $eepromCopy = Join-Path $work "eeprom.bin"
    if (-not (Test-Path $eepromCopy) -or (Get-Item $eepromCopy).Length -ne (Get-Item $eepromSource).Length) {
        Copy-Item $eepromSource $eepromCopy -Force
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
        $png = Join-Path $screensDir "$($game.slug).png"
        $summary = Join-Path $logsDir "$($game.slug).json"
        $runLog = Join-Path $logsDir "$($game.slug).log"
        Remove-Item $png, $summary, $runLog -Force -ErrorAction SilentlyContinue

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

        $attempt = 0
        $boot = $false
        do {
            $attempt++
            $game.attempts = [int]$game.attempts + 1
            $framesThisRun = $guestFrames + (($attempt - 1) * 1800)
            $arguments = @(
                "--headless",
                "--guest-frames", "$framesThisRun",
                "--seconds", "$TimeoutSeconds",
                "--filter", "nearest",
                "--renderer", "OPENGL",
                "--scale", "1",
                "--audio", "none",
                "--bios", $biosPath,
                "--mcpx", $mcpxPath,
                "--eeprom", $eepromCopy,
                "--hdd", $hddCopy,
                "--disc", $file.FullName,
                "--screenshot", $png,
                "--summary", $summary,
                "--data-dir", $dataDir
            )
            $environment = @{
                "XGRID_DISABLE_STATISTICS" = "1"
                "XGRID_DISABLE_UPDATE_CHECK" = "1"
                "XGRID_DISABLE_BUG_REPORTS" = "1"
            }
            $result = Invoke-ProcessFile $frontend $arguments ($TimeoutSeconds + 30) $environment $runLog
            $elapsed = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
            $game.durationSeconds = $elapsed
            $game.frames = $framesThisRun

            if (-not (Test-Path $png)) {
                $game.status = "failed"
                $game.render = $false
                $game.phase = "no capture"
                $game.error = if ($result.TimedOut) { "timed out before the screenshot" } else { "no screenshot was written" }
                break
            }

            $stats = Get-ImageStats $png
            $game.average = $stats.Average
            $game.brightFraction = $stats.BrightFraction
            $game.maximum = $stats.Maximum
            $boot = ($stats.GreenFraction -gt 0.85 -and $stats.BrightFraction -lt 0.30 -and $stats.Average -lt 45)
            $game.phase = if ($boot) { "boot" } else { "game" }
            $game.render = ($stats.Maximum -ge 32 -and $stats.BrightFraction -ge 0.005)

            if ($boot -and $attempt -le $BootRetries) {
                Write-Log "  still at the boot animation; retrying with $($framesThisRun + 1800) frames"
                continue
            }
            break
        } while ($true)

        # Keep a thumbnail for both outcomes; a black or boot screen is evidence.
        $thumbnailOk = $false
        if (Test-Path $png) {
            $jpeg = Join-Path $assetsDir "$($game.slug).jpg"
            try {
                Save-Thumbnail $png $jpeg
                $game.screenshot = "assets/compatibility/$($game.slug).jpg"
                $game.png = $png
                $thumbnailOk = $true
            }
            catch {
                $game.error = "thumbnail conversion failed: $($_.Exception.Message)"
            }
        }

        if ($boot) {
            $game.render = $false
            $game.status = "failed"
            $game.error = "still at the Xbox boot animation after $($game.frames) frames"
        }
        elseif ($game.render -and $thumbnailOk) {
            $game.status = "rendered"
        }
        else {
            $game.status = "failed"
            if ($game.render -and -not $thumbnailOk) {
                $game.render = $false
                if ([string]::IsNullOrWhiteSpace($game.error)) {
                    $game.error = "the screenshot could not be converted for the page"
                }
            }
            elseif ([string]::IsNullOrWhiteSpace($game.error)) {
                $game.error = "the captured frame is black"
            }
        }

        $game.updatedAt = [DateTime]::UtcNow.ToString("o")
        Save-State $state
        Write-Log ("  {0}: {1} ({2}s, avg {3}, bright {4}, max {5})" -f `
            $game.status, $game.phase, $game.durationSeconds, $game.average, $game.brightFraction, $game.maximum)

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
