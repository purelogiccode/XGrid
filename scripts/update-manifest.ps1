<#
.SYNOPSIS
Builds the signed update manifest for a packaged release tree.

.DESCRIPTION
Reads `dist/package-manifest.json` and every archive it names, picks one
package per runtime identifier, and writes `update-manifest.json` plus the
detached `update-manifest.json.sig` signature. Each package record is signed
over its RID, URL, size, SHA-256 and package kind so the client can reject a
tampered row even before the detached manifest signature is checked.

The private key is an ECDSA P-256 PKCS#8 PEM. Pass it with `-SigningKeyPath` or
`-SigningKeyBase64` (the release workflow uses the XGRID_UPDATE_SIGNING_KEY
secret). The matching public key is embedded in src/XGrid.Diagnostics/
UpdateManifest.cs.

.PARAMETER Dist
Release-tree directory produced by scripts/package.ps1.

.PARAMETER Version
Bare version, read from package-manifest.json when omitted.

.PARAMETER Tag
Release tag used in asset URLs, `v<version>` when omitted.

.PARAMETER Repository
GitHub `owner/repo` used in asset URLs.

.PARAMETER Channel
`stable` or `beta`.

.PARAMETER ReleaseNotesUrl
Release-notes page; the tag's release-notes file is used when omitted.

.PARAMETER MinimumVersion
Oldest version that may update directly.

.PARAMETER SigningKeyPath
Path to the ECDSA P-256 PKCS#8 private key PEM.

.PARAMETER SigningKeyBase64
Base64-encoded PKCS#8 private key PEM (CI secret form).

.PARAMETER NoSign
Write an unsigned manifest for local inspection. The client rejects it.

.EXAMPLE
pwsh -File scripts/update-manifest.ps1 -Dist dist -Tag v0.7.0 `
  -Repository purelogiccode/XGrid -SigningKeyPath data\update-signing-key.pem
#>
[CmdletBinding()]
param(
    [string]$Dist = 'dist',
    [string]$Version = '',
    [string]$Tag = '',
    [string]$Repository = 'purelogiccode/XGrid',
    [ValidateSet('stable', 'beta')]
    [string]$Channel = 'stable',
    [string]$ReleaseNotesUrl = '',
    [string]$MinimumVersion = '',
    [string]$SigningKeyPath = '',
    [string]$SigningKeyBase64 = '',
    [switch]$NoSign
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
$distPath = if ([System.IO.Path]::IsPathRooted($Dist)) { $Dist } else { Join-Path $repo $Dist }
$packageManifestPath = Join-Path $distPath 'package-manifest.json'
if (-not (Test-Path $packageManifestPath)) {
    throw "missing $packageManifestPath; run scripts/package.ps1 first"
}

$package = Get-Content $packageManifestPath -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($Version)) { $Version = [string]$package.version }
if ([string]::IsNullOrWhiteSpace($Version)) { throw 'no version (pass -Version)' }
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = "v$Version" }
if ([string]::IsNullOrWhiteSpace($ReleaseNotesUrl)) {
    $ReleaseNotesUrl = "https://github.com/$Repository/releases/tag/$Tag"
}

$archives = @($package.archives | Where-Object { $_ })
if ($archives.Count -eq 0) { throw 'package-manifest.json lists no archives' }

$byRid = @{}
foreach ($archive in $archives) {
    $rid = [string]$archive.rid
    if ([string]::IsNullOrWhiteSpace($rid)) { continue }
    if (-not $byRid.ContainsKey($rid)) { $byRid[$rid] = @() }
    $byRid[$rid] += $archive
}

function Test-SignedInstaller([string]$filePath) {
    if (-not (Test-Path $filePath)) { return $false }
    try {
        $signature = Get-AuthenticodeSignature -LiteralPath $filePath -ErrorAction Stop
        return $signature.Status -eq 'Valid'
    }
    catch {
        return $false
    }
}

function Select-Package([string]$rid) {
    $entries = @($byRid[$rid])
    if ($entries.Count -eq 0) { return $null }
    if ($rid -like 'win-*') {
        # Automatic apply only runs an Authenticode-signed installer. When the
        # release has no signing certificate, publish the signed portable
        # archive for this RID so the updater can still apply it itself.
        $installer = $entries | Where-Object { [string]$_.app -eq 'installer' } | Select-Object -First 1
        $bundle = $entries | Where-Object { [string]$_.app -eq 'bundle' } | Select-Object -First 1
        if ($installer) {
            $installerPath = Join-Path $distPath ([string]$installer.file)
            if (Test-SignedInstaller $installerPath) { return $installer }
        }
        if ($bundle) { return $bundle }
        if ($installer) { return $installer }
    }

    $preferred = if ($rid -like 'linux-*') {
        @('appimage', 'bundle')
    }
    elseif ($rid -like 'osx-*') {
        @('dmg', 'bundle')
    }
    else {
        @('bundle')
    }

    foreach ($kind in $preferred) {
        $match = $entries | Where-Object { [string]$_.app -eq $kind } | Select-Object -First 1
        if ($match) { return $match }
    }

    return $entries | Select-Object -First 1
}

function Get-PackageKind($entry) {
    switch ([string]$entry.app) {
        'installer' { return 'installer' }
        'appimage' { return 'appimage' }
        'dmg' { return 'dmg' }
        default { return 'archive' }
    }
}

$key = $null
if (-not $NoSign) {
    if ([string]::IsNullOrWhiteSpace($SigningKeyPath) -and [string]::IsNullOrWhiteSpace($SigningKeyBase64)) {
        throw 'no signing key; pass -SigningKeyPath, -SigningKeyBase64 or -NoSign'
    }

    $pem = if (-not [string]::IsNullOrWhiteSpace($SigningKeyBase64)) {
        [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($SigningKeyBase64))
    }
    else {
        $resolvedKeyPath = if ([System.IO.Path]::IsPathRooted($SigningKeyPath)) {
            $SigningKeyPath
        }
        else {
            Join-Path $repo $SigningKeyPath
        }
        Get-Content $resolvedKeyPath -Raw
    }
    $key = [System.Security.Cryptography.ECDsa]::Create()
    $key.ImportFromPem($pem)
}

$assets = [System.Collections.Generic.List[object]]::new()
foreach ($rid in @($byRid.Keys | Sort-Object)) {
    $entry = Select-Package $rid
    if (-not $entry) { continue }
    $file = [string]$entry.file
    $filePath = Join-Path $distPath $file
    if (-not (Test-Path $filePath)) { throw "missing package $filePath" }
    $size = (Get-Item $filePath).Length
    $sha256 = (Get-FileHash $filePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $kind = Get-PackageKind $entry
    if ([string]$entry.sha256 -and [string]$entry.sha256 -ne $sha256) {
        throw "$file does not match package-manifest.json SHA-256"
    }

    $url = "https://github.com/$Repository/releases/download/$Tag/$file"
    $sizeText = $size.ToString([System.Globalization.CultureInfo]::InvariantCulture)
    $assetSignature = ''
    if ($key) {
        $payload = "xgrid-update-asset-v1`n$rid`n$url`n$sizeText`n$sha256`n$kind"
        $assetSignature = [Convert]::ToBase64String(
            $key.SignData(
                [System.Text.Encoding]::UTF8.GetBytes($payload),
                [System.Security.Cryptography.HashAlgorithmName]::SHA256))
    }

    $assets.Add([ordered]@{
            rid = $rid
            url = $url
            size = $size
            sha256 = $sha256
            installerKind = $kind
            signature = $assetSignature
        })
}

if ($assets.Count -eq 0) { throw 'no packages were selected for the manifest' }

$manifest = [ordered]@{
    schema = 1
    channel = $Channel
    version = $Version
    releaseNotesUrl = $ReleaseNotesUrl
    publishedUtc = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
    assets = @($assets)
}
if (-not [string]::IsNullOrWhiteSpace($MinimumVersion)) {
    $manifest.minimumVersion = $MinimumVersion
}

$json = $manifest | ConvertTo-Json -Depth 8
$manifestPath = Join-Path $distPath 'update-manifest.json'
$signaturePath = Join-Path $distPath 'update-manifest.json.sig'
[System.IO.File]::WriteAllText($manifestPath, $json, [System.Text.UTF8Encoding]::new($false))
if ($key) {    $signature = [Convert]::ToBase64String(
        $key.SignData(
            [System.IO.File]::ReadAllBytes($manifestPath),
            [System.Security.Cryptography.HashAlgorithmName]::SHA256))
    [System.IO.File]::WriteAllText($signaturePath, $signature, [System.Text.UTF8Encoding]::new($false))
    $key.Dispose()

    # Verify against the public keys that are actually embedded in the client.
    # This catches a rotated key before a release is published.
    $sourcePath = Join-Path $repo 'src/XGrid.Diagnostics/UpdateManifest.cs'
    $source = Get-Content $sourcePath -Raw
    $publicMatches = [regex]::Matches(
        $source,
        '(?s)-----BEGIN PUBLIC KEY-----.*?-----END PUBLIC KEY-----')
    if ($publicMatches.Count -eq 0) { throw "no embedded public key in $sourcePath" }
    $publicKeys = [System.Collections.Generic.List[System.Security.Cryptography.ECDsa]]::new()
    try {
        foreach ($publicMatch in $publicMatches) {
            $candidate = [System.Security.Cryptography.ECDsa]::Create()
            try {
                $candidate.ImportFromPem($publicMatch.Value)
            }
            catch {
                $candidate.Dispose()
                throw "the embedded public key could not be loaded: $($_.Exception.Message)"
            }
            $publicKeys.Add($candidate)
        }

        $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
        $manifestSignature = [Convert]::FromBase64String((Get-Content $signaturePath -Raw).Trim())
        $verifier = $null
        foreach ($candidate in $publicKeys) {
            if ($candidate.VerifyData(
                    $manifestBytes,
                    $manifestSignature,
                    [System.Security.Cryptography.HashAlgorithmName]::SHA256)) {
                $verifier = $candidate
                break
            }
        }
        if ($null -eq $verifier) {
            throw 'the embedded public keys do not verify the manifest signature'
        }

        foreach ($asset in $assets) {
            $assetSize = ([long]$asset.size).ToString([System.Globalization.CultureInfo]::InvariantCulture)
            $payload = "xgrid-update-asset-v1`n$($asset.rid)`n$($asset.url)`n$assetSize`n$($asset.sha256)`n$($asset.installerKind)"
            $assetSignature = [Convert]::FromBase64String([string]$asset.signature)
            if (-not $verifier.VerifyData(
                    [System.Text.Encoding]::UTF8.GetBytes($payload),
                    $assetSignature,
                    [System.Security.Cryptography.HashAlgorithmName]::SHA256)) {
                throw "the embedded public key does not verify the $($asset.rid) package signature"
            }
        }
    }
    finally {
        foreach ($publicKey in $publicKeys) {
            $publicKey.Dispose()
        }
    }

    Write-Host ("UPDATE MANIFEST SIGNED {0} ({1} packages)" -f $manifestPath, $assets.Count)
}
else {
    if (Test-Path $signaturePath) { Remove-Item $signaturePath -Force }
    Write-Warning "Wrote an unsigned manifest; clients will reject it."
    Write-Host ("UPDATE MANIFEST WROTE {0} ({1} packages)" -f $manifestPath, $assets.Count)
}
