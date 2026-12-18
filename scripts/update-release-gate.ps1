<#
.SYNOPSIS
Installs the previous release, applies the new one with the update engine and
verifies the version, settings and a save-state file survive.

.DESCRIPTION
Runs on a release host. The new release tree must carry the signed
`update-manifest.json` and `update-manifest.json.sig`. The previous release is
downloaded from GitHub and installed (or extracted) into a temporary folder.
The new release's packaged `XGrid.Cli update apply` replaces that install, then
the script checks the installed version, `settings.json` and a save-state file.

The preferred native package (Windows installer, Linux AppImage, macOS DMG) is
used when it can be applied automatically. An unsigned Windows installer and an
ad-hoc signed macOS disk image are deliberately refused by the updater, so the
script uses the portable archive in that case unless `-Native` is passed.

.PARAMETER Dist
New release tree produced by scripts/package.ps1 (default `dist`).

.PARAMETER PreviousTag
Tag of the previous release; defaults to the latest published release.

.PARAMETER PreviousVersion
Bare version of the previous release; defaults to PreviousTag without `v`.

.PARAMETER Repository
GitHub repository in owner/name form.

.PARAMETER Rid
Runtime identifier to gate; detected from the host when omitted.

.PARAMETER Work
Temporary working directory; a unique temporary folder is used when omitted.

.PARAMETER Portable
Force the portable archive apply path.

.PARAMETER Native
Force the native package apply path (used on signed and notarized hosts).

.EXAMPLE
pwsh -File scripts/update-release-gate.ps1 -Dist dist -PreviousTag v0.7.0
#>
[CmdletBinding()]
param(
    [string]$Dist = 'dist',
    [string]$PreviousTag = '',
    [string]$PreviousVersion = '',
    [string]$Repository = 'purelogiccode/XGrid',
    [string]$Rid = '',
    [string]$Work = '',
    [switch]$Portable,
    [switch]$Native
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
$distPath = if ([System.IO.Path]::IsPathRooted($Dist)) { $Dist } else { Join-Path $repo $Dist }
if (-not (Test-Path $distPath)) { throw "missing release tree: $distPath" }
$distPath = (Resolve-Path $distPath).Path

function Fail([string]$Message) {
    Write-Host ("UPDATE GATE FAIL: " + $Message)
    exit 1
}

function Get-HostRid {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    if ($IsWindows) {
        if ($arch -eq [System.Runtime.InteropServices.Architecture]::X64) { return 'win-x64' }
        if ($arch -eq [System.Runtime.InteropServices.Architecture]::Arm64) { return 'win-arm64' }
    }
    elseif ($IsLinux) {
        if ($arch -eq [System.Runtime.InteropServices.Architecture]::X64) { return 'linux-x64' }
        if ($arch -eq [System.Runtime.InteropServices.Architecture]::Arm64) { return 'linux-arm64' }
    }
    elseif ($IsMacOS) {
        if ($arch -eq [System.Runtime.InteropServices.Architecture]::Arm64) { return 'osx-arm64' }
    }

    return ''
}

function Invoke-GitHub([string[]]$Arguments) {
    $previousError = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & gh @Arguments 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousError
    }
    if ($code -ne 0) {
        throw ("gh failed ({0}): {1}" -f $code, (($output | Out-String).Trim()))
    }
    return @($output)
}

function Extract-Archive([string]$Archive, [string]$Destination) {
    if (Test-Path $Destination) { Remove-Item -Recurse -Force $Destination }
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    if ($Archive.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase)) {
        Expand-Archive -LiteralPath $Archive -DestinationPath $Destination -Force
        return
    }

    & tar -xzf $Archive -C $Destination
    if ($LASTEXITCODE -ne 0) { throw "tar failed for $Archive" }
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Start-Installer([string]$Installer, [string]$InstallDirectory) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=$InstallDirectory")
    $process = Start-Process -FilePath $Installer -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "installer exited with $($process.ExitCode)"
    }
}

if ([string]::IsNullOrWhiteSpace($Rid)) { $Rid = Get-HostRid }
if ([string]::IsNullOrWhiteSpace($Rid)) { Fail 'this host has no supported release RID' }

$manifestPath = Join-Path $distPath 'update-manifest.json'
$signaturePath = Join-Path $distPath 'update-manifest.json.sig'
if (-not (Test-Path $manifestPath)) { Fail "missing $manifestPath" }
if (-not (Test-Path $signaturePath)) { Fail "missing $signaturePath" }

if ([string]::IsNullOrWhiteSpace($PreviousTag)) {
    try {
        $latest = Invoke-GitHub @('release', 'view', '--repo', $Repository, '--json', 'tagName', '--jq', '.tagName')
        $PreviousTag = (($latest | Out-String).Trim() -split "`n")[-1].Trim()
    }
    catch {
        Fail "no previous release tag (pass -PreviousTag): $($_.Exception.Message)"
    }
}
if ([string]::IsNullOrWhiteSpace($PreviousTag)) { Fail 'no previous release tag was found' }
if ([string]::IsNullOrWhiteSpace($PreviousVersion)) { $PreviousVersion = $PreviousTag.TrimStart('v') }

$archiveExtension = if ($Rid.StartsWith('win-', [StringComparison]::Ordinal)) { '.zip' } else { '.tar.gz' }
$newArchiveName = "XGrid-$Rid$archiveExtension"
$newArchive = Join-Path $distPath $newArchiveName
if (-not (Test-Path $newArchive)) { Fail "missing new portable archive: $newArchiveName" }

$workPath = if ([string]::IsNullOrWhiteSpace($Work)) {
    Join-Path ([System.IO.Path]::GetTempPath()) ("xgrid-update-gate-" + [guid]::NewGuid().ToString('N'))
}
elseif ([System.IO.Path]::IsPathRooted($Work)) { $Work }
else { Join-Path $repo $Work }
New-Item -ItemType Directory -Path $workPath -Force | Out-Null
$passed = $false
$savedStatePath = $env:XGRID_UPDATE_STATE_PATH
try {
    $newDir = Join-Path $workPath 'new'
    Extract-Archive $newArchive $newDir
    $cliName = if ($Rid.StartsWith('win-', [StringComparison]::Ordinal)) { 'XGrid.Cli.exe' } else { 'XGrid.Cli' }
    $newCli = Join-Path $newDir $cliName
    if (-not (Test-Path $newCli)) { Fail "the new archive has no $cliName" }

    $verifyOutput = & $newCli update verify --manifest $manifestPath --signature $signaturePath 2>&1
    if ($LASTEXITCODE -ne 0) {
        Fail ("the signed update manifest did not verify: " + (($verifyOutput | Out-String).Trim()))
    }
    Write-Host (($verifyOutput | Select-Object -First 1 | Out-String).Trim())

    $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
    $newVersion = [string]$manifest.version
    if ([string]::IsNullOrWhiteSpace($newVersion)) { Fail 'the update manifest has no version' }
    $asset = @($manifest.assets | Where-Object { [string]$_.rid -eq $Rid } | Select-Object -First 1)
    if ($asset.Count -eq 0) { Fail "the update manifest has no $Rid package" }
    $asset = $asset[0]

    $mode = 'portable'
    if (-not $Portable) {
        $kind = [string]$asset.installerKind
        if ($Rid.StartsWith('win-', [StringComparison]::Ordinal) -and $kind -eq 'installer') {
            $installerPath = Join-Path $distPath (Split-Path ([uri]$asset.url).AbsolutePath -Leaf)
            $signature = if (Test-Path $installerPath) { Get-AuthenticodeSignature -LiteralPath $installerPath } else { $null }
            if ($Native -or ($signature -and $signature.Status -eq 'Valid')) {
                $mode = 'installer'
            }
        }
        elseif ($Rid.StartsWith('linux-', [StringComparison]::Ordinal) -and $kind -eq 'appimage') {
            $mode = 'appimage'
        }
        elseif ($Rid.StartsWith('osx-', [StringComparison]::Ordinal) -and $kind -eq 'dmg' -and $Native) {
            $mode = 'dmg'
        }
    }

    $previousDir = Join-Path $workPath 'previous'
    New-Item -ItemType Directory -Path $previousDir -Force | Out-Null
    Invoke-GitHub @(
        'release', 'download', $PreviousTag,
        '--repo', $Repository,
        '--dir', $previousDir,
        '--pattern', "*$Rid*",
        '--clobber'
    ) | Out-Null

    $dataDir = Join-Path $workPath 'data'
    $saveRoot = Join-Path $dataDir 'xemu'
    New-Item -ItemType Directory -Path $saveRoot -Force | Out-Null
    $settingsPath = Join-Path $dataDir 'settings.json'
    $saveStatePath = Join-Path $saveRoot 'xgrid-update-gate.state'
    [System.IO.File]::WriteAllText($settingsPath, '{"schemaVersion":1,"language":"de","filter":"linear"}')
    [System.IO.File]::WriteAllBytes($saveStatePath, [byte[]](0..63))
    $settingsHash = Get-Sha256 $settingsPath
    $saveStateHash = Get-Sha256 $saveStatePath

    $statePath = Join-Path $workPath 'update-state.json'
    $env:XGRID_UPDATE_STATE_PATH = $statePath

    $applyPackage = $newArchive
    $applyKind = 'archive'
    $applySha = Get-Sha256 $newArchive
    $applySize = (Get-Item $newArchive).Length
    if ($mode -ne 'portable') {
        $applyPackage = Join-Path $distPath (Split-Path ([uri]$asset.url).AbsolutePath -Leaf)
        if (-not (Test-Path $applyPackage)) { Fail "missing native package $applyPackage" }
        $applyKind = [string]$asset.installerKind
        $applySha = ([string]$asset.sha256).ToLowerInvariant()
        $applySize = [long]$asset.size
    }

    $state = [ordered]@{
        SchemaVersion = 1
        Channel = 'stable'
        CheckOnStartup = $false
        StagedVersion = $newVersion
        StagedPath = $applyPackage
        StagedKind = $applyKind
        StagedSha256 = $applySha
        StagedSize = $applySize
    }
    [System.IO.File]::WriteAllText(
        $statePath,
        ($state | ConvertTo-Json -Depth 4),
        [System.Text.UTF8Encoding]::new($false))

    $applyArgs = [System.Collections.Generic.List[string]]::new()
    $applyArgs.Add('update')
    $applyArgs.Add('apply')
    $applyArgs.Add('--json')
    $applyArgs.Add('--data-dir')
    $applyArgs.Add($dataDir)
    $applyArgs.Add('--running-version')
    $applyArgs.Add($PreviousVersion)
    if ($mode -eq 'portable') {
        $applyArgs.Add('--portable-consent')
    }

    $installDir = Join-Path $workPath 'app'
    $appImageTarget = ''
    $macTarget = ''
    if ($mode -eq 'portable') {
        $previousArchive = Join-Path $previousDir $newArchiveName
        if (-not (Test-Path $previousArchive)) { Fail "missing previous archive $newArchiveName in $PreviousTag" }
        Extract-Archive $previousArchive $installDir
        $applyArgs.Add('--install-dir')
        $applyArgs.Add($installDir)
    }
    elseif ($mode -eq 'installer') {
        $previousInstaller = Join-Path $previousDir "XGrid-Setup-$Rid.exe"
        if (-not (Test-Path $previousInstaller)) { Fail "missing previous installer XGrid-Setup-$Rid.exe in $PreviousTag" }
        Start-Installer $previousInstaller $installDir
        $applyArgs.Add('--install-dir')
        $applyArgs.Add($installDir)
    }
    elseif ($mode -eq 'appimage') {
        $previousAppImage = Join-Path $previousDir "XGrid-$Rid.AppImage"
        if (-not (Test-Path $previousAppImage)) { Fail "missing previous AppImage XGrid-$Rid.AppImage in $PreviousTag" }
        New-Item -ItemType Directory -Path $installDir -Force | Out-Null
        $appImageTarget = Join-Path $installDir "XGrid-$Rid.AppImage"
        Copy-Item -LiteralPath $previousAppImage -Destination $appImageTarget -Force
        if (-not $IsWindows) { & chmod 0755 $appImageTarget }
        $applyArgs.Add('--install-file')
        $applyArgs.Add($appImageTarget)
    }
    elseif ($mode -eq 'dmg') {
        $previousDmg = Join-Path $previousDir "XGrid-$Rid.dmg"
        if (-not (Test-Path $previousDmg)) { Fail "missing previous DMG XGrid-$Rid.dmg in $PreviousTag" }
        $applications = Join-Path $workPath 'Applications'
        New-Item -ItemType Directory -Path $applications -Force | Out-Null
        $mount = Join-Path $workPath 'dmg-mount'
        New-Item -ItemType Directory -Path $mount -Force | Out-Null
        & hdiutil attach $previousDmg -nobrowse -readonly -mountpoint $mount | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'could not mount the previous DMG' }
        try {
            Copy-Item -LiteralPath (Join-Path $mount 'XGrid.app') -Destination $applications -Recurse -Force
        }
        finally {
            & hdiutil detach $mount -quiet | Out-Null
        }
        $macTarget = Join-Path $applications 'XGrid.app'
        $applyArgs.Add('--app-bundle')
        $applyArgs.Add($macTarget)
    }

    $applyOutput = & $newCli @applyArgs 2>&1
    $applyCode = $LASTEXITCODE
    $applyText = ($applyOutput | Out-String).Trim()
    Write-Host $applyText
    if ($applyCode -ne 0) { Fail "update apply exited with $applyCode" }
    try {
        $applyResult = $applyText | ConvertFrom-Json
    }
    catch {
        Fail "update apply did not return JSON: $applyText"
    }
    if (-not $applyResult.succeeded) {
        Fail ("update apply did not succeed: " + [string]$applyResult.message)
    }

    if ($mode -eq 'appimage') {
        $actualHash = Get-Sha256 $appImageTarget
        if ($actualHash -ne ([string]$asset.sha256).ToLowerInvariant()) {
            Fail "the AppImage file was not replaced with the verified package"
        }
        $previousExtractMode = $env:APPIMAGE_EXTRACT_AND_RUN
        $env:APPIMAGE_EXTRACT_AND_RUN = '1'
        try {
            $versionOutput = & $appImageTarget --version 2>&1
            $appImageExit = $LASTEXITCODE
        }
        finally {
            if ($null -eq $previousExtractMode) {
                Remove-Item Env:\APPIMAGE_EXTRACT_AND_RUN -ErrorAction SilentlyContinue
            }
            else {
                $env:APPIMAGE_EXTRACT_AND_RUN = $previousExtractMode
            }
        }
        if ($appImageExit -ne 0) { Fail 'the updated AppImage did not start' }
        if (($versionOutput | Out-String).Trim() -notmatch [regex]::Escape("XGrid $newVersion")) {
            Fail ("unexpected AppImage version: " + (($versionOutput | Out-String).Trim()))
        }
    }
    elseif ($mode -eq 'dmg') {
        $versionFile = Join-Path $macTarget 'Contents/Resources/VERSION'
        $installedVersion = (Get-Content $versionFile -Raw).Trim()
        if ($installedVersion -ne $newVersion) {
            Fail "the updated app bundle reports $installedVersion, expected $newVersion"
        }
    }
    else {
        $versionFile = Join-Path $installDir 'VERSION'
        $installedVersion = (Get-Content $versionFile -Raw).Trim()
        if ($installedVersion -ne $newVersion) {
            Fail "the installed VERSION is $installedVersion, expected $newVersion"
        }
        $installedCli = Join-Path $installDir $cliName
        if (-not (Test-Path $installedCli)) { Fail "the updated install has no $cliName" }
        $versionOutput = & $installedCli --version 2>&1
        if ($LASTEXITCODE -ne 0) { Fail 'the updated CLI did not start' }
        if (($versionOutput | Out-String).Trim() -notmatch [regex]::Escape("XGrid $newVersion")) {
            Fail ("unexpected installed CLI version: " + (($versionOutput | Out-String).Trim()))
        }
    }

    if ((Get-Sha256 $settingsPath) -ne $settingsHash) {
        Fail 'settings.json changed while the update was applied'
    }
    if ((Get-Sha256 $saveStatePath) -ne $saveStateHash) {
        Fail 'the save-state file changed while the update was applied'
    }

    Write-Host ("UPDATE GATE PASS: {0} -> {1} ({2})" -f $PreviousTag, $newVersion, $mode)
    $passed = $true
}
finally {
    if ($null -eq $savedStatePath) {
        Remove-Item Env:\XGRID_UPDATE_STATE_PATH -ErrorAction SilentlyContinue
    }
    else {
        $env:XGRID_UPDATE_STATE_PATH = $savedStatePath
    }
    if ($passed -and -not [string]::IsNullOrWhiteSpace($Work)) {
        # Keep an explicit work folder for inspection.
    }
    elseif ($passed -and (Test-Path $workPath)) {
        Remove-Item -Recurse -Force $workPath -ErrorAction SilentlyContinue
    }
}
exit 0
