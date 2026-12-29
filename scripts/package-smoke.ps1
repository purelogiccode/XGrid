# Smoke-test the Windows installers in a release tree.
#
# Installs the x64 setup into a temporary per-user directory, checks the
# packaged CLI and frontend, then uninstalls. The ARM64 setup is verified by
# package-verify (PE architecture and hash); run this script on an ARM64 host
# with -Rid win-arm64 to exercise that setup interactively.
param(
    [string]$Dist = 'dist',
    [ValidateSet('win-x64', 'win-arm64')][string]$Rid = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$distPath = if ([System.IO.Path]::IsPathRooted($Dist)) { $Dist } else { Join-Path $root $Dist }
$setup = Join-Path $distPath "XGrid-Setup-$Rid.exe"
if (-not (Test-Path $setup)) { throw "missing installer: $setup" }

$dest = Join-Path ([System.IO.Path]::GetTempPath()) ("xgrid-smoke-" + [guid]::NewGuid().ToString('N'))
$data = Join-Path $dest 'data'
$install = Join-Path $dest 'app'
New-Item -ItemType Directory -Force $dest | Out-Null
$env:XGRID_FRONTEND_DATA_DIR = $data

try {
    $p = Start-Process -FilePath $setup -ArgumentList @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=$install"
    ) -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "installer exited with $($p.ExitCode)" }

    foreach ($file in 'XGrid.exe', 'XGrid.Cli.exe', 'core\xgrid\XGridCore.exe',
        'core\xgrid\librashader.dll', 'core\xgrid\presets\crt\crt-lottes.slangp',
        'core\xgrid\presets\signal\ntsc-composite.slangp') {
        if (-not (Test-Path (Join-Path $install $file))) { throw "installed tree is missing $file" }
    }
    $version = (& (Join-Path $install 'XGrid.Cli.exe') --version | Out-String).Trim()
    if ($version -notmatch '^XGrid \d+\.\d+\.\d+') { throw "unexpected CLI version: $version" }
    Write-Output ("smoke: {0} -> {1}" -f $setup, $version)
}
finally {
    $uninstall = Join-Path $install 'unins000.exe'
    if (Test-Path $uninstall) {
        Start-Process -FilePath $uninstall -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait | Out-Null
    }
    Remove-Item Env:\XGRID_FRONTEND_DATA_DIR -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
}
