# Run the release provenance, host-boundary, core-baseline, package and git
# gates together. Each gate already fails on its own; this wrapper makes the
# "green in the same run" requirement explicit and keeps the order stable.
#
# The package gate verifies an existing release tree. Pass -BuildPackage to
# create it first, or run scripts/package.ps1 yourself.
#
# Usage:
#   pwsh -File scripts/release-gates.ps1
#   pwsh -File scripts/release-gates.ps1 -Rids win-x64
#   pwsh -File scripts/release-gates.ps1 -Rids win-x64 -BuildPackage
param(
    [string[]]$Rids = @('win-x64'),
    [switch]$BuildPackage,
    [switch]$SkipSmoke
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$python = Get-Command python -ErrorAction SilentlyContinue
if (-not $python) {
    throw 'Python is required for the provenance and host-boundary gates.'
}

$failed = [System.Collections.Generic.List[string]]::new()
$results = [System.Collections.Generic.List[object]]::new()

function Invoke-Gate([string]$name, [scriptblock]$action) {
    Write-Output "== $name =="
    & $action
    $code = $LASTEXITCODE
    $results.Add([pscustomobject]@{ Gate = $name; Exit = $code })
    if ($code -ne 0) {
        $failed.Add($name)
    }
}

Invoke-Gate 'dependency manifest' {
    & $python.Source .github/scripts/xemu_upstream_report.py --check
}

Invoke-Gate 'host include boundary' {
    & $python.Source .github/scripts/host_include_check.py
}

if (Test-Path (Join-Path $root 'References2/xemu-0.8.139')) {
    Invoke-Gate 'tree provenance' {
        & $python.Source .github/scripts/tree_provenance_check.py
    }
}
else {
    Write-Output '== tree provenance =='
    Write-Output 'SKIP: the local-only References2 oracle is absent'
}

Invoke-Gate 'port manifest' {
    & pwsh -File scripts/port-manifest.ps1 -Check
}

Invoke-Gate 'core baseline' {
    & pwsh -File scripts/core-baseline.ps1
}

if ($BuildPackage) {
    Invoke-Gate 'package build' {
        & pwsh -File scripts/package.ps1 -Rids ($Rids -join ',') -NoVerify
    }
}

$verifyArguments = @{
    Rids = ($Rids -join ',')
}
if ($SkipSmoke) {
    $verifyArguments.SkipSmoke = $true
}
Invoke-Gate 'package verify' {
    & pwsh -File scripts/package-verify.ps1 @verifyArguments
}

Invoke-Gate 'git audit' {
    & pwsh -File scripts/git-audit.ps1
}

Write-Output ''
$results | ForEach-Object {
    Write-Output ("{0,-24} {1}" -f $_.Gate, ($(if ($_.Exit -eq 0) { 'PASS' } else { "FAIL ($($_.Exit))" })))
}
if ($failed.Count -gt 0) {
    Write-Output ('RELEASE GATES FAIL: ' + ($failed -join ', '))
    exit 1
}

Write-Output 'RELEASE GATES PASS'
exit 0
