# Verify (or refresh) the core baseline the shell is built against.
#
# The core is a standalone binary and exports no C entry points. The shell
# depends on the command protocol and on the xemu version/commit pair, so this
# check compares those markers with the tracked baseline. A rebase must be
# deliberate: this check names every drift instead of letting a silently
# changed core break the shell at runtime.
param(
    [switch]$Refresh
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$coreTree = Join-Path $root 'core'
$baselinePath = Join-Path $coreTree 'xgrid-core/abi-baseline.json'
$versionPath = Join-Path $coreTree 'XEMU_VERSION'
$commitPath = Join-Path $coreTree 'XEMU_COMMIT'
$manifestPath = Join-Path $coreTree 'dist/xgrid-core.json'

foreach ($required in $versionPath, $commitPath) {
    if (-not (Test-Path $required)) { throw "missing $required" }
}

$version = (Get-Content $versionPath -TotalCount 1).Trim()
$commit = (Get-Content $commitPath -TotalCount 1).Trim()

if ($Refresh) {
    $baseline = [ordered]@{ version = $version; commit = $commit }
    $baseline | ConvertTo-Json -Depth 4 | Set-Content -Path $baselinePath -Encoding utf8
    Write-Host ("baseline written: XGridCore {0} {1}" -f $version, $commit.Substring(0, 12))
    exit 0
}

if (-not (Test-Path $baselinePath)) { throw "missing $baselinePath (run with -Refresh)" }
$baseline = Get-Content $baselinePath -Raw | ConvertFrom-Json
$problems = [System.Collections.Generic.List[string]]::new()

if ($baseline.version -ne $version) {
    $problems.Add("XGridCore version is $version, baseline expects $($baseline.version)")
}
if ($baseline.commit -ne $commit) {
    $problems.Add("XGridCore commit is $commit, baseline expects $($baseline.commit)")
}

if (Test-Path $manifestPath) {
    $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.version -and $manifest.version -ne $version) {
        $problems.Add("xgrid-core.json version is $($manifest.version), expected $version")
    }
}

if ($problems.Count -gt 0) {
    Write-Host 'CORE BASELINE FAIL'
    foreach ($problem in $problems) { Write-Host "  - $problem" }
    Write-Host 'If the change is deliberate, re-run scripts/core-baseline.ps1 -Refresh, then re-run the media boot checks.'
    exit 1
}

Write-Host ("CORE BASELINE OK: XGridCore {0} {1}" -f $version, $commit.Substring(0, 12))
