# Sign and verify Windows release binaries with Authenticode.
#
# The certificate may be a PFX file, a base64-encoded PFX (for CI secrets), or
# a certificate thumbprint installed in the CurrentUser/LocalMachine store.
# Signing is optional; package.ps1 only calls this script when a certificate is
# configured.
#
# Usage:
#   pwsh -File scripts/sign-windows.ps1 -Path dist/XGrid.exe `
#       -CertificatePath release.pfx -CertificatePassword $env:XGRID_SIGN_PASSWORD
#   pwsh -File scripts/sign-windows.ps1 -Path dist -Thumbprint <sha1>
#   pwsh -File scripts/sign-windows.ps1 -Path dist -VerifyOnly
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string[]]$Path,
    [string]$CertificatePath = $env:XGRID_SIGN_PFX,
    [string]$CertificateBase64 = $env:XGRID_SIGN_PFX_BASE64,
    [string]$CertificatePassword = $env:XGRID_SIGN_PASSWORD,
    [string]$Thumbprint = $env:XGRID_SIGN_THUMBPRINT,
    [string]$TimestampUrl = $(if ($env:XGRID_SIGN_TIMESTAMP) { $env:XGRID_SIGN_TIMESTAMP } else { 'http://timestamp.digicert.com' }),
    [string]$SignTool = $(if ($env:SIGNTOOL) { $env:SIGNTOOL } else { '' }),
    [switch]$SkipVerify,
    [switch]$VerifyOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not [OperatingSystem]::IsWindows()) {
    throw 'Authenticode signing requires a Windows host.'
}

function Find-SignTool([string]$Explicit) {
    $candidates = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        $candidates.Add($Explicit)
    }
    $command = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($command) {
        $candidates.Add($command.Source)
    }
    $arch = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq
        [System.Runtime.InteropServices.Architecture]::Arm64) { 'arm64' } else { 'x64' }
    $kits = 'C:\Program Files (x86)\Windows Kits\10\bin'
    if (Test-Path $kits) {
        foreach ($version in Get-ChildItem $kits -Directory | Sort-Object Name -Descending) {
            $candidates.Add((Join-Path $version.FullName "$arch\signtool.exe"))
        }
    }
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and
            (Test-Path $candidate -PathType Leaf)) {
            return (Resolve-Path $candidate).Path
        }
    }
    throw 'signtool.exe was not found; install the Windows SDK or pass -SignTool.'
}

function Expand-SignablePath([string[]]$Items) {
    $extensions = @('.exe', '.dll', '.sys', '.msi', '.msix', '.appx')
    $files = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
    foreach ($item in $Items) {
        if (Test-Path $item -PathType Container) {
            foreach ($file in Get-ChildItem $item -Recurse -File |
                Where-Object { $extensions -contains $_.Extension.ToLowerInvariant() }) {
                $files.Add($file)
            }
        }
        elseif (Test-Path $item -PathType Leaf) {
            $files.Add((Get-Item $item))
        }
        else {
            throw "signing path does not exist: $item"
        }
    }
    return @($files | Sort-Object FullName -Unique)
}

$files = @(Expand-SignablePath $Path)
if ($files.Count -eq 0) {
    throw 'no signable files were found.'
}

$signToolPath = Find-SignTool $SignTool
$tempPfx = $null
try {
    if (-not $VerifyOnly) {
        if (-not [string]::IsNullOrWhiteSpace($CertificateBase64)) {
            $tempPfx = Join-Path ([System.IO.Path]::GetTempPath()) (
                'xgrid-sign-' + [Guid]::NewGuid().ToString('N') + '.pfx')
            [System.IO.File]::WriteAllBytes(
                $tempPfx,
                [Convert]::FromBase64String($CertificateBase64.Trim()))
            $CertificatePath = $tempPfx
        }

        if ([string]::IsNullOrWhiteSpace($CertificatePath) -and
            [string]::IsNullOrWhiteSpace($Thumbprint)) {
            throw 'signing needs -CertificatePath, -CertificateBase64, -Thumbprint or XGRID_SIGN_* environment.'
        }
        if (-not [string]::IsNullOrWhiteSpace($CertificatePath) -and
            -not (Test-Path $CertificatePath -PathType Leaf)) {
            throw "certificate file does not exist: $CertificatePath"
        }
    }

    $signed = 0
    foreach ($file in $files) {
        if (-not $VerifyOnly) {
            $arguments = @(
                'sign',
                '/fd', 'sha256'
            )
            if (-not [string]::IsNullOrWhiteSpace($TimestampUrl)) {
                $arguments += @('/tr', $TimestampUrl, '/td', 'sha256')
            }
            if (-not [string]::IsNullOrWhiteSpace($CertificatePath)) {
                $arguments += @('/f', $CertificatePath)
                if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) {
                    $arguments += @('/p', $CertificatePassword)
                }
            }
            else {
                $arguments += @('/sha1', $Thumbprint)
            }
            $arguments += $file.FullName

            & $signToolPath @arguments
            if ($LASTEXITCODE -ne 0) {
                throw "signtool sign failed for $($file.FullName) with exit code $LASTEXITCODE"
            }
            $signed++
        }

        if (-not $SkipVerify) {
            & $signToolPath verify /pa /v $file.FullName
            if ($LASTEXITCODE -ne 0) {
                throw "signtool verify failed for $($file.FullName) with exit code $LASTEXITCODE"
            }
        }
    }

    if ($VerifyOnly) {
        Write-Host ("SIGNED VERIFY OK: {0} file(s)" -f $files.Count)
    }
    else {
        Write-Host ("SIGNED {0} file(s)" -f $signed)
    }
}
finally {
    if ($tempPfx -and (Test-Path $tempPfx)) {
        Remove-Item $tempPfx -Force -ErrorAction SilentlyContinue
    }
}
