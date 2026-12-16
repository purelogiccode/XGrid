# Shared picture helpers for the parity harnesses.
# System.Drawing provides the pixel access on Windows; Linux and macOS use
# Python/Pillow so the harnesses do not depend on a Windows-only library.

function Get-ParityPython {
    foreach ($name in @('python3', 'python')) {
        $command = Get-Command $name -ErrorAction SilentlyContinue
        if ($command) {
            return $command.Source
        }
    }

    throw 'Python/Pillow is required for the parity picture helpers on this host.'
}

# Hashes the tightly packed RGB bytes of a fractional crop. System.Drawing is
# available on the Windows GPU host; other hosts use Pillow.
function Get-CropPixelHash([string]$path, [double[]]$fractions) {
    if (-not $IsWindows) {
        $python = Get-ParityPython
        $script = Join-Path $PSScriptRoot 'frame-diff.py'
        $crop = ($fractions | ForEach-Object {
            $_.ToString('0.#####', [System.Globalization.CultureInfo]::InvariantCulture)
        }) -join ','
        $hash = & $python $script $path --crop $crop --pixel-hash
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($hash)) {
            throw "The pixel hash failed for $path."
        }

        return ([string]$hash).Trim()
    }

    Add-Type -AssemblyName System.Drawing
    $bitmap = [System.Drawing.Bitmap]::new($path)
    try {
        if ($bitmap.PixelFormat -ne [System.Drawing.Imaging.PixelFormat]::Format24bppRgb) {
            throw "The screenshot $path is $($bitmap.PixelFormat); expected 24bpp RGB."
        }

        $left = [int][Math]::Floor($bitmap.Width * $fractions[0])
        $top = [int][Math]::Floor($bitmap.Height * $fractions[1])
        $right = [int][Math]::Floor($bitmap.Width * $fractions[2])
        $bottom = [int][Math]::Floor($bitmap.Height * $fractions[3])
        $width = $right - $left
        $height = $bottom - $top
        if ($width -le 0 -or $height -le 0) {
            throw "The crop is empty: $($fractions -join ',')"
        }

        $rect = [System.Drawing.Rectangle]::new(0, 0, $bitmap.Width, $bitmap.Height)
        $data = $bitmap.LockBits(
            $rect,
            [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        try {
            $rowBytes = $width * 3
            $buffer = [byte[]]::new($rowBytes * $height)
            $row = [byte[]]::new($rowBytes)
            for ($y = 0; $y -lt $height; $y++) {
                $source = [IntPtr]::Add(
                    $data.Scan0,
                    (($top + $y) * $data.Stride) + ($left * 3))
                [System.Runtime.InteropServices.Marshal]::Copy(
                    $source, $row, 0, $rowBytes)
                # Format24bppRgb memory is BGR; hash tightly packed RGB like
                # frame-diff.py so anchors match across hosts.
                for ($x = 0; $x -lt $rowBytes; $x += 3) {
                    $dest = ($y * $rowBytes) + $x
                    $buffer[$dest] = $row[$x + 2]
                    $buffer[$dest + 1] = $row[$x + 1]
                    $buffer[$dest + 2] = $row[$x]
                }
            }
        }
        finally {
            $bitmap.UnlockBits($data)
        }

        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $hash = $sha.ComputeHash($buffer)
        }
        finally {
            $sha.Dispose()
        }

        return -join ($hash | ForEach-Object { $_.ToString('X2') })
    }
    finally {
        $bitmap.Dispose()
    }
}

# Measures the same crop without System.Drawing; other hosts use Pillow.
function Get-CropDiff([string]$first, [string]$second, [double[]]$fractions) {
    if (-not $IsWindows) {
        $python = Get-ParityPython
        $script = Join-Path $PSScriptRoot 'frame-diff.py'
        $crop = ($fractions | ForEach-Object {
            $_.ToString('0.#####', [System.Globalization.CultureInfo]::InvariantCulture)
        }) -join ','
        $diff = & $python $script $first $second --crop $crop
        if ($LASTEXITCODE -ne 0) {
            throw "The picture diff failed for $first and $second."
        }

        return (@($diff) | Select-Object -Last 1)
    }

    Add-Type -AssemblyName System.Drawing
    $a = [System.Drawing.Bitmap]::new($first)
    $b = [System.Drawing.Bitmap]::new($second)
    try {
        if ($a.Width -ne $b.Width -or $a.Height -ne $b.Height) {
            return 'size mismatch'
        }

        $left = [int][Math]::Floor($a.Width * $fractions[0])
        $top = [int][Math]::Floor($a.Height * $fractions[1])
        $right = [int][Math]::Floor($a.Width * $fractions[2])
        $bottom = [int][Math]::Floor($a.Height * $fractions[3])
        $width = $right - $left
        $height = $bottom - $top
        if ($width -le 0 -or $height -le 0) {
            return 'empty crop'
        }

        $rectA = [System.Drawing.Rectangle]::new(0, 0, $a.Width, $a.Height)
        $rectB = [System.Drawing.Rectangle]::new(0, 0, $b.Width, $b.Height)
        $dataA = $a.LockBits(
            $rectA, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $dataB = $b.LockBits(
            $rectB, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        try {
            $rowBytes = $width * 3
            $rowA = [byte[]]::new($rowBytes)
            $rowB = [byte[]]::new($rowBytes)
            [long]$sumR = 0
            [long]$sumG = 0
            [long]$sumB = 0
            [long]$changed = 0
            [int]$peak = 0
            $total = [long]$width * $height
            for ($y = 0; $y -lt $height; $y++) {
                $offsetA = [IntPtr]::Add(
                    $dataA.Scan0, (($top + $y) * $dataA.Stride) + ($left * 3))
                $offsetB = [IntPtr]::Add(
                    $dataB.Scan0, (($top + $y) * $dataB.Stride) + ($left * 3))
                [System.Runtime.InteropServices.Marshal]::Copy(
                    $offsetA, $rowA, 0, $rowBytes)
                [System.Runtime.InteropServices.Marshal]::Copy(
                    $offsetB, $rowB, 0, $rowBytes)
                for ($x = 0; $x -lt $rowBytes; $x += 3) {
                    $dbv = [Math]::Abs([int]$rowA[$x] - [int]$rowB[$x])
                    $dgv = [Math]::Abs([int]$rowA[$x + 1] - [int]$rowB[$x + 1])
                    $drv = [Math]::Abs([int]$rowA[$x + 2] - [int]$rowB[$x + 2])
                    $sumB += $dbv
                    $sumG += $dgv
                    $sumR += $drv
                    $value = [Math]::Max($drv, [Math]::Max($dgv, $dbv))
                    if ($value -gt $peak) {
                        $peak = $value
                    }
                    if ($value -gt 2) {
                        $changed++
                    }
                }
            }
        }
        finally {
            $a.UnlockBits($dataA)
            $b.UnlockBits($dataB)
        }
    }
    finally {
        $a.Dispose()
        $b.Dispose()
    }

    return [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        'dmean=({0:F2},{1:F2},{2:F2}) peak={3} changed={4:F2}%',
        $sumR / $total, $sumG / $total, $sumB / $total, $peak,
        $changed * 100.0 / $total)
}
