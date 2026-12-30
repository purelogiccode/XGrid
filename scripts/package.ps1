<#
.SYNOPSIS
Builds the reproducible release tree for the CLI and the Avalonia frontend.

.DESCRIPTION
This is the local, cross-platform replacement for the dormant `release.yml`
publish job (`docs/development/releasing.md`). For every runtime identifier it publishes the
frontend and the validation CLI self-contained and single-file, bundles both
into one archive, strips symbols and XML docs, adds the files a
GPL-2.0-or-later binary distribution must carry (`COPYING`, `LICENSE`,
`THIRD_PARTY_NOTICES.md`, the release notes), writes `VERSION`, archives with
fixed timestamps, sorted entries and executable modes, and records SHA-256 sums
plus a manifest.

The bundle for a RID carries the core when a build for that RID is available.
Windows, Linux and macOS cores are produced by the tracked build scripts; stage
them per RID with `-CoreRoot` when one host packages several platforms. The
macOS portable bundle is staged on Apple Silicon with
`scripts/stage-release-bundle.sh` (which bundles its Homebrew runtime dylibs)
and supplied with `-MacBundleRoot` when packaging on another host.

When a staged core directory carries an `xgrid2/` subfolder (or the host's
`core/dist/xgrid2/` matches the RID), the bundle also ships the secondary
xbased core under `core/xgrid2/` with its manifest, licenses, runtime library
and shader presets. `package-verify.ps1` checks those files, the Core2 manifest
identity and executable architecture for every RID listed in the package
manifest's `core2` object.

The output is a *release tree*:

    dist/
      XGrid-<rid>.zip|.tar.gz
      SHA256SUMS-<rid>.txt
      SHA256SUMS.txt
      package-manifest.json

`scripts/package-verify.ps1` is the acceptance gate and runs at the end unless
`-NoVerify` is passed. Cross-publishing works from any host (the runtime packs
are resolved by NuGet), so a Linux or macOS runner produces the same tree; the
only host-specific step in the verifier is the Windows CLI smoke run.

.PARAMETER Version
Bare semantic version written to every `VERSION` file. Defaults to the
`Version` MSBuild property (`Directory.Build.props`), so the packages and the
binaries cannot disagree.

.PARAMETER Rids
Runtime identifiers to publish (default: the five release RIDs).

.PARAMETER Output
Release-tree directory, relative to the repository root (default `dist`).

.PARAMETER Work
Intermediate publish directory (default `publish`, already git-ignored).

.PARAMETER CoreRoot
Directory that holds per-RID core build folders (`win-x64/`, `win-arm64/`, `linux-x64/`, `linux-arm64/`, `osx-arm64/`). A Windows, Linux or macOS folder is that host's `core/dist`
output; a macOS folder must be a flat `XGridCore` binary with `xgrid-core.json` and
`LICENSE.txt`. Use it when one host packages several RIDs and the cores were
built on their own platforms. Without it, the host's `core/dist` is used when
it matches the RID being packaged.

.PARAMETER AppImageRoot
Directory that holds per-RID Linux AppImage files (`linux-x64/XGrid-linux-x64.AppImage`,
`linux-arm64/XGrid-linux-arm64.AppImage`). Build each on its Linux host with
`scripts/build-linux-appimage.sh`; when supplied, the AppImage joins that RID's
checksums and the package manifest.

.PARAMETER MacDmgRoot
Directory that holds the macOS DMG (`osx-arm64/XGrid-osx-arm64.dmg`). Build it
on the Apple Silicon host; when supplied, the DMG joins that RID's checksums
and the package manifest.

.PARAMETER MacBundleRoot
Directory that holds the staged macOS portable bundle (`osx-arm64/`) built on
the Apple Silicon host with `scripts/stage-release-bundle.sh`. It already
carries the core and its bundled Homebrew runtime dylibs under
`core/xgrid/libs`; when supplied, the `osx-arm64` archive is produced from that
staged tree instead of cross-publishing and copying a raw core.

.PARAMETER Installer
Build the per-user Windows installers with Inno Setup. The compiler is read
from `-InnoSetup`, `INNO_SETUP`, or the standard Inno Setup install paths.
Each Windows bundle directory becomes `XGrid-Setup-<rid>.exe` in the release
tree and in that RID's checksums.

.PARAMETER InnoSetup
Path to `ISCC.exe`. Only used with `-Installer`.

.PARAMETER SkipCore
Do not bundle the XGrid core into any bundle. Development only: a release
bundle without the core cannot emulate anything.

.PARAMETER NoVerify
Do not run `scripts/package-verify.ps1` at the end.

.PARAMETER SignCertificate
PFX file used to Authenticode-sign the first-party Windows binaries and
installer. Defaults to `XGRID_SIGN_PFX`.

.PARAMETER SignCertificateBase64
Base64-encoded PFX for CI secrets. Defaults to `XGRID_SIGN_PFX_BASE64`.

.PARAMETER SignPassword
PFX password. Defaults to `XGRID_SIGN_PASSWORD`.

.PARAMETER SignThumbprint
Certificate thumbprint in the CurrentUser or LocalMachine store. Defaults to
`XGRID_SIGN_THUMBPRINT`.

.PARAMETER SignTimestampUrl
Authenticode timestamp server. Defaults to `XGRID_SIGN_TIMESTAMP` or
`http://timestamp.digicert.com`.

.PARAMETER SignTool
Explicit `signtool.exe`. Defaults to `SIGNTOOL`, PATH or the Windows SDK.

.PARAMETER SkipSign
Leave the Windows binaries unsigned even when a certificate is configured.

.PARAMETER SkipSignatureVerify
Skip the Authenticode chain verification after signing. Only for a
self-signed test certificate; release packages keep verification enabled.

.EXAMPLE
pwsh -File scripts/package.ps1
pwsh -File scripts/package.ps1 -Version 0.1.0 -Rids win-x64,win-arm64,linux-x64,linux-arm64
pwsh -File scripts/package.ps1 -CoreRoot cores
pwsh -File scripts/package.ps1 -CoreRoot cores -AppImageRoot appimages
pwsh -File scripts/package.ps1 -CoreRoot cores -AppImageRoot appimages -MacDmgRoot dmg -Installer
pwsh -File scripts/package.ps1 -CoreRoot cores -MacBundleRoot mac-bundles -MacDmgRoot dmg -Installer
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [string[]]$Rids = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64'),
    [string]$Output = 'dist',
    [string]$Work = 'publish',
    [string]$CoreRoot = '',
    [string]$AppImageRoot = '',
    [string]$MacDmgRoot = '',
    [string]$MacBundleRoot = '',
    [switch]$Installer,
    [string]$InnoSetup = '',
    [string]$SignCertificate = $env:XGRID_SIGN_PFX,
    [string]$SignCertificateBase64 = $env:XGRID_SIGN_PFX_BASE64,
    [string]$SignPassword = $env:XGRID_SIGN_PASSWORD,
    [string]$SignThumbprint = $env:XGRID_SIGN_THUMBPRINT,
    [string]$SignTimestampUrl = $(if ($env:XGRID_SIGN_TIMESTAMP) { $env:XGRID_SIGN_TIMESTAMP } else { 'http://timestamp.digicert.com' }),
    [string]$SignTool = '',
    [switch]$SkipSign,
    [switch]$SkipSignatureVerify,
    [switch]$SkipCore,
    [switch]$NoVerify
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $signRequested = -not $SkipSign -and (
        -not [string]::IsNullOrWhiteSpace($SignCertificate) -or
        -not [string]::IsNullOrWhiteSpace($SignCertificateBase64) -or
        -not [string]::IsNullOrWhiteSpace($SignThumbprint))
    if ($signRequested -and -not [OperatingSystem]::IsWindows()) {
        throw 'Windows signing must run on a Windows host.'
    }

    function Invoke-SignWindows([string[]]$SignPaths) {
        $signArguments = @{
            Path = $SignPaths
            TimestampUrl = $SignTimestampUrl
            SignTool = $SignTool
        }
        if (-not [string]::IsNullOrWhiteSpace($SignCertificateBase64)) {
            $signArguments.CertificateBase64 = $SignCertificateBase64
        }
        elseif (-not [string]::IsNullOrWhiteSpace($SignCertificate)) {
            $signArguments.CertificatePath = $SignCertificate
        }
        if (-not [string]::IsNullOrWhiteSpace($SignThumbprint)) {
            $signArguments.Thumbprint = $SignThumbprint
        }
        if (-not [string]::IsNullOrWhiteSpace($SignPassword)) {
            $signArguments.CertificatePassword = $SignPassword
        }
        if ($SkipSignatureVerify) {
            $signArguments.SkipVerify = $true
        }
        & (Join-Path $PSScriptRoot 'sign-windows.ps1') @signArguments
    }

    $supportedRids = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64')
    # `pwsh -File` passes "-Rids win-x64,linux-x64" as one literal string, so
    # split commas here instead of surprising the caller with a bad RID.
    $Rids = @($Rids | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($rid in $Rids) {
        if ($supportedRids -notcontains $rid) { throw "unsupported RID '$rid' (expected: $($supportedRids -join ', '))" }
    }

    if ([string]::IsNullOrWhiteSpace($Version)) {
        # One -getProperty prints the bare value; two or more print JSON.
        $probe = @(& dotnet msbuild src/XGrid.Cli/XGrid.Cli.csproj -getProperty:Version -nologo)
        if ($LASTEXITCODE -ne 0) { throw 'could not read the Version property with dotnet msbuild' }
        $text = ($probe -join "`n").Trim()
        $Version = if ($text.StartsWith('{', [StringComparison]::Ordinal)) {
            ([string]($text | ConvertFrom-Json).Properties.Version).Trim()
        }
        else { $text }
    }
    if ($Version -notmatch '^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$') {
        throw "version '$Version' is not a bare semantic version (no leading 'v')"
    }

    $notesPath = Join-Path $repo "docs/release-notes/v$Version.md"
    if (-not (Test-Path $notesPath)) { throw "missing release notes: docs/release-notes/v$Version.md" }

    $outputPath = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repo $Output }
    $workPath = if ([System.IO.Path]::IsPathRooted($Work)) { $Work } else { Join-Path $repo $Work }
    New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
    # The output directory is this script's product: clear a previous run so a
    # subset build cannot leave a stale archive in the release tree.
    foreach ($stale in Get-ChildItem $outputPath -File |
        Where-Object {
            $_.Name -like 'XGrid-*' -or
            $_.Name -like 'SHA256SUMS*' -or
            $_.Name -like 'update-manifest.json*' -or
            $_.Name -eq 'package-manifest.json'
        }) {
        Remove-Item -Force $stale.FullName
    }

    $commit = (& git rev-parse HEAD).Trim()
    $dirty = @(& git status --porcelain | Where-Object { $_ }).Count -gt 0
    $dotnet = (& dotnet --version).Trim()
    Write-Host ("PACKAGE XGrid {0} @ {1}{2}" -f $Version, $commit.Substring(0, 12), $(if ($dirty) { ' (dirty tree)' } else { '' }))
    Write-Host ("  dotnet {0}, RIDs: {1}" -f $dotnet, ($Rids -join ', '))

    # Sorted entry order and a fixed timestamp make the archives byte-stable for
    # the same inputs, instead of carrying each build's file times.
    $fixedTime = [datetimeoffset]::new(1980, 1, 1, 0, 0, 0, [timespan]::Zero)
    function Get-ArchiveFiles([string]$Directory) {
        return @(Get-ChildItem $Directory -Recurse -File | Sort-Object { $_.FullName } -CaseSensitive)
    }

    function New-DeterministicZip([string]$Directory, [string]$Path) {
        if (Test-Path $Path) { Remove-Item -Force $Path }
        $stream = [System.IO.File]::Create($Path)
        try {
            $zip = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
            try {
                foreach ($file in Get-ArchiveFiles $Directory) {
                    $name = [System.IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
                    $entry = $zip.CreateEntry($name, [System.IO.Compression.CompressionLevel]::SmallestSize)
                    $entry.LastWriteTime = $fixedTime
                    $input = [System.IO.File]::OpenRead($file.FullName)
                    try {
                        $target = $entry.Open()
                        try { $input.CopyTo($target) } finally { $target.Dispose() }
                    }
                    finally { $input.Dispose() }
                }
            }
            finally { $zip.Dispose() }
        }
        finally { $stream.Dispose() }
    }

    function New-DeterministicTarGz([string]$Directory, [string]$Path, [string[]]$Executables = @()) {
        if (Test-Path $Path) { Remove-Item -Force $Path }
        $executableSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($executable in $Executables) { [void]$executableSet.Add($executable) }
        $stream = [System.IO.File]::Create($Path)
        try {
            $gzip = [System.IO.Compression.GZipStream]::new($stream, [System.IO.Compression.CompressionLevel]::SmallestSize)
            try {
                $writer = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Ustar, $false)
                try {
                    foreach ($file in Get-ArchiveFiles $Directory) {
                        $name = [System.IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
                        $entry = [System.Formats.Tar.UstarTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, $name)
                        $entry.ModificationTime = $fixedTime
                        $entry.Mode = if ($executableSet.Contains($name)) {
                            # A tar entry that is not executable cannot start. The
                            # CLI, the frontend and a bundled core must be 0755.
                            [System.IO.UnixFileMode]::UserRead -bor [System.IO.UnixFileMode]::UserWrite -bor
                            [System.IO.UnixFileMode]::UserExecute -bor [System.IO.UnixFileMode]::GroupRead -bor
                            [System.IO.UnixFileMode]::GroupExecute -bor [System.IO.UnixFileMode]::OtherRead -bor
                            [System.IO.UnixFileMode]::OtherExecute
                        }
                        else {
                            [System.IO.UnixFileMode]::UserRead -bor [System.IO.UnixFileMode]::UserWrite -bor
                            [System.IO.UnixFileMode]::GroupRead -bor [System.IO.UnixFileMode]::OtherRead
                        }
                        $entry.DataStream = [System.IO.File]::OpenRead($file.FullName)
                        try { $writer.WriteEntry($entry) } finally { $entry.DataStream.Dispose() }
                    }
                }
                finally { $writer.Dispose() }
            }
            finally { $gzip.Dispose() }
        }
        finally { $stream.Dispose() }
    }

    # `XemuPaths` looks for the core at `core/xgrid/` beside the application. A
    # core build output is per platform, so packaging selects it by RID; without
    # `-CoreRoot` the host's own `core/dist` is used when it matches.
    $coreVersion = if (Test-Path (Join-Path $repo 'core/XEMU_VERSION')) {
        (Get-Content (Join-Path $repo 'core/XEMU_VERSION') -TotalCount 1).Trim()
    }
    else { '' }
    $defaultCoreDist = Join-Path $repo 'core/dist'
    $coreRootPath = if ([string]::IsNullOrWhiteSpace($CoreRoot)) {
        ''
    }
    elseif ([System.IO.Path]::IsPathRooted($CoreRoot)) { $CoreRoot }
    else { Join-Path $repo $CoreRoot }
    $appImageRootPath = if ([string]::IsNullOrWhiteSpace($AppImageRoot)) {
        ''
    }
    elseif ([System.IO.Path]::IsPathRooted($AppImageRoot)) { $AppImageRoot }
    else { Join-Path $repo $AppImageRoot }
    $macDmgRootPath = if ([string]::IsNullOrWhiteSpace($MacDmgRoot)) {
        ''
    }
    elseif ([System.IO.Path]::IsPathRooted($MacDmgRoot)) { $MacDmgRoot }
    else { Join-Path $repo $MacDmgRoot }
    $macBundleRootPath = if ([string]::IsNullOrWhiteSpace($MacBundleRoot)) {
        ''
    }
    elseif ([System.IO.Path]::IsPathRooted($MacBundleRoot)) { $MacBundleRoot }
    else { Join-Path $repo $MacBundleRoot }

    $macBundleSource = ''
    if (-not $SkipCore -and $macBundleRootPath -and ($Rids -contains 'osx-arm64')) {
        foreach ($candidate in @((Join-Path $macBundleRootPath 'osx-arm64'), $macBundleRootPath)) {
            $bundleLibs = Join-Path $candidate 'core/xgrid/libs'
            $bundleLibraries = if (Test-Path $bundleLibs) {
                @(Get-ChildItem $bundleLibs -File -Filter '*.dylib')
            }
            else { @() }
            if ((Test-Path (Join-Path $candidate 'XGrid')) -and
                (Test-Path (Join-Path $candidate 'XGrid.Cli')) -and
                (Test-Path (Join-Path $candidate 'core/xgrid/XGridCore')) -and
                (Test-Path (Join-Path $candidate 'core/xgrid/xgrid-core.json')) -and
                $bundleLibraries.Count -ge 5) {
                $macBundleSource = (Resolve-Path $candidate).Path
                break
            }
        }
        if (-not $macBundleSource) {
            throw "missing a staged osx-arm64 portable bundle at $macBundleRootPath/osx-arm64 with bundled core/xgrid/libs; build it with scripts/stage-release-bundle.sh on Apple Silicon"
        }
    }

    $iscc = ''
    if ($Installer) {
        $candidates = @(
            $InnoSetup,
            $env:INNO_SETUP,
            'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
            'C:\Program Files\Inno Setup 6\ISCC.exe'
        ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        $iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $iscc) {
            $command = Get-Command iscc -ErrorAction SilentlyContinue
            if ($command) { $iscc = $command.Source }
        }
        if (-not $iscc) {
            throw 'Inno Setup compiler not found; install Inno Setup or pass -InnoSetup <ISCC.exe>'
        }
        $iscc = (Resolve-Path $iscc).Path
        Write-Host ("INSTALLER Inno Setup {0}" -f $iscc)
    }

    function Get-CoreExecutable([string]$Rid) {
        if ($Rid.StartsWith('win-', [StringComparison]::Ordinal)) {
            return 'XGridCore.exe'
        }

        return 'XGridCore'
    }

    function Test-CoreDirectory([string]$Directory, [string]$Rid) {
        if ([string]::IsNullOrWhiteSpace($Directory) -or -not (Test-Path $Directory)) { return $false }
        $exe = Join-Path $Directory (Get-CoreExecutable $Rid)
        return (Test-Path $exe) -and (Test-Path (Join-Path $Directory 'xgrid-core.json'))
    }

    function Get-Core2Executable([string]$Rid) {
        if ($Rid.StartsWith('win-', [StringComparison]::Ordinal)) {
            return 'XGridCore2.exe'
        }

        return 'XGridCore2'
    }

    function Get-Core2Library([string]$Rid) {
        if ($Rid.StartsWith('win-', [StringComparison]::Ordinal)) { return 'librashader.dll' }
        if ($Rid.StartsWith('linux-', [StringComparison]::Ordinal)) { return 'librashader.so' }
        return 'librashader.dylib'
    }

    function Test-Core2Directory([string]$Directory, [string]$Rid) {
        if ([string]::IsNullOrWhiteSpace($Directory) -or -not (Test-Path $Directory)) { return $false }
        return (Test-Path (Join-Path $Directory (Get-Core2Executable $Rid))) -and
            (Test-Path (Join-Path $Directory 'xgrid-core.json'))
    }

    function Get-HostRid {
        $os = if ($IsWindows) { 'win' } elseif ($IsLinux) { 'linux' } elseif ($IsMacOS) { 'osx' } else { '' }
        $arch = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()) {
            'X64' { 'x64' }
            'Arm64' { 'arm64' }
            default { '' }
        }
        if ($os -and $arch) { return "$os-$arch" }
        return ''
    }

    function Find-StripTool {
        foreach ($candidate in @('C:\msys64\mingw64\bin\strip.exe', (Join-Path $env:SystemDrive 'msys64/mingw64/bin/strip.exe'))) {
            if (Test-Path $candidate) { return $candidate }
        }
        $command = Get-Command strip -ErrorAction SilentlyContinue
        if ($command) {
            return $command.Source
        }

        return $null
    }

    function Test-HostCanStrip([string]$Rid) {
        # Strip only the core built for this host's architecture. A cross-staged
        # ARM64 PE must be stripped with the ARM64 toolchain on its own host;
        # the x64 GNU strip cannot rewrite it safely.
        $hostArch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        if ($Rid -eq 'win-x64') { return $IsWindows -and $hostArch -eq 'X64' }
        if ($Rid -eq 'win-arm64') { return $IsWindows -and $hostArch -eq 'Arm64' }
        if ($Rid -eq 'linux-x64') { return $IsLinux -and $hostArch -eq 'X64' }
        if ($Rid -eq 'linux-arm64') { return $IsLinux -and $hostArch -eq 'Arm64' }
        # Apple's strip has different options; a macOS core is packaged as built.
        return $false
    }

    function Copy-XGridCore([string]$Source, [string]$Destination, [string]$Rid) {
        $coreDirectory = Join-Path $Destination 'core/xgrid'
        New-Item -ItemType Directory -Path $coreDirectory -Force | Out-Null
        if ($Rid.StartsWith('win-', [StringComparison]::Ordinal)) {
            foreach ($required in 'XGridCore.exe', 'xgrid-core.json', 'librashader.dll') {
                if (-not (Test-Path (Join-Path $Source $required))) {
                    $hint = if ($required -eq 'librashader.dll') {
                        "; run scripts/fetch-librashader.ps1 -Rid $Rid -Destination $Source"
                    } else { '' }
                    throw "the $Rid core at $Source is missing $required$hint"
                }
            }

            foreach ($file in Get-ChildItem $Source -File) {
                if ($file.Extension -in '.pdb', '.log', '.txt') { continue }
                if ($file.Name -in 'xemu.exe', 'xemu', 'xgrid_core.dll') { continue }
                Copy-Item $file.FullName (Join-Path $coreDirectory $file.Name) -Force
            }
            foreach ($directory in Get-ChildItem $Source -Directory -Filter 'presets') {
                $presetDestination = Join-Path $coreDirectory $directory.Name
                if (Test-Path $presetDestination) { Remove-Item -Recurse -Force $presetDestination }
                Copy-Item $directory.FullName $presetDestination -Recurse -Force
            }

            $stripTargets = @('XGridCore.exe')
        }
        else {
            foreach ($required in 'XGridCore', 'xgrid-core.json', 'LICENSE.txt') {
                if (-not (Test-Path (Join-Path $Source $required))) {
                    throw "the $Rid core at $Source is missing $required"
                }
            }

            Copy-Item (Join-Path $Source 'XGridCore') (Join-Path $coreDirectory 'XGridCore') -Force
            Copy-Item (Join-Path $Source 'xgrid-core.json') (Join-Path $coreDirectory 'xgrid-core.json') -Force
            Copy-Item (Join-Path $Source 'LICENSE.txt') (Join-Path $coreDirectory 'LICENSE.txt') -Force
            # The macOS core loads its slirp dylib from beside the binary.
            foreach ($library in Get-ChildItem $Source -File -Filter '*.dylib') {
                Copy-Item $library.FullName (Join-Path $coreDirectory $library.Name) -Force
            }
            foreach ($library in Get-ChildItem $Source -File -Filter 'librashader.*') {
                Copy-Item $library.FullName (Join-Path $coreDirectory $library.Name) -Force
            }
            foreach ($directory in Get-ChildItem $Source -Directory -Filter 'presets') {
                $presetDestination = Join-Path $coreDirectory $directory.Name
                if (Test-Path $presetDestination) { Remove-Item -Recurse -Force $presetDestination }
                Copy-Item $directory.FullName $presetDestination -Recurse -Force
            }

            $stripTargets = @('XGridCore')
        }

        # The development build carries full debug information; a release
        # archive carries code. 92 MB per binary becomes about 17 MB.
        if (-not (Test-HostCanStrip $Rid)) {
            Write-Warning "the $Rid core is packaged as supplied (not stripped on this host)"
        }
        else {
            $strip = Find-StripTool
            if ($strip) {
                foreach ($name in $stripTargets) {
                    & $strip --strip-all (Join-Path $coreDirectory $name) | Out-Null
                    if ($LASTEXITCODE -ne 0) { throw "strip failed for $name" }
                }
            }
            else {
                Write-Warning 'strip was not found; the archive carries the unstripped core'
            }
        }
        $bytes = (Get-ChildItem $coreDirectory -File | Measure-Object Length -Sum).Sum
        Write-Host ("  core {0} -> core/xgrid/{1} ({2:N1} MB)" -f $coreVersion, $Rid, ($bytes / 1MB))
    }

    function Copy-XGridCore2([string]$Source, [string]$Destination, [string]$Rid, [string]$CoreVersion) {
        $coreDirectory = Join-Path $Destination 'core/xgrid2'
        New-Item -ItemType Directory -Path $coreDirectory -Force | Out-Null
        $exeName = Get-Core2Executable $Rid
        $libraryName = Get-Core2Library $Rid
        foreach ($required in @($exeName, 'xgrid-core.json', 'COPYING', 'LICENSE', $libraryName)) {
            if (-not (Test-Path (Join-Path $Source $required))) {
                throw "the $Rid Core2 build at $Source is missing $required"
            }
        }
        $shadersSource = Join-Path $Source 'shaders'
        if (-not (Test-Path (Join-Path $shadersSource 'stock.slang'))) {
            throw "the $Rid Core2 build at $Source is missing shaders/stock.slang; run scripts/build-native-xbased.ps1"
        }

        foreach ($file in @($exeName, 'xgrid-core.json', 'COPYING', 'LICENSE', $libraryName)) {
            Copy-Item (Join-Path $Source $file) (Join-Path $coreDirectory $file) -Force
        }
        $shadersDestination = Join-Path $coreDirectory 'shaders'
        if (Test-Path $shadersDestination) { Remove-Item -Recurse -Force $shadersDestination }
        Copy-Item $shadersSource $shadersDestination -Recurse -Force

        if (Test-HostCanStrip $Rid) {
            $strip = Find-StripTool
            if ($strip) {
                & $strip --strip-all (Join-Path $coreDirectory $exeName) | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "strip failed for Core2 $exeName" }
            }
        }
        $bytes = (Get-ChildItem $coreDirectory -Recurse -File | Measure-Object Length -Sum).Sum
        Write-Host ("  core2 {0} -> core/xgrid2/{1} ({2:N1} MB)" -f $CoreVersion, $Rid, ($bytes / 1MB))
    }

    function Get-CoreLibraryRecord([string]$Directory) {
        # The manifest must name every DLL the Windows archive carries; the
        # version resource and hash make an old host package visible later.
        $rows = foreach ($file in Get-ChildItem $Directory -File -Filter '*.dll' | Sort-Object Name) {
            $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName)
            $version = if (-not [string]::IsNullOrWhiteSpace($info.FileVersion)) {
                $info.FileVersion.Trim()
            }
            elseif (-not [string]::IsNullOrWhiteSpace($info.ProductVersion)) {
                $info.ProductVersion.Trim()
            }
            else {
                ''
            }
            [pscustomobject]@{
                name = $file.Name
                version = $version
                sha256 = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            }
        }

        return @($rows)
    }

    $coreSources = @{}
    $coreLibraryRecords = @{}
    $core2Sources = @{}
    $core2Versions = @{}
    $core2Builds = @{}
    $core2Version = ''
    $core2Build = ''
    if (-not $SkipCore) {
        $requiredCoreRids = @($Rids | Where-Object {
                $_.StartsWith('win-', [StringComparison]::Ordinal) -or
                $_.StartsWith('linux-', [StringComparison]::Ordinal) -or
                $_.StartsWith('osx-', [StringComparison]::Ordinal)
            })
        $missing = [System.Collections.Generic.List[string]]::new()
        foreach ($rid in $Rids) {
            if ($rid -eq 'osx-arm64' -and $macBundleSource) { continue }
            $candidates = [System.Collections.Generic.List[string]]::new()
            if ($coreRootPath) { $candidates.Add((Join-Path $coreRootPath $rid)) }
            if ((Get-HostRid) -eq $rid) { $candidates.Add($defaultCoreDist) }
            foreach ($candidate in $candidates) {
                if (Test-CoreDirectory $candidate $rid) {
                    $coreSources[$rid] = $candidate
                    break
                }
            }
            if (-not $coreSources.ContainsKey($rid) -and $requiredCoreRids -contains $rid) {
                $missing.Add($rid)
            }
        }
        if ($missing.Count -gt 0) {
            $message = "missing the core for {0} - build it with scripts/build-native-xemu.ps1 (Windows) or " +
                "bash scripts/build-native-xemu.sh (Linux), stage each RID under -CoreRoot, pass " +
                "-MacBundleRoot with a staged osx-arm64 portable bundle, or pass -SkipCore for a development archive"
            throw ($message -f ($missing -join ', '))
        }

        # The secondary xbased core is optional per RID; a release that stages
        # xgrid2/ beside a primary core ships it and records the identity in
        # package-manifest.json's core2 object.
        foreach ($rid in $Rids) {
            $candidates = [System.Collections.Generic.List[string]]::new()
            if ($coreSources.ContainsKey($rid)) {
                $candidates.Add((Join-Path $coreSources[$rid] 'xgrid2'))
            }
            if ($coreRootPath) { $candidates.Add((Join-Path $coreRootPath "$rid/xgrid2")) }
            if ($rid -eq 'osx-arm64' -and $macBundleSource) {
                $candidates.Add((Join-Path $macBundleSource 'core/xgrid2'))
            }
            if ((Get-HostRid) -eq $rid) { $candidates.Add((Join-Path $defaultCoreDist 'xgrid2')) }
            foreach ($candidate in $candidates) {
                if (Test-Core2Directory $candidate $rid) {
                    $core2Sources[$rid] = $candidate
                    break
                }
            }
            if (-not $core2Sources.ContainsKey($rid)) { continue }

            $source = $core2Sources[$rid]
            $exeName = Get-Core2Executable $rid
            $libraryName = Get-Core2Library $rid
            foreach ($required in @($exeName, 'xgrid-core.json', 'COPYING', 'LICENSE', $libraryName, 'shaders/stock.slang')) {
                if (-not (Test-Path (Join-Path $source $required))) {
                    throw "the $rid Core2 build at $source is missing $required"
                }
            }
            try {
                $core2Document = Get-Content (Join-Path $source 'xgrid-core.json') -Raw | ConvertFrom-Json
            }
            catch {
                throw "the $rid Core2 manifest at $source/xgrid-core.json is not valid JSON: $($_.Exception.Message)"
            }
            if ([string]$core2Document.core -ne 'xbased') {
                throw "the $rid Core2 manifest at $source/xgrid-core.json does not name the xbased core (core='$([string]$core2Document.core)')"
            }
            $core2VersionValue = [string]$core2Document.version
            if ([string]::IsNullOrWhiteSpace($core2VersionValue)) {
                throw "the $rid Core2 manifest at $source/xgrid-core.json has no version"
            }
            $core2BuildValue = if ($core2Document.PSObject.Properties.Name -contains 'build') { [string]$core2Document.build } else { '' }
            $core2Versions[$rid] = $core2VersionValue
            $core2Builds[$rid] = $core2BuildValue
        }
        if ($core2Sources.Count -gt 0) {
            $versions = @($core2Versions.Values | Sort-Object -Unique)
            $builds = @($core2Builds.Values | Sort-Object -Unique)
            if ($versions.Count -ne 1) {
                throw "the staged Core2 builds report different versions: $($versions -join ', ')"
            }
            if ($builds.Count -gt 1) {
                throw "the staged Core2 builds report different builds: $($builds -join ', ')"
            }
            $core2Version = $versions[0]
            foreach ($key in $core2Builds.Keys) {
                if ($core2Builds[$key]) { $core2Build = $core2Builds[$key] }
            }
        }
    }
    $bundleCore = $coreSources.Count -gt 0 -or -not [string]::IsNullOrWhiteSpace($macBundleSource)
    $bundleCore2 = $core2Sources.Count -gt 0
    $coreRidList = [System.Collections.Generic.List[string]]::new()
    foreach ($key in $coreSources.Keys) { $coreRidList.Add([string]$key) }
    if ($macBundleSource) { $coreRidList.Add('osx-arm64') }
    $coreRids = @($coreRidList | Sort-Object -Unique)
    $core2Rids = @($core2Sources.Keys | ForEach-Object { [string]$_ } | Sort-Object -Unique)

    $apps = @(
        [pscustomobject]@{ Name = 'cli'; Project = 'src/XGrid.Cli/XGrid.Cli.csproj'; Exe = 'XGrid.Cli' },
        [pscustomobject]@{ Name = 'frontend'; Project = 'src/XGrid.Frontend.Avalonia/XGrid.Frontend.Avalonia.csproj'; Exe = 'XGrid' }
    )

    $archives = [System.Collections.Generic.List[object]]::new()
    foreach ($rid in $Rids) {
        $isWindowsRid = $rid.StartsWith('win-', [StringComparison]::Ordinal)
        $extension = if ($isWindowsRid) { '.zip' } else { '.tar.gz' }
        $sums = [System.Collections.Generic.List[string]]::new()

        # Publish both applications, but ship one bundle for the RID. The CLI
        # executable sits beside the frontend and the core; the frontend publish
        # directory also carries the shared license and notes files. A staged
        # macOS portable bundle replaces the publish+copy path because only
        # macOS can bundle and re-sign the core's Homebrew runtime dylibs.
        $fromMacBundle = $rid -eq 'osx-arm64' -and -not [string]::IsNullOrWhiteSpace($macBundleSource)
        $publishRoots = @{}
        if ($fromMacBundle) {
            $publishDirectory = Join-Path $workPath "bundle/$rid"
            if (Test-Path $publishDirectory) { Remove-Item -Recurse -Force $publishDirectory }
            New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null
            Write-Host ("STAGE {0} from {1}" -f $rid, $macBundleSource)
            Get-ChildItem -LiteralPath $macBundleSource -Force |
                Copy-Item -Destination $publishDirectory -Recurse -Force
            foreach ($required in 'XGrid', 'XGrid.Cli', 'core/xgrid/XGridCore', 'core/xgrid/xgrid-core.json', 'core/xgrid/LICENSE.txt') {
                if (-not (Test-Path (Join-Path $publishDirectory $required))) {
                    throw "the staged osx-arm64 bundle is missing $required"
                }
            }
            $publishRoots['frontend'] = $publishDirectory
        }
        else {
            foreach ($app in $apps) {
                $publishDirectory = Join-Path $workPath "$($app.Name)/$rid"
                if (Test-Path $publishDirectory) { Remove-Item -Recurse -Force $publishDirectory }
                Write-Host ("PUBLISH {0} {1}" -f $app.Name, $rid)
                & dotnet publish $app.Project -c Release -r $rid --self-contained true `
                    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
                    -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version `
                    -o $publishDirectory --nologo
                if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $($app.Name) $rid" }

                foreach ($symbol in Get-ChildItem $publishDirectory -Recurse -File | Where-Object { $_.Extension -in '.pdb', '.xml' }) {
                    Remove-Item -Force $symbol.FullName
                }

                $exeName = if ($isWindowsRid) { "$($app.Exe).exe" } else { $app.Exe }
                if (-not (Test-Path (Join-Path $publishDirectory $exeName))) {
                    throw "publish output has no $exeName for $($app.Name) $rid"
                }
                $publishRoots[$app.Name] = $publishDirectory
            }

            $publishDirectory = $publishRoots['frontend']
            $cliName = if ($isWindowsRid) { 'XGrid.Cli.exe' } else { 'XGrid.Cli' }
            Copy-Item (Join-Path $publishRoots['cli'] $cliName) (Join-Path $publishDirectory $cliName) -Force
        }

        Copy-Item (Join-Path $repo 'LICENSE'), (Join-Path $repo 'COPYING'), (Join-Path $repo 'THIRD_PARTY_NOTICES.md'), (Join-Path $repo 'README.md') -Destination $publishDirectory -Force
        Copy-Item (Join-Path $repo 'licenses') -Destination $publishDirectory -Recurse -Force
        Copy-Item $notesPath (Join-Path $publishDirectory 'RELEASE-NOTES.md') -Force
        Set-Content -Path (Join-Path $publishDirectory 'VERSION') -Value $Version -NoNewline -Encoding utf8NoBOM

        $frontendName = if ($isWindowsRid) { 'XGrid.exe' } else { 'XGrid' }
        $cliName = if ($isWindowsRid) { 'XGrid.Cli.exe' } else { 'XGrid.Cli' }
        $executables = [System.Collections.Generic.List[string]]::new()
        $executables.Add($frontendName)
        $executables.Add($cliName)
        if ($coreSources.ContainsKey($rid)) {
            Copy-XGridCore -Source $coreSources[$rid] -Destination $publishDirectory -Rid $rid
            if ($isWindowsRid) {
                $coreLibraryRecords[$rid] = Get-CoreLibraryRecord (Join-Path $publishDirectory 'core/xgrid')
            }
            elseif ($rid -eq 'osx-arm64' -and $IsMacOS) {
                # A release on the Mac itself can bundle the core after copying
                # it; cross-packaging requires a staged -MacBundleRoot tree.
                Write-Host ("BUNDLE macOS runtime dylibs for {0}" -f $rid)
                & bash (Join-Path $repo 'scripts/bundle-macos-dylibs.sh') `
                    --binary (Join-Path $publishDirectory 'core/xgrid/XGridCore') `
                    --libs-dir (Join-Path $publishDirectory 'core/xgrid/libs') `
                    --search $coreSources[$rid]
                if ($LASTEXITCODE -ne 0) { throw "bundling the macOS runtime dylibs failed for $rid" }
            }
            $executables.Add("core/xgrid/$(Get-CoreExecutable $rid)")
        }
        elseif ($fromMacBundle) {
            $executables.Add("core/xgrid/$(Get-CoreExecutable $rid)")
        }
        if ($core2Sources.ContainsKey($rid)) {
            Copy-XGridCore2 -Source $core2Sources[$rid] -Destination $publishDirectory -Rid $rid -CoreVersion $core2Version
            $executables.Add("core/xgrid2/$(Get-Core2Executable $rid)")
        }
        if ($rid -eq 'osx-arm64' -and -not $fromMacBundle -and -not $IsMacOS -and -not $SkipCore) {
            Write-Warning 'the osx-arm64 archive does not carry bundled Homebrew runtime dylibs; pass -MacBundleRoot with a staged osx-arm64 bundle'
        }

        if ($signRequested -and $isWindowsRid) {
            $signPaths = @(
                (Join-Path $publishDirectory $frontendName),
                (Join-Path $publishDirectory $cliName),
                (Join-Path $publishDirectory 'core/xgrid/XGridCore.exe'),
                (Join-Path $publishDirectory 'core/xgrid2/XGridCore2.exe')
            ) | Where-Object { Test-Path $_ }
            Write-Host ("SIGN {0}" -f $rid)
            Invoke-SignWindows $signPaths
        }

        $file = "XGrid-$rid$extension"
        $archivePath = Join-Path $outputPath $file
        if ($isWindowsRid) { New-DeterministicZip $publishDirectory $archivePath }
        else { New-DeterministicTarGz $publishDirectory $archivePath $executables.ToArray() }

        $hash = (Get-FileHash $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
        $bytes = (Get-Item $archivePath).Length
        $sums.Add("$hash  $file")
        $archives.Add([pscustomobject]@{ file = $file; app = 'bundle'; rid = $rid; bytes = $bytes; sha256 = $hash })
        Write-Host ("  {0}  {1:N1} MB  {2}" -f $file, ($bytes / 1MB), $hash.Substring(0, 16))

        if ($Installer -and $isWindowsRid) {
            $frontendDirectory = Join-Path $workPath "frontend/$rid"
            $innoArch = if ($rid -eq 'win-arm64') { 'arm64' } else { 'x64os' }
            $setupName = "XGrid-Setup-$rid.exe"
            $setupPath = Join-Path $outputPath $setupName
            if (Test-Path $setupPath) { Remove-Item -Force $setupPath }
            Write-Host ("INSTALLER {0} ({1})" -f $rid, $innoArch)
            & $iscc "/DVersion=$Version" "/DRid=$rid" "/DArch=$innoArch" `
                "/DSourceDir=$frontendDirectory" "/DOutputDir=$outputPath" `
                (Join-Path $repo 'installer/xgrid.iss')
            if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for $rid" }
            if (-not (Test-Path $setupPath)) { throw "Inno Setup did not write $setupName" }
            if ($signRequested) {
                Write-Host ("SIGN {0}" -f $setupName)
                Invoke-SignWindows @($setupPath)
            }

            $hash = (Get-FileHash $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
            $bytes = (Get-Item $setupPath).Length
            $sums.Add("$hash  $setupName")
            $archives.Add([pscustomobject]@{ file = $setupName; app = 'installer'; rid = $rid; bytes = $bytes; sha256 = $hash })
            Write-Host ("  {0}  {1:N1} MB  {2}" -f $setupName, ($bytes / 1MB), $hash.Substring(0, 16))
        }

        if ($appImageRootPath -and $rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
            $appImageName = "XGrid-$rid.AppImage"
            $candidates = @(
                (Join-Path $appImageRootPath "$rid/$appImageName"),
                (Join-Path $appImageRootPath $appImageName)
            )
            $appImageSource = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
            if (-not $appImageSource) {
                throw "missing the $rid AppImage at $($candidates -join ' or '); build it with scripts/build-linux-appimage.sh"
            }
            $appImagePath = Join-Path $outputPath $appImageName
            Copy-Item $appImageSource $appImagePath -Force

            $magic = [System.IO.File]::ReadAllBytes($appImagePath)[0..19]
            if (-not ($magic[0] -eq 0x7f -and $magic[1] -eq 0x45 -and $magic[2] -eq 0x4c -and $magic[3] -eq 0x46)) {
                throw "$appImageSource is not an ELF AppImage"
            }
            $machine = [int]$magic[18] -bor ([int]$magic[19] -shl 8)
            $expectedMachine = if ($rid -eq 'linux-x64') { 0x3e } else { 0xb7 }
            if ($machine -ne $expectedMachine) {
                throw "$appImageSource has ELF machine 0x$($machine.ToString('x2')), expected 0x$($expectedMachine.ToString('x2')) for $rid"
            }

            $hash = (Get-FileHash $appImagePath -Algorithm SHA256).Hash.ToLowerInvariant()
            $bytes = (Get-Item $appImagePath).Length
            $sums.Add("$hash  $appImageName")
            $archives.Add([pscustomobject]@{ file = $appImageName; app = 'appimage'; rid = $rid; bytes = $bytes; sha256 = $hash })
            Write-Host ("  {0}  {1:N1} MB  {2}" -f $appImageName, ($bytes / 1MB), $hash.Substring(0, 16))
        }

        if ($macDmgRootPath -and $rid -eq 'osx-arm64') {
            $dmgName = 'XGrid-osx-arm64.dmg'
            $candidates = @(
                (Join-Path $macDmgRootPath "osx-arm64/$dmgName"),
                (Join-Path $macDmgRootPath $dmgName)
            )
            $dmgSource = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
            if (-not $dmgSource) {
                throw "missing the osx-arm64 DMG at $($candidates -join ' or '); build it on the Apple Silicon host"
            }
            $dmgPath = Join-Path $outputPath $dmgName
            Copy-Item $dmgSource $dmgPath -Force

            $stream = [System.IO.File]::OpenRead($dmgPath)
            try {
                if ($stream.Length -lt 512) { throw "$dmgSource is too small to be a DMG" }
                [void]$stream.Seek(-512, [System.IO.SeekOrigin]::End)
                $trailer = [byte[]]::new(4)
                [void]$stream.Read($trailer, 0, 4)
                if ($trailer[0] -ne 0x6b -or $trailer[1] -ne 0x6f -or $trailer[2] -ne 0x6c -or $trailer[3] -ne 0x79) {
                    throw "$dmgSource does not end in a koly DMG trailer"
                }
            }
            finally { $stream.Dispose() }

            $hash = (Get-FileHash $dmgPath -Algorithm SHA256).Hash.ToLowerInvariant()
            $bytes = (Get-Item $dmgPath).Length
            $sums.Add("$hash  $dmgName")
            $archives.Add([pscustomobject]@{ file = $dmgName; app = 'dmg'; rid = $rid; bytes = $bytes; sha256 = $hash })
            Write-Host ("  {0}  {1:N1} MB  {2}" -f $dmgName, ($bytes / 1MB), $hash.Substring(0, 16))
        }

        $sums | Set-Content -Path (Join-Path $outputPath "SHA256SUMS-$rid.txt") -Encoding utf8NoBOM
    }

    $manifest = [ordered]@{
        product = 'XGrid'
        version = $Version
        commit = $commit
        dirty = $dirty
        dotnet = $dotnet
        signed = [bool]$signRequested
        rids = @($Rids)
        core = if ($bundleCore) {
            [ordered]@{
                name = 'xgrid'
                version = $coreVersion
                commit = if (Test-Path (Join-Path $repo 'core/XEMU_COMMIT')) {
                    (Get-Content (Join-Path $repo 'core/XEMU_COMMIT') -TotalCount 1).Trim()
                }
                else { '' }
                path = 'core/xgrid'
                rids = $coreRids
                libraries = @(
                    foreach ($libraryRid in @($coreLibraryRecords.Keys | Sort-Object)) {
                        foreach ($library in @($coreLibraryRecords[$libraryRid])) {
                            [ordered]@{
                                rid = $libraryRid
                                name = $library.name
                                version = $library.version
                                sha256 = $library.sha256
                            }
                        }
                    }
                )
            }
        }
        else { $null }
        core2 = if ($bundleCore2) {
            [ordered]@{
                name = 'xbased'
                version = $core2Version
                build = $core2Build
                path = 'core/xgrid2'
                rids = $core2Rids
            }
        }
        else { $null }
        archives = @($archives)
    }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $outputPath 'package-manifest.json') -Encoding utf8NoBOM

    $combined = @($archives | Sort-Object { $_.file } -CaseSensitive | ForEach-Object { "$($_.sha256)  $($_.file)" })
    $combined | Set-Content -Path (Join-Path $outputPath 'SHA256SUMS.txt') -Encoding utf8NoBOM

    Write-Host ("PACKAGE WROTE {0} archives to {1}" -f $archives.Count, $outputPath)
    if (-not $NoVerify) {
        $verifyArguments = @{
            Dist = $outputPath
            Version = $Version
            Rids = $Rids
            SkipCoreCheck = [bool]$SkipCore
        }
        & (Join-Path $PSScriptRoot 'package-verify.ps1') @verifyArguments
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}
