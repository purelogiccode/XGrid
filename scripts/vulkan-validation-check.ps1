# Run the Vulkan core with explicit synchronization validation and fail on any
# validation message. The layer is staged in wt-data/vk-layer for the Windows
# test host; pass -LayerPath or set VK_LAYER_PATH when it lives elsewhere.
#
# The dashboard run covers the VGA path. Pass a 3D title with -Disc to cover the
# display pass, the SPIR-V discard path and the presenter handoff.
#
# Usage:
#   pwsh -File scripts/vulkan-validation-check.ps1
#   pwsh -File scripts/vulkan-validation-check.ps1 -Disc D:\Games\Halo.iso
#   pwsh -File scripts/vulkan-validation-check.ps1 -Disc D:\Games\Halo.iso -PresentMode vrr
#   pwsh -File scripts/vulkan-validation-check.ps1 -Disc D:\Games\Halo.iso -HdrMode hdr10
param(
    [string]$Disc = '',
    [int]$Seconds = 30,
    [ValidateSet('auto', 'vsync', 'mailbox', 'immediate', 'vrr')]
    [string]$PresentMode = 'auto',
    [ValidateSet('off', 'hdr10', 'scrg')]
    [string]$HdrMode = 'off',
    [string]$FirmwareDir = 'data/xemu',
    [string]$Hdd = 'data/xemu/xbox_hdd.qcow2',
    [string]$Core = 'core/dist/XGridCore.exe',
    [string]$WorkDir = 'wt-data/vulkan-validation',
    [string]$LayerPath = 'wt-data/vk-layer'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Test-Path $Core)) {
    throw "Missing core: $Core (build it with scripts/build-native-xemu.ps1)"
}
if (-not (Test-Path (Join-Path $FirmwareDir 'Complex_4627.bin'))) {
    throw "Missing firmware in $FirmwareDir"
}
if (-not (Test-Path $Hdd)) {
    throw "Missing HDD image: $Hdd"
}

$work = Join-Path $root $WorkDir
New-Item -ItemType Directory -Force $work | Out-Null
Copy-Item (Join-Path $root 'core/dist/*.dll') $work -Force
Copy-Item (Join-Path $root $Core) (Join-Path $work 'XGridCore.exe') -Force
Remove-Item -Recurse -Force (Join-Path $work 'shader-cache') -ErrorAction SilentlyContinue

$fw = (Resolve-Path $FirmwareDir).Path
$hddPath = (Resolve-Path $Hdd).Path
$discLine = ''
if ($Disc) {
    if (-not (Test-Path $Disc)) {
        throw "Missing disc image: $Disc"
    }
    $discLine = "dvd_path = '" + (Resolve-Path $Disc).Path.Replace("'", "''") + "'"
}

$config = @"
[general]
show_welcome = false
skip_boot_anim = true
screenshot_dir = '$($work.Replace("\", "/"))/screenshots'
shader_cache_dir = '$($work.Replace("\", "/"))/shader-cache'

[general.updates]
check = false

[display]
renderer = 'VULKAN'
filtering = 'linear'

[display.vulkan]
validation_layers = true
assert_on_validation_msg = false

[display.quality]
surface_scale = 1

[display.window]
startup_size = '640x480'
last_width = 640
last_height = 480
vsync = false

[display.ui]
show_menubar = false
show_notifications = false

[audio]
use_dsp = false

[sys]
default_machine = 'xbox'
mem_limit = '64'
avpack = 'hdtv'

[sys.files]
bootrom_path = '$($fw.Replace("\", "/"))/mcpx_1.0.bin'
flashrom_path = '$($fw.Replace("\", "/"))/Complex_4627.bin'
eeprom_path = '$($fw.Replace("\", "/"))/eeprom.bin'
hdd_path = '$($hddPath.Replace("\", "/"))'
hdd_format = 'qcow2'
snapshot_store_path = '$($work.Replace("\", "/"))/xbox_snapshots.qcow2'
$discLine
"@
$configPath = Join-Path $work 'xemu.toml'
Set-Content $configPath $config -NoNewline

$layer = Join-Path $root $LayerPath
if (Test-Path $layer) {
    $env:VK_LAYER_PATH = $layer
}
Remove-Item Env:XGRID_DISPLAY_SHM -ErrorAction SilentlyContinue

$stdout = Join-Path $work 'stdout.log'
$stderr = Join-Path $work 'stderr.log'
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = Join-Path $work 'XGridCore.exe'
$psi.Arguments = '-config_path "' + $configPath + '"'
if ($PresentMode -ne 'auto') {
    $psi.Arguments += ' -xgrid-config present.mode=' + $PresentMode
}
if ($HdrMode -ne 'off') {
    $hdrCode = if ($HdrMode -eq 'scrg') { 2 } else { 1 }
    $psi.Arguments += ' -xgrid-config present.hdr-mode=' + $hdrCode
    $psi.Arguments += ' -xgrid-config present.paper-white=200'
    $psi.Arguments += ' -xgrid-config present.peak-white=1000'
}
$psi.WorkingDirectory = $work
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true

$p = [System.Diagnostics.Process]::Start($psi)
$outTask = $p.StandardOutput.ReadToEndAsync()
$errTask = $p.StandardError.ReadToEndAsync()
Start-Sleep -Seconds $Seconds
if (-not $p.HasExited) {
    $p.Kill()
    $p.WaitForExit()
}
Set-Content $stdout $outTask.Result
Set-Content $stderr $errTask.Result

$errors = @(Select-String -Path $stderr -Pattern 'Validation Error|VUID-|SYNC-')
$enabled = Select-String -Path $stderr -Pattern 'Validation layers enabled'
$ready = Select-String -Path $stderr -Pattern 'machine ready'
$frame = Select-String -Path $stderr -Pattern 'first frame presented|vga frame'

if ($errors.Count -gt 0) {
    $errors | Select-Object -First 10 | ForEach-Object { Write-Output $_.Line }
    Write-Output "RESULT: FAIL ($($errors.Count) validation message(s))"
    exit 1
}
if (-not $enabled) {
    Write-Output "RESULT: FAIL (the validation layer did not load)"
    exit 1
}
if (-not $ready -or -not $frame) {
    Write-Output "RESULT: FAIL (the core did not reach a presented frame)"
    exit 1
}

Write-Output "RESULT: PASS (no validation messages in $Seconds s)"
exit 0
