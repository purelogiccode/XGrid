<#
.SYNOPSIS
Generates or inspects the offline update-signing key.

.DESCRIPTION
The update manifest is signed with an ECDSA P-256 key. Generate it once, keep
the private key offline or in the release secret store, and embed only the
public key in XGrid. The private key is never committed; `data/` is ignored by
git.

.PARAMETER OutputDirectory
Folder that receives `update-signing-key.pem` when generating.

.PARAMETER PrivateKeyPath
An existing PKCS#8 private key PEM to inspect instead of generating one.

.PARAMETER Force
Replace an existing generated key. Rotating the key also requires updating the
public key constant and shipping that build before signing new manifests.

.EXAMPLE
pwsh -File scripts/update-signing-key.ps1

.EXAMPLE
pwsh -File scripts/update-signing-key.ps1 -PrivateKeyPath data\update-signing-key.pem
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = 'data',
    [string]$PrivateKeyPath = '',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
$generated = $false
if (-not [string]::IsNullOrWhiteSpace($PrivateKeyPath) -and
    -not [System.IO.Path]::IsPathRooted($PrivateKeyPath)) {
    $PrivateKeyPath = Join-Path $repo $PrivateKeyPath
}
if ([string]::IsNullOrWhiteSpace($PrivateKeyPath)) {
    $directory = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $OutputDirectory
    }
    else {
        Join-Path $repo $OutputDirectory
    }
    $PrivateKeyPath = Join-Path $directory 'update-signing-key.pem'
    if (-not (Test-Path $PrivateKeyPath)) {
        if (-not (Test-Path $directory)) { $null = New-Item -ItemType Directory -Path $directory }
        $key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        [System.IO.File]::WriteAllText(
            $PrivateKeyPath,
            $key.ExportPkcs8PrivateKeyPem(),
            [System.Text.UTF8Encoding]::new($false))
        $key.Dispose()
        $generated = $true
        Write-Host "Wrote a new private key to $PrivateKeyPath"
        Write-Host 'Store it as the XGRID_UPDATE_SIGNING_KEY repository secret (base64 of the PEM) and keep an offline copy.'
    }
    elseif (-not $Force) {
        Write-Host "Using the existing private key at $PrivateKeyPath"
    }
    else {
        $key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        [System.IO.File]::WriteAllText(
            $PrivateKeyPath,
            $key.ExportPkcs8PrivateKeyPem(),
            [System.Text.UTF8Encoding]::new($false))
        $key.Dispose()
        $generated = $true
        Write-Host "Replaced the private key at $PrivateKeyPath"
    }
}

if (-not (Test-Path $PrivateKeyPath)) { throw "missing private key $PrivateKeyPath" }
$pem = Get-Content $PrivateKeyPath -Raw
$key = [System.Security.Cryptography.ECDsa]::Create()
try {
    $key.ImportFromPem($pem)
    $publicPem = $key.ExportSubjectPublicKeyInfoPem()
    Write-Host ''
    Write-Host 'Public key (embed in src/XGrid.Diagnostics/UpdateManifest.cs):'
    Write-Host $publicPem
    Write-Host 'Private key base64 for XGRID_UPDATE_SIGNING_KEY:'
    Write-Host ([Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($pem)))
}
finally {
    $key.Dispose()
}

if ($generated) {
    Write-Host ''
    Write-Host 'The current public key constant must already match this key. If it does not,'
    Write-Host 'replace UpdateSigningKeys.PublicKeyPem, keep the old key in LegacyPublicKeyPem,'
    Write-Host 'and ship that build before signing manifests with the new key.'
}
