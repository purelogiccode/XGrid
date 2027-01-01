<#
.SYNOPSIS
Verifies a packaged release tree produced by `scripts/package.ps1`.

.DESCRIPTION
This is the acceptance gate for the release task (R1.1). It checks the two
things a GPL-2.0-or-later binary distribution can get wrong without anyone noticing:

  1. license completeness - every archive carries COPYING, LICENSE and
     THIRD_PARTY_NOTICES.md, the repo's COPYING really is the GPL-2.0 text, and
     every source file that declares itself ported is recorded in the notices;
  2. package integrity - one bundle exists for every RID, contains the frontend,
     the validation CLI, the release metadata and (when built) the emulator under
     core/xgrid/ with its bundled runtime libraries (Windows DLLs and macOS
     Homebrew dylibs under core/xgrid/libs), carries no symbols or firmware/game
     data, and matches its SHA-256 sum and the package manifest. Every Unix
     executable entry is mode 0755 so the extracted bundle can run;
  3. corresponding source - the release commit tracks the secondary core source
     under core/xbased/ and its patch record under core/xbased-patches/, which
     are the source offer for XGridCore2.

It also smoke-runs the Windows CLI from its archive (`--version` must equal the
version in the archive's VERSION file). That leg is skipped on other hosts.

Exit 0 = pass, 1 = one or more failures.

.PARAMETER Dist
Package output directory (default `dist`, relative to the repository root).

.PARAMETER Version
Expected bare semantic version, e.g. `0.1.0`. Read from `package-manifest.json`
when omitted.

.PARAMETER Rids
Runtime identifiers the tree must contain.

.PARAMETER SkipSmoke
Skip the Windows CLI smoke run (for a host without PowerShell on Windows).

.PARAMETER SkipCoreCheck
Accept a development tree without the native core (the matching
`scripts/package.ps1 -SkipCore`). A release tree must not use this.

.EXAMPLE
pwsh -File scripts/package.ps1 -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64
pwsh -File scripts/package-verify.ps1 -Rids win-x64,win-arm64,linux-x64,linux-arm64,osx-arm64
#>
[CmdletBinding()]
param(
    [string]$Dist = 'dist',
    [string]$Version = '',
    [string[]]$Rids = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64'),
    [switch]$SkipSmoke,
    [switch]$SkipCoreCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $failures = [System.Collections.Generic.List[string]]::new()
    function Fail([string]$message) { $script:failures.Add($message) }
    # `pwsh -File` passes "-Rids win-x64,linux-x64" as one literal string.
    $Rids = @($Rids | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

    $distPath = if ([System.IO.Path]::IsPathRooted($Dist)) { $Dist } else { Join-Path $repo $Dist }
    if (-not (Test-Path $distPath)) {
        Write-Host "PACKAGE FAIL: missing package directory $distPath"
        exit 1
    }

    $manifestPath = Join-Path $distPath 'package-manifest.json'
    if (-not (Test-Path $manifestPath)) {
        Fail "missing package-manifest.json in $Dist"
        $manifest = $null
    }
    else {
        $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
        if ([string]::IsNullOrWhiteSpace($Version)) { $Version = [string]$manifest.version }
    }
    if ([string]::IsNullOrWhiteSpace($Version)) { Fail 'no expected version (pass -Version)' }
    if ($manifest) {
        if ([string]$manifest.version -ne $Version) {
            Fail "package-manifest.json version '$([string]$manifest.version)' does not match '$Version'"
        }
        if ($manifest.dirty) {
            Fail 'package-manifest.json records a dirty source tree'
        }
        if ([string]::IsNullOrWhiteSpace([string]$manifest.commit)) {
            Fail 'package-manifest.json does not record the source commit'
        }
        else {
            $head = @(& git -C $repo rev-parse HEAD 2>$null)
            if ($LASTEXITCODE -ne 0 -or $head.Count -eq 0) {
                Fail 'could not read the current Git commit'
            }
            elseif ([string]$manifest.commit -ne $head[0].Trim()) {
                Fail "package-manifest.json commit '$([string]$manifest.commit)' does not match HEAD '$($head[0].Trim())'"
            }
        }
        $status = @(& git -C $repo status --porcelain 2>$null)
        if ($LASTEXITCODE -ne 0) {
            Fail 'could not read the working-tree status'
        }
        elseif ($status.Count -gt 0) {
            Fail 'working tree is dirty; package and verify a clean commit'
        }
    }

    $expectedCore = if (Test-Path (Join-Path $repo 'core/XEMU_VERSION')) {
        (Get-Content (Join-Path $repo 'core/XEMU_VERSION') -TotalCount 1).Trim()
    }
    else { '' }
    $coreRids = @()
    if ($manifest -and $manifest.core) {
        if ($expectedCore -and [string]$manifest.core.version -ne $expectedCore) {
            Fail "package-manifest.json records core version '$($manifest.core.version)', expected '$expectedCore'"
        }
        if ($manifest.core.rids) {
            $coreRids = @($manifest.core.rids | ForEach-Object { [string]$_ })
        }
        foreach ($rid in $coreRids) {
            if ($Rids -notcontains $rid) {
                Fail "package-manifest.json claims a core for $rid, which is not in the requested RIDs"
            }
        }
    }
    if (-not $SkipCoreCheck) {
        foreach ($rid in $Rids) {
            if (($rid.StartsWith('win-', [StringComparison]::Ordinal) -or
                    $rid.StartsWith('linux-', [StringComparison]::Ordinal) -or
                    $rid.StartsWith('osx-', [StringComparison]::Ordinal)) -and $coreRids -notcontains $rid) {
                Fail "package-manifest.json does not describe a core for $rid (pass -SkipCoreCheck for a development tree)"
            }
        }
    }
    $core2Rids = @()
    $core2Version = ''
    $core2Build = ''
    if ($manifest -and $manifest.PSObject.Properties.Name -contains 'core2' -and $manifest.core2) {
        $core2Info = $manifest.core2
        if ([string]$core2Info.name -ne 'xbased') {
            Fail "package-manifest.json records core2 name '$([string]$core2Info.name)', expected 'xbased'"
        }
        if ($core2Info.PSObject.Properties.Name -contains 'version') {
            $core2Version = [string]$core2Info.version
        }
        if ($core2Info.PSObject.Properties.Name -contains 'build') {
            $core2Build = [string]$core2Info.build
        }
        if ([string]::IsNullOrWhiteSpace($core2Version)) {
            Fail 'package-manifest.json core2 entry has no version'
        }
        if ($core2Info.PSObject.Properties.Name -contains 'rids') {
            $core2Rids = @($core2Info.rids | ForEach-Object { [string]$_ })
        }
        if ($core2Rids.Count -eq 0) {
            Fail 'package-manifest.json core2 entry has no rids'
        }
        foreach ($rid in $core2Rids) {
            if ($Rids -notcontains $rid) {
                Fail "package-manifest.json claims Core2 for $rid, which is not in the requested RIDs"
            }
            if ($coreRids -notcontains $rid) {
                Fail "package-manifest.json claims Core2 for $rid without a primary core for that RID"
            }
        }
    }

    # --- license inputs -------------------------------------------------------
    Write-Host 'LICENSE INPUTS'
    $copyingPath = Join-Path $repo 'COPYING'
    if (-not (Test-Path $copyingPath)) {
        Fail 'COPYING is missing from the repository'
    }
    else {
        $copying = Get-Content $copyingPath -Raw
        if ($copying -notmatch 'GNU GENERAL PUBLIC LICENSE') { Fail 'COPYING is not the GNU GPL text' }
        if ($copying -notmatch 'Version 2, June 1991') { Fail 'COPYING is not GPL version 2' }
        if ($copying -notmatch 'TERMS AND CONDITIONS') { Fail 'COPYING has no license terms' }
        if ($copying.Length -lt 15000) { Fail "COPYING is only $($copying.Length) bytes; the GPL-2.0 text is ~18 KB" }
        Write-Host ("  copying      GPL-2.0 text, {0} bytes" -f $copying.Length)
    }

    $licensePath = Join-Path $repo 'LICENSE'
    if (-not (Test-Path $licensePath)) { Fail 'LICENSE is missing from the repository' }
    elseif ((Get-Content $licensePath -Raw) -notmatch 'GNU General Public License') {
        Fail 'LICENSE does not name the GNU General Public License'
    }
    else { Write-Host '  license      project GPL-2.0-or-later notice' }

    $noticesPath = Join-Path $repo 'THIRD_PARTY_NOTICES.md'
    if (-not (Test-Path $noticesPath)) { Fail 'THIRD_PARTY_NOTICES.md is missing from the repository' }
    $notices = if (Test-Path $noticesPath) { Get-Content $noticesPath -Raw } else { '' }
    if ($notices -match '(?i)d3dcompiler') {
        Fail 'THIRD_PARTY_NOTICES.md still references d3dcompiler after the Direct3D 11 removal'
    }

    # Every file whose header declares a port ("// Ported from" or
    # "// Derived from") must carry an SPDX line and be recorded in the notices
    # by repository path.
    $portedCount = 0
    foreach ($file in Get-ChildItem (Join-Path $repo 'src') -Recurse -Filter '*.cs' -File) {
        $header = Get-Content $file.FullName -TotalCount 8
        if (-not ($header -match '^// (Ported|Derived) from')) { continue }
        $portedCount++
        $relative = [System.IO.Path]::GetRelativePath($repo, $file.FullName).Replace('\', '/')
        if (-not ($header -match 'SPDX-License-Identifier')) {
            Fail "$relative is ported but has no SPDX-License-Identifier line"
        }
        if ($notices -notmatch [regex]::Escape($relative)) {
            Fail "$relative is ported but is not recorded in THIRD_PARTY_NOTICES.md"
        }
    }
    if ($portedCount -eq 0) { Fail 'no ported source file was found; the notices check is meaningless' }
    Write-Host ("  notices      {0} ported files recorded" -f $portedCount)

    # --- corresponding source for the secondary core --------------------------
    # The release tag is the GPL source offer for XGridCore2 as well as the
    # primary core. Require the verified commit to track the xbased source tree,
    # its license notices and the patch record that accompanies it.
    foreach ($relative in @(
        'core/xbased/XGRID-PROVENANCE.md',
        'core/xbased/COPYING',
        'core/xbased/LICENSE'
    )) {
        if (-not (Test-Path (Join-Path $repo $relative))) {
            Fail "secondary core source is missing $relative"
            continue
        }
        $tracked = @(& git -C $repo ls-files -- $relative 2>$null)
        if ($LASTEXITCODE -ne 0 -or $tracked.Count -eq 0) {
            Fail "secondary core source $relative is not tracked in the release commit"
        }
    }
    $trackedCore2Source = @(& git -C $repo ls-files -- 'core/xbased/native' 'core/xbased/hw' 'core/xbased/shaders' 'core/xbased/tools' 2>$null)
    if ($LASTEXITCODE -ne 0 -or $trackedCore2Source.Count -eq 0) {
        Fail 'the release commit does not track the secondary core source under core/xbased'
    }
    $trackedCore2Patches = @(& git -C $repo ls-files -- 'core/xbased-patches' 2>$null)
    if ($LASTEXITCODE -ne 0 -or $trackedCore2Patches.Count -eq 0) {
        Fail 'the release commit does not track the Core2 patch records under core/xbased-patches'
    }
    Write-Host ("  core2 source {0} tracked files, {1} patch records" -f $trackedCore2Source.Count, $trackedCore2Patches.Count)

    # --- dependency license texts ---------------------------------------------
    $licenseDir = Join-Path $repo 'licenses'
    if (-not (Test-Path $licenseDir)) { Fail 'licenses/ is missing from the repository' }
    $licenseTexts = @(Get-ChildItem $licenseDir -File | Sort-Object Name | ForEach-Object { $_.Name })
    if ($licenseTexts.Count -lt 10) { Fail "licenses/ only has $($licenseTexts.Count) files" }
    foreach ($text in $licenseTexts) {
        if ((Get-Item (Join-Path $licenseDir $text)).Length -lt 500) {
            Fail "licenses/$text is too small to be a license text"
        }
    }
    Write-Host ("  license texts {0} files" -f $licenseTexts.Count)

    # --- archives -------------------------------------------------------------
    Write-Host 'PACKAGE CONTENTS'
    $required = @('COPYING', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'README.md', 'RELEASE-NOTES.md', 'VERSION')
    $forbiddenExtension = @(
        '.pdb', '.xml', '.iso', '.xiso', '.cso', '.img', '.qcow2', '.qcow2c',
        '.xbe', '.bin', '.chd', '.cci', '.zar', '.cue', '.nrg', '.mdf', '.mds',
        '.ccd', '.eeprom'
    )
    $archiveRows = [System.Collections.Generic.List[object]]::new()

    # Returns the entry names, the text of small entries and the first four
    # bytes of every entry (enough to prove an executable matches its RID).
    function Read-Archive([string]$Path) {
        $names = [System.Collections.Generic.Dictionary[string, long]]::new([StringComparer]::Ordinal)
        $text = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
        $head = [System.Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
        $modes = [System.Collections.Generic.Dictionary[string, System.IO.UnixFileMode]]::new([StringComparer]::Ordinal)

        # A small entry is read whole (prefix + text); a large entry keeps only
        # its first bytes, enough for the PE/ELF machine header.
        function Add-Entry([string]$Name, [long]$Length, [System.IO.Stream]$Stream) {
            if ($Length -lt 1048576) {
                $buffer = [System.IO.MemoryStream]::new()
                try {
                    $Stream.CopyTo($buffer)
                    $bytes = $buffer.ToArray()
                    $text[$Name] = [System.Text.Encoding]::UTF8.GetString($bytes)
                    $take = [Math]::Min(1024, $bytes.Length)
                    $head[$Name] = if ($take -gt 0) { $bytes[0..($take - 1)] } else { [byte[]]@() }
                }
                finally { $buffer.Dispose() }
            }
            else {
                $prefix = [byte[]]::new(1024)
                $read = $Stream.Read($prefix, 0, $prefix.Length)
                $head[$Name] = if ($read -gt 0) { $prefix[0..($read - 1)] } else { [byte[]]@() }
            }
            $names[$Name] = $Length
        }

        if ($Path.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase)) {
            $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
            try {
                foreach ($entry in $zip.Entries) {
                    if ($entry.Name.Length -eq 0) { continue }
                    $stream = $entry.Open()
                    try { Add-Entry $entry.FullName $entry.Length $stream } finally { $stream.Dispose() }
                }
            }
            finally { $zip.Dispose() }
        }
        else {
            $stream = [System.IO.File]::OpenRead($Path)
            try {
                $gzip = [System.IO.Compression.GZipStream]::new($stream, [System.IO.Compression.CompressionMode]::Decompress)
                try {
                    $reader = [System.Formats.Tar.TarReader]::new($gzip)
                    try {
                        while ($null -ne ($entry = $reader.GetNextEntry())) {
                            if ($entry.EntryType -ne [System.Formats.Tar.TarEntryType]::RegularFile -and
                                $entry.EntryType -ne [System.Formats.Tar.TarEntryType]::V7RegularFile) { continue }
                            if (-not $entry.DataStream) { continue }
                            $name = $entry.Name.Replace('\', '/')
                            Add-Entry $name ([long]$entry.Length) $entry.DataStream
                            $modes[$name] = $entry.Mode
                        }
                    }
                    finally { $reader.Dispose() }
                }
                finally { $gzip.Dispose() }
            }
            finally { $stream.Dispose() }
        }
        return [pscustomobject]@{ Names = $names; Text = $text; Head = $head; Modes = $modes }
    }

    function Test-ExecutableMode([System.IO.UnixFileMode]$Mode) {
        return (($Mode -band [System.IO.UnixFileMode]::UserExecute) -ne 0) -or
               (($Mode -band [System.IO.UnixFileMode]::GroupExecute) -ne 0) -or
               (($Mode -band [System.IO.UnixFileMode]::OtherExecute) -ne 0)
    }

    # The archive's first 1 KB is enough for the executable header. The machine
    # check catches an x64 core that was accidentally staged for an ARM64 RID.
    function Test-PeMachine([byte[]]$Head, [int]$Expected) {
        if ($null -eq $Head -or $Head.Length -lt 0x40) { return $false }
        $pe = [BitConverter]::ToInt32($Head, 0x3c)
        if ($pe -lt 0 -or ($pe + 6) -gt $Head.Length) { return $false }
        if ($Head[$pe] -ne 0x50 -or $Head[$pe + 1] -ne 0x45 -or
            $Head[$pe + 2] -ne 0 -or $Head[$pe + 3] -ne 0) { return $false }
        return ([BitConverter]::ToUInt16($Head, $pe + 4) -eq $Expected)
    }

    function Get-ElfMachine([byte[]]$Head) {
        if ($null -eq $Head -or $Head.Length -lt 20 -or
            $Head[0] -ne 0x7f -or $Head[1] -ne 0x45 -or
            $Head[2] -ne 0x4c -or $Head[3] -ne 0x46) { return -1 }
        return [int]$Head[18] -bor ([int]$Head[19] -shl 8)
    }

    function Get-MachOMachine([byte[]]$Head) {
        if ($null -eq $Head -or $Head.Length -lt 8) { return -1 }
        if ($Head[0] -eq 0xcf -and $Head[1] -eq 0xfa -and $Head[2] -eq 0xed -and $Head[3] -eq 0xfe) {
            return [int][BitConverter]::ToUInt32($Head, 4)
        }
        if ($Head[0] -eq 0xfe -and $Head[1] -eq 0xed -and $Head[2] -eq 0xfa -and $Head[3] -eq 0xcf) {
            return ([int]$Head[4] -shl 24) -bor ([int]$Head[5] -shl 16) -bor ([int]$Head[6] -shl 8) -bor [int]$Head[7]
        }
        return -1
    }

    function Get-ExpectedPeMachine([string]$Rid) {
        if ($Rid -eq 'win-arm64') { return 0xaa64 }
        return 0x8664
    }

    function Get-ExpectedElfMachine([string]$Rid) {
        if ($Rid -eq 'linux-arm64') { return 0xb7 }
        return 0x3e
    }

    foreach ($rid in $Rids) {
        $isWindowsRid = $rid.StartsWith('win-', [StringComparison]::Ordinal)
        $extension = if ($isWindowsRid) { '.zip' } else { '.tar.gz' }
        $sumsPath = Join-Path $distPath "SHA256SUMS-$rid.txt"
        $sums = @{}
        if (-not (Test-Path $sumsPath)) {
            Fail "missing SHA256SUMS-$rid.txt"
        }
        else {
            foreach ($line in Get-Content $sumsPath) {
                if ($line -notmatch '^([0-9a-fA-F]{64})\s+\*?(.+)$') { Fail "SHA256SUMS-$rid.txt has an unparsable line: $line"; continue }
                $sums[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant()
            }
        }

        $file = "XGrid-$rid$extension"
        $path = Join-Path $distPath $file
        if (-not (Test-Path $path)) { Fail "missing archive $file"; continue }

        $actual = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if (-not $sums.ContainsKey($file)) { Fail "SHA256SUMS-$rid.txt does not list $file" }
        elseif ($sums[$file] -ne $actual) { Fail "$file hash $actual does not match the recorded $($sums[$file])" }
        if ($manifest) {
            $row = @($manifest.archives | Where-Object { $_.file -eq $file })
            if ($row.Count -ne 1) { Fail "package-manifest.json does not describe $file" }
            elseif ($row[0].sha256 -ne $actual) { Fail "package-manifest.json hash for $file is stale" }
        }

        $archive = Read-Archive $path
        if ($archive.Names.Count -eq 0) { Fail "$file is empty" }
        foreach ($entry in $required) {
            if (-not $archive.Names.ContainsKey($entry)) { Fail "$file is missing $entry" }
        }
        foreach ($text in $licenseTexts) {
            if (-not $archive.Names.ContainsKey("licenses/$text")) {
                Fail "$file is missing licenses/$text"
            }
        }

        $frontendName = if ($isWindowsRid) { 'XGrid.exe' } else { 'XGrid' }
        $cliName = if ($isWindowsRid) { 'XGrid.Cli.exe' } else { 'XGrid.Cli' }
        foreach ($exeName in @($frontendName, $cliName)) {
            if (-not $archive.Names.ContainsKey($exeName)) { Fail "$file is missing $exeName" }
            elseif ($archive.Head.ContainsKey($exeName)) {
                # The binary must actually be built for the archive's platform,
                # not just named for it.
                $magic = -join ($archive.Head[$exeName][0..3] | ForEach-Object { $_.ToString('x2') })
                $matchesPlatform = if ($isWindowsRid) { $magic.StartsWith('4d5a', [StringComparison]::Ordinal) }
                    elseif ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) { $magic -eq '7f454c46' }
                    else { @('cffaedfe', 'cafebabe', 'cefaedfe', 'feedfacf') -contains $magic }
                if (-not $matchesPlatform) { Fail "$file $exeName has magic $magic, not a $rid executable" }
                elseif ($isWindowsRid) {
                    $expectedPe = Get-ExpectedPeMachine $rid
                    if (-not (Test-PeMachine $archive.Head[$exeName] $expectedPe)) {
                        Fail "$file $exeName is not a $rid PE executable"
                    }
                }
                elseif ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
                    $actualMachine = Get-ElfMachine $archive.Head[$exeName]
                    $expectedElf = Get-ExpectedElfMachine $rid
                    if ($actualMachine -ne $expectedElf) {
                        Fail "$file $exeName has ELF machine 0x$($actualMachine.ToString('x2')), expected 0x$($expectedElf.ToString('x2'))"
                    }
                }
                elseif ($rid -eq 'osx-arm64') {
                    if ((Get-MachOMachine $archive.Head[$exeName]) -ne 0x0100000c) {
                        Fail "$file $exeName is not an arm64 Mach-O executable"
                    }
                }
            }
            if (-not $isWindowsRid -and $archive.Names.ContainsKey($exeName)) {
                # A Unix archive that loses the execute bit cannot start.
                if (-not $archive.Modes.ContainsKey($exeName)) {
                    Fail "$file does not record a mode for $exeName"
                }
                elseif (-not (Test-ExecutableMode ($archive.Modes[$exeName]))) {
                    Fail "$file $exeName has mode $($archive.Modes[$exeName]), not executable"
                }
            }
        }

        if ($archive.Names.ContainsKey('VERSION') -and $Version) {
            $declared = $archive.Text['VERSION'].Trim()
            if ($declared -ne $Version) { Fail "$file VERSION is '$declared', expected '$Version'" }
        }
        foreach ($name in $archive.Names.Keys) {
            if ($name -match '(^|/)References2(/|$)' -or $name -match 'dsp-oracle') {
                Fail "$file ships a development-only path: $name"
            }
            if ($name -match '(?i)(^|/)d3dcompiler' -or $name -match '(?i)(^|/)d3d11\.dll$') {
                Fail "$file ships a removed Direct3D 11 dependency: $name"
            }
            foreach ($ext in $forbiddenExtension) {
                if ($name.EndsWith($ext, [StringComparison]::OrdinalIgnoreCase)) {
                    Fail "$file ships a forbidden file: $name"
                }
            }
        }

        $coreEntries = @($archive.Names.Keys | Where-Object { $_ -like 'core/xgrid/*' })
        $hasCore = $coreRids -contains $rid
        if (-not $hasCore -and $coreEntries.Count -gt 0) {
            Fail "$file carries core files but package-manifest.json does not list $rid"
        }
        elseif ($hasCore) {
            # The bundle carries the emulator itself; a frontend without it can
            # present nothing.
            $corePresets = @($archive.Names.Keys | Where-Object {
                $_ -like 'core/xgrid/presets/*' -and $_.EndsWith('.slangp', [StringComparison]::OrdinalIgnoreCase)
            })
            if ($corePresets.Count -lt 8) {
                Fail "$file ships $($corePresets.Count) shader presets under core/xgrid/presets; the core bundle needs the built-in presets"
            }
            foreach ($entry in @(
                'core/xgrid/presets/crt/crt-guest-advanced.slangp',
                'core/xgrid/presets/crt/crt-lottes.slangp',
                'core/xgrid/presets/crt/crt-geom.slangp',
                'core/xgrid/presets/subframe-bfi/crt-beam-simulator.slangp',
                'core/xgrid/presets/signal/ntsc-composite.slangp',
                'core/xgrid/presets/signal/ntsc-svideo.slangp',
                'core/xgrid/presets/signal/ntsc-rf.slangp',
                'core/xgrid/presets/signal/pal-composite.slangp',
                'core/xgrid/presets/signal/shaders/ntsc-simple.slang'
            )) {
                if (-not $archive.Names.ContainsKey($entry)) { Fail "$file is missing $entry" }
            }
            if ($rid.StartsWith('win-', [StringComparison]::Ordinal)) {
                foreach ($entry in 'core/xgrid/XGridCore.exe', 'core/xgrid/xgrid-core.json', 'core/xgrid/librashader.dll') {
                    if (-not $archive.Names.ContainsKey($entry)) { Fail "$file is missing $entry" }
                }
                $coreLibraries = @($archive.Names.Keys | Where-Object { $_ -like 'core/xgrid/*.dll' })
                if ($coreLibraries.Count -lt 5) {
                    Fail "$file ships $($coreLibraries.Count) files under core/xgrid; the core needs its runtime DLLs"
                }
                $recordedLibraries = @()
                if ($manifest -and $manifest.core -and
                    $manifest.core.PSObject.Properties.Name -contains 'libraries') {
                    $recordedLibraries = @($manifest.core.libraries | Where-Object { $_.rid -eq $rid })
                }
                if ($recordedLibraries.Count -eq 0) {
                    Fail "$file ships core libraries but package-manifest.json has no core.libraries rows for $rid"
                }
                else {
                    $actualNames = @($coreLibraries | ForEach-Object { ($_ -split '/')[-1] } | Sort-Object)
                    $recordedNames = @($recordedLibraries | ForEach-Object { [string]$_.name } | Sort-Object)
                    foreach ($name in $actualNames) {
                        if ($recordedNames -notcontains $name) {
                            Fail "$file ships core/xgrid/$name but package-manifest.json does not record it"
                        }
                    }
                    foreach ($name in $recordedNames) {
                        if ($actualNames -notcontains $name) {
                            Fail "package-manifest.json records core/xgrid/$name but $file does not ship it"
                        }
                    }
                }
                foreach ($entry in 'core/xgrid/XGridCore.exe') {
                    if ($archive.Head.ContainsKey($entry)) {
                        $magic = -join ($archive.Head[$entry][0..3] | ForEach-Object { $_.ToString('x2') })
                        if (-not $magic.StartsWith('4d5a', [StringComparison]::Ordinal)) {
                            Fail "$file $entry is not a Windows binary"
                        }
                        else {
                            $expectedPe = Get-ExpectedPeMachine $rid
                            if (-not (Test-PeMachine $archive.Head[$entry] $expectedPe)) {
                                Fail "$file $entry is not a $rid PE binary"
                            }
                        }
                    }
                }
            }
            else {
                foreach ($entry in 'core/xgrid/XGridCore', 'core/xgrid/xgrid-core.json', 'core/xgrid/LICENSE.txt') {
                    if (-not $archive.Names.ContainsKey($entry)) { Fail "$file is missing $entry" }
                }
                if ($rid -eq 'osx-arm64') {
                    $macLibraries = @($archive.Names.Keys | Where-Object { $_ -like 'core/xgrid/libs/*.dylib' })
                    if ($macLibraries.Count -lt 5) {
                        Fail "$file ships $($macLibraries.Count) files under core/xgrid/libs; the macOS core needs its bundled Homebrew runtime dylibs"
                    }
                }
                $coreName = 'core/xgrid/XGridCore'
                if ($archive.Head.ContainsKey($coreName)) {
                    $magic = -join ($archive.Head[$coreName][0..3] | ForEach-Object { $_.ToString('x2') })
                    $matchesPlatform = if ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
                        $magic -eq '7f454c46'
                    }
                    else {
                        @('cffaedfe', 'cafebabe', 'cefaedfe', 'feedfacf') -contains $magic
                    }
                    if (-not $matchesPlatform) {
                        Fail "$file $coreName has magic $magic, not a $rid executable"
                    }
                    elseif ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
                        $actualMachine = Get-ElfMachine $archive.Head[$coreName]
                        $expectedElf = Get-ExpectedElfMachine $rid
                        if ($actualMachine -ne $expectedElf) {
                            Fail "$file $coreName has ELF machine 0x$($actualMachine.ToString('x2')), expected 0x$($expectedElf.ToString('x2'))"
                        }
                    }
                    elseif ($rid -eq 'osx-arm64') {
                        if ((Get-MachOMachine $archive.Head[$coreName]) -ne 0x0100000c) {
                            Fail "$file $coreName is not an arm64 Mach-O executable"
                        }
                    }
                }
                if (-not $archive.Modes.ContainsKey($coreName)) {
                    Fail "$file does not record a mode for $coreName"
                }
                elseif (-not (Test-ExecutableMode ($archive.Modes[$coreName]))) {
                    Fail "$file $coreName has mode $($archive.Modes[$coreName]), not executable"
                }
            }
        }

        $core2Entries = @($archive.Names.Keys | Where-Object { $_ -like 'core/xgrid2/*' })
        $hasCore2 = $core2Rids -contains $rid
        if (-not $hasCore2 -and $core2Entries.Count -gt 0) {
            Fail "$file carries Core2 files but package-manifest.json does not list $rid"
        }
        elseif ($hasCore2) {
            $core2ExeName = if ($isWindowsRid) { 'XGridCore2.exe' } else { 'XGridCore2' }
            $core2LibraryName = if ($isWindowsRid) {
                'librashader.dll'
            }
            elseif ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
                'librashader.so'
            }
            else {
                'librashader.dylib'
            }
            $core2Exe = "core/xgrid2/$core2ExeName"
            foreach ($entry in @(
                $core2Exe,
                'core/xgrid2/xgrid-core.json',
                'core/xgrid2/COPYING',
                'core/xgrid2/LICENSE',
                "core/xgrid2/$core2LibraryName",
                'core/xgrid2/shaders/stock.slang'
            )) {
                if (-not $archive.Names.ContainsKey($entry)) { Fail "$file is missing $entry" }
            }
            $core2Presets = @($archive.Names.Keys | Where-Object {
                $_ -like 'core/xgrid2/shaders/*' -and $_.EndsWith('.slangp', [StringComparison]::OrdinalIgnoreCase)
            })
            if ($core2Presets.Count -lt 8) {
                Fail "$file ships $($core2Presets.Count) Core2 shader presets under core/xgrid2/shaders; the Core2 bundle needs its built-in presets"
            }
            foreach ($entry in @(
                'core/xgrid2/shaders/crt/crt-guest-advanced.slangp',
                'core/xgrid2/shaders/crt/crt-lottes.slangp',
                'core/xgrid2/shaders/crt/crt-geom.slangp',
                'core/xgrid2/shaders/subframe-bfi/crt-beam-simulator.slangp',
                'core/xgrid2/shaders/ntsc/decoupled-guest-advanced-ntsc 0-Svideo.slangp',
                'core/xgrid2/shaders/ntsc/decoupled-guest-advanced-ntsc 2-RF.slangp',
                'core/xgrid2/shaders/ntsc/shaders/decoupled-guest/decoupled-guest-advanced-ntsc 1-Composite.slangp',
                'core/xgrid2/shaders/pal/shaders/decoupled-guest/decoupled-guest-advanced-pal 2-Composite.slangp'
            )) {
                if (-not $archive.Names.ContainsKey($entry)) { Fail "$file is missing $entry" }
            }
            if ($archive.Text.ContainsKey('core/xgrid2/xgrid-core.json')) {
                try {
                    $core2Manifest = $archive.Text['core/xgrid2/xgrid-core.json'] | ConvertFrom-Json
                    if ([string]$core2Manifest.core -ne 'xbased') {
                        Fail "$file core/xgrid2/xgrid-core.json names core '$([string]$core2Manifest.core)', expected 'xbased'"
                    }
                    $archiveCore2Version = if ($core2Manifest.PSObject.Properties.Name -contains 'version') {
                        [string]$core2Manifest.version
                    }
                    else { '' }
                    if ($archiveCore2Version -ne $core2Version) {
                        Fail "$file core/xgrid2/xgrid-core.json version '$archiveCore2Version' does not match package-manifest.json '$core2Version'"
                    }
                    if ($core2Build) {
                        $archiveCore2Build = if ($core2Manifest.PSObject.Properties.Name -contains 'build') {
                            [string]$core2Manifest.build
                        }
                        else { '' }
                        if ($archiveCore2Build -ne $core2Build) {
                            Fail "$file core/xgrid2/xgrid-core.json build '$archiveCore2Build' does not match package-manifest.json '$core2Build'"
                        }
                    }
                }
                catch {
                    Fail "$file core/xgrid2/xgrid-core.json is not valid JSON: $($_.Exception.Message)"
                }
            }
            if ($archive.Head.ContainsKey($core2Exe)) {
                $head = $archive.Head[$core2Exe]
                $magic = if ($head.Length -ge 4) {
                    -join ($head[0..3] | ForEach-Object { $_.ToString('x2') })
                }
                else { '' }
                $matchesPlatform = if ($isWindowsRid) { $magic.StartsWith('4d5a', [StringComparison]::Ordinal) }
                    elseif ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) { $magic -eq '7f454c46' }
                    else { @('cffaedfe', 'cafebabe', 'cefaedfe', 'feedfacf') -contains $magic }
                if (-not $matchesPlatform) {
                    Fail "$file $core2Exe has magic $magic, not a $rid executable"
                }
                elseif ($isWindowsRid) {
                    if (-not (Test-PeMachine $head (Get-ExpectedPeMachine $rid))) {
                        Fail "$file $core2Exe is not a $rid PE executable"
                    }
                }
                elseif ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
                    $actualMachine = Get-ElfMachine $head
                    $expectedElf = Get-ExpectedElfMachine $rid
                    if ($actualMachine -ne $expectedElf) {
                        Fail "$file $core2Exe has ELF machine 0x$($actualMachine.ToString('x2')), expected 0x$($expectedElf.ToString('x2'))"
                    }
                }
                elseif ($rid -eq 'osx-arm64') {
                    if ((Get-MachOMachine $head) -ne 0x0100000c) {
                        Fail "$file $core2Exe is not an arm64 Mach-O executable"
                    }
                }
            }
            if (-not $isWindowsRid -and $archive.Names.ContainsKey($core2Exe)) {
                if (-not $archive.Modes.ContainsKey($core2Exe)) {
                    Fail "$file does not record a mode for $core2Exe"
                }
                elseif (-not (Test-ExecutableMode ($archive.Modes[$core2Exe]))) {
                    Fail "$file $core2Exe has mode $($archive.Modes[$core2Exe]), not executable"
                }
            }
        }

        $bytes = (Get-Item $path).Length
        $archiveRows.Add([pscustomobject]@{ File = $file; Bytes = $bytes; Sha256 = $actual; Entries = $archive.Names.Count })
        Write-Host ("  {0,-30} {1,8:N1} MB  {2} entries  {3}" -f $file, ($bytes / 1MB), $archive.Names.Count, $actual.Substring(0, 16))

        if ($rid -eq 'win-x64' -and -not $SkipSmoke -and $IsWindows) {
            $temp = Join-Path ([System.IO.Path]::GetTempPath()) ("xgrid-smoke-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $temp | Out-Null
            try {
                $zip = [System.IO.Compression.ZipFile]::OpenRead($path)
                try {
                    $entry = $zip.GetEntry($cliName)
                    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $temp $cliName), $true)
                }
                finally { $zip.Dispose() }
                $reported = (& (Join-Path $temp $cliName) --version | Out-String).Trim()
                if ($reported -ne "XGrid $Version") { Fail "packaged CLI reports '$reported', expected 'XGrid $Version'" }
                else { Write-Host "  smoke        $reported" }
            }
            finally { Remove-Item -Recurse -Force $temp }
        }
    }

    # --- AppImage -------------------------------------------------------------
    $appImageRows = @()
    if ($manifest -and $manifest.PSObject.Properties.Name -contains 'archives') {
        $appImageRows = @($manifest.archives | Where-Object { $_.app -eq 'appimage' })
    }
    foreach ($row in $appImageRows) {
        $rid = [string]$row.rid
        $file = [string]$row.file
        if ($Rids -notcontains $rid) { Fail "package-manifest.json names an AppImage for $rid, which is not in the requested RIDs"; continue }
        if (-not $rid.StartsWith('linux-', [StringComparison]::Ordinal)) { Fail "AppImage row $file is not a Linux RID"; continue }
        $path = Join-Path $distPath $file
        if (-not (Test-Path $path)) { Fail "missing AppImage $file"; continue }
        $actual = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ([string]$row.sha256 -ne $actual) { Fail "package-manifest.json hash for $file is stale" }
        $sumsPath = Join-Path $distPath "SHA256SUMS-$rid.txt"
        if (-not (Test-Path $sumsPath)) { Fail "missing SHA256SUMS-$rid.txt for $file" }
        else {
            $sums = @{}
            foreach ($line in Get-Content $sumsPath) {
                if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $sums[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant() }
            }
            if (-not $sums.ContainsKey($file)) { Fail "SHA256SUMS-$rid.txt does not list $file" }
            elseif ($sums[$file] -ne $actual) { Fail "$file hash does not match SHA256SUMS-$rid.txt" }
        }
        $stream = [System.IO.File]::OpenRead($path)
        try {
            $head = [byte[]]::new(20)
            $read = $stream.Read($head, 0, $head.Length)
            if ($read -lt 20 -or $head[0] -ne 0x7f -or $head[1] -ne 0x45 -or $head[2] -ne 0x4c -or $head[3] -ne 0x46) {
                Fail "$file is not an ELF AppImage"
            }
            else {
                $machine = [int]$head[18] -bor ([int]$head[19] -shl 8)
                $expectedMachine = if ($rid -eq 'linux-x64') { 0x3e } else { 0xb7 }
                if ($machine -ne $expectedMachine) {
                    Fail "$file has ELF machine 0x$($machine.ToString('x2')), expected 0x$($expectedMachine.ToString('x2')) for $rid"
                }
            }
        }
        finally { $stream.Dispose() }
        $bytes = (Get-Item $path).Length
        Write-Host ("  {0,-38} {1,8:N1} MB  {2}" -f $file, ($bytes / 1MB), $actual.Substring(0, 16))
        $archiveRows.Add([pscustomobject]@{ File = $file; Bytes = $bytes; Sha256 = $actual; Entries = 0 })
    }
    if ($manifest -and $appImageRows.Count -eq 0) {
        $stray = @(Get-ChildItem $distPath -File -Filter '*.AppImage' -ErrorAction SilentlyContinue)
        if ($stray.Count -gt 0) { Fail "the tree carries AppImage files that package-manifest.json does not describe" }
    }

    # --- installers -----------------------------------------------------------
    $installerRows = @()
    if ($manifest -and $manifest.PSObject.Properties.Name -contains 'archives') {
        $installerRows = @($manifest.archives | Where-Object { $_.app -eq 'installer' })
    }
    foreach ($row in $installerRows) {
        $rid = [string]$row.rid
        $file = [string]$row.file
        if ($Rids -notcontains $rid) { Fail "package-manifest.json names an installer for $rid, which is not in the requested RIDs"; continue }
        if (-not $rid.StartsWith('win-', [StringComparison]::Ordinal)) { Fail "installer row $file is not a Windows RID"; continue }
        $path = Join-Path $distPath $file
        if (-not (Test-Path $path)) { Fail "missing installer $file"; continue }
        $actual = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ([string]$row.sha256 -ne $actual) { Fail "package-manifest.json hash for $file is stale" }
        $sumsPath = Join-Path $distPath "SHA256SUMS-$rid.txt"
        if (-not (Test-Path $sumsPath)) { Fail "missing SHA256SUMS-$rid.txt for $file" }
        else {
            $sums = @{}
            foreach ($line in Get-Content $sumsPath) {
                if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $sums[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant() }
            }
            if (-not $sums.ContainsKey($file)) { Fail "SHA256SUMS-$rid.txt does not list $file" }
            elseif ($sums[$file] -ne $actual) { Fail "$file hash does not match SHA256SUMS-$rid.txt" }
        }
        $stream = [System.IO.File]::OpenRead($path)
        try {
            $mz = [byte[]]::new(2)
            $read = $stream.Read($mz, 0, 2)
            if ($read -lt 2 -or $mz[0] -ne 0x4d -or $mz[1] -ne 0x5a) { Fail "$file is not a Windows executable" }
        }
        finally { $stream.Dispose() }
        $bytes = (Get-Item $path).Length
        Write-Host ("  {0,-38} {1,8:N1} MB  {2}" -f $file, ($bytes / 1MB), $actual.Substring(0, 16))
        $archiveRows.Add([pscustomobject]@{ File = $file; Bytes = $bytes; Sha256 = $actual; Entries = 0 })
    }
    if ($manifest -and $installerRows.Count -eq 0) {
        $stray = @(Get-ChildItem $distPath -File -Filter 'XGrid-Setup-*.exe' -ErrorAction SilentlyContinue)
        if ($stray.Count -gt 0) { Fail "the tree carries installers that package-manifest.json does not describe" }
    }

    # --- macOS DMG ------------------------------------------------------------
    $dmgRows = @()
    if ($manifest -and $manifest.PSObject.Properties.Name -contains 'archives') {
        $dmgRows = @($manifest.archives | Where-Object { $_.app -eq 'dmg' })
    }
    foreach ($row in $dmgRows) {
        $rid = [string]$row.rid
        $file = [string]$row.file
        if ($Rids -notcontains $rid) { Fail "package-manifest.json names a DMG for $rid, which is not in the requested RIDs"; continue }
        if ($rid -ne 'osx-arm64') { Fail "DMG row $file is not osx-arm64"; continue }
        $path = Join-Path $distPath $file
        if (-not (Test-Path $path)) { Fail "missing DMG $file"; continue }
        $actual = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ([string]$row.sha256 -ne $actual) { Fail "package-manifest.json hash for $file is stale" }
        $sumsPath = Join-Path $distPath "SHA256SUMS-$rid.txt"
        if (-not (Test-Path $sumsPath)) { Fail "missing SHA256SUMS-$rid.txt for $file" }
        else {
            $sums = @{}
            foreach ($line in Get-Content $sumsPath) {
                if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $sums[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant() }
            }
            if (-not $sums.ContainsKey($file)) { Fail "SHA256SUMS-$rid.txt does not list $file" }
            elseif ($sums[$file] -ne $actual) { Fail "$file hash does not match SHA256SUMS-$rid.txt" }
        }
        $stream = [System.IO.File]::OpenRead($path)
        try {
            if ($stream.Length -lt 512) { Fail "$file is too small to be a DMG" }
            else {
                [void]$stream.Seek(-512, [System.IO.SeekOrigin]::End)
                $trailer = [byte[]]::new(4)
                [void]$stream.Read($trailer, 0, 4)
                if ($trailer[0] -ne 0x6b -or $trailer[1] -ne 0x6f -or $trailer[2] -ne 0x6c -or $trailer[3] -ne 0x79) {
                    Fail "$file does not end in a koly DMG trailer"
                }
            }
        }
        finally { $stream.Dispose() }
        $bytes = (Get-Item $path).Length
        Write-Host ("  {0,-38} {1,8:N1} MB  {2}" -f $file, ($bytes / 1MB), $actual.Substring(0, 16))
        $archiveRows.Add([pscustomobject]@{ File = $file; Bytes = $bytes; Sha256 = $actual; Entries = 0 })
    }
    if ($manifest -and $dmgRows.Count -eq 0) {
        $stray = @(Get-ChildItem $distPath -File -Filter '*.dmg' -ErrorAction SilentlyContinue)
        if ($stray.Count -gt 0) { Fail "the tree carries DMG files that package-manifest.json does not describe" }
    }

    # --- release notes --------------------------------------------------------
    if ($Version) {
        $notes = Join-Path $repo "docs/release-notes/v$Version.md"
        if (-not (Test-Path $notes)) { Fail "docs/release-notes/v$Version.md is missing" }
        else { Write-Host ("  notes        docs/release-notes/v{0}.md ({1} bytes)" -f $Version, (Get-Item $notes).Length) }
    }

    Write-Host ''
    if ($failures.Count -gt 0) {
        Write-Host "PACKAGE FAIL: $($failures.Count) problem(s)"
        foreach ($failure in $failures) { Write-Host "  - $failure" }
        exit 1
    }
    Write-Host ("PACKAGE PASS: {0} archives, version {1}, {2} RIDs, licenses complete" -f $archiveRows.Count, $Version, $Rids.Count)
    foreach ($row in $archiveRows) {
        Write-Host ("  {0}  {1}  {2:N0} bytes" -f $row.Sha256, $row.File, $row.Bytes)
    }
    exit 0
}
finally {
    Pop-Location
}
