# Guest memory ABI acceptance check.
#
# Starts the in-process core, pauses it, writes a pattern into unused high RAM,
# reads it back, verifies the polling hash changes, restores the original bytes
# and confirms an out-of-range request fails cleanly. Needs the built core, the
# development firmware and a bootable test disc.
#
# Usage: pwsh -File scripts/memory-abi-check.ps1 [-Disc path\to\game.iso]
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Name = 'Local\XGridMemoryAbi'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'xemu/dist'
$fw = Join-Path $root 'data/xemu'
$discPath = if ([System.IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
$dir = Join-Path $root 'wt-data/memory-abi'
New-Item -ItemType Directory -Force $dir | Out-Null

$config = @"
[general]
show_welcome = false

[general.updates]
check = false

[display.window]
startup_size = 'last_used'
last_width = 960
last_height = 540
vsync = false

[display.ui]
show_menubar = false
show_notifications = false

[audio]
use_dsp = true

[sys]
mem_limit = '64'
avpack = 'hdtv'

[sys.files]
bootrom_path = '$fw\mcpx_1.0.bin'
flashrom_path = '$fw\Complex_4627.bin'
eeprom_path = '$fw\eeprom.bin'
hdd_path = '$fw\xbox_hdd.qcow2'
dvd_path = '$discPath'
"@
$configPath = Join-Path $dir 'xemu.toml'
Set-Content $configPath $config -NoNewline

$code = @'
using System;
using System.Runtime.InteropServices;
public static class MemoryProbe
{
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int xgrid_core_start(string config, string display, string input, IntPtr argv, int argc);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_command(ref XGridCommand command, out XGridCommandResult result);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint xgrid_core_memory_size();
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_memory_read(uint address, IntPtr buffer, uint size);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_memory_write(uint address, IntPtr buffer, uint size);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_memory_hash(uint address, uint size, out uint hash);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void xgrid_core_request_stop();
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_join();
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_is_running();

    [StructLayout(LayoutKind.Sequential)]
    private struct XGridCommand
    {
        public uint Version;
        public uint Id;
        public uint Argc;
        public int Arg0;
        public int Arg1;
        public int Arg2;
        public int Arg3;
        public IntPtr Text;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XGridCommandResult
    {
        public int Status;
        public int Value;
        public IntPtr Data;
        public uint Size;
        public IntPtr Text;
        public IntPtr Release;
        public IntPtr ReleaseOpaque;
    }

    public static string Start(string config, string sink) {
        int status = xgrid_core_start(config, sink, null, IntPtr.Zero, 0);
        return status == 0 ? string.Empty : "start=" + status;
    }
    public static int Pause(int paused) {
        var command = new XGridCommand { Version = 1, Id = 1, Argc = 1, Arg0 = paused };
        int status = xgrid_core_command(ref command, out XGridCommandResult result);
        return status == 0 ? result.Value : -1;
    }
    public static uint Size() { return xgrid_core_memory_size(); }
    public static int Read(uint address, byte[] data) {
        IntPtr buffer = Marshal.AllocHGlobal(data.Length);
        try {
            int status = xgrid_core_memory_read(address, buffer, (uint)data.Length);
            if (status == 0) Marshal.Copy(buffer, data, 0, data.Length);
            return status;
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    public static int Write(uint address, byte[] data) {
        IntPtr buffer = Marshal.AllocHGlobal(data.Length);
        try {
            Marshal.Copy(data, 0, buffer, data.Length);
            return xgrid_core_memory_write(address, buffer, (uint)data.Length);
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    public static int Hash(uint address, uint size, out uint hash) {
        return xgrid_core_memory_hash(address, size, out hash);
    }
    public static void Stop() { xgrid_core_request_stop(); }
    public static int Join() { return xgrid_core_join(); }
    public static int Running() { return xgrid_core_is_running(); }
}
'@
Add-Type -TypeDefinition $code

$env:PATH = "$dist;$env:PATH"
$problem = [MemoryProbe]::Start($configPath, $Name)
if ($problem) { throw $problem }

try {
    Start-Sleep -Seconds 5
    $pause = [MemoryProbe]::Pause(1)
    Start-Sleep -Milliseconds 750

    $size = [MemoryProbe]::Size()
    "ram_size=$size pause=$pause"
    if ($size -ne 64MB) { throw "Unexpected RAM size: $size" }

    $address = $size - 0x1000
    $original = New-Object byte[] 64
    $status = [MemoryProbe]::Read([uint32]$address, $original)
    if ($status -ne 0) { throw "Read failed: $status" }

    [uint32]$before = 0
    $status = [MemoryProbe]::Hash([uint32]$address, 64, [ref]$before)
    if ($status -ne 0) { throw "Hash failed: $status" }

    $pattern = New-Object byte[] 64
    for ($i = 0; $i -lt $pattern.Length; $i++) { $pattern[$i] = 0x5A }
    $status = [MemoryProbe]::Write([uint32]$address, $pattern)
    if ($status -ne 0) { throw "Write failed: $status" }

    $readback = New-Object byte[] 64
    $status = [MemoryProbe]::Read([uint32]$address, $readback)
    if ($status -ne 0) { throw "Read-back failed: $status" }
    $match = $true
    for ($i = 0; $i -lt $pattern.Length; $i++) {
        if ($readback[$i] -ne $pattern[$i]) { $match = $false; break }
    }

    [uint32]$after = 0
    $status = [MemoryProbe]::Hash([uint32]$address, 64, [ref]$after)
    if ($status -ne 0) { throw "Hash after write failed: $status" }

    $status = [MemoryProbe]::Write([uint32]$address, $original)
    if ($status -ne 0) { throw "Restore failed: $status" }
    $restored = New-Object byte[] 64
    $status = [MemoryProbe]::Read([uint32]$address, $restored)
    if ($status -ne 0) { throw "Restore read failed: $status" }
    $restoredMatch = $true
    for ($i = 0; $i -lt $original.Length; $i++) {
        if ($restored[$i] -ne $original[$i]) { $restoredMatch = $false; break }
    }

    "address=0x{0:X8} readback_match={1} hash_before=0x{2:X8} hash_after=0x{3:X8} hash_changed={4} restored={5}" -f `
        $address, $match, $before, $after, ($before -ne $after), $restoredMatch

    # Out-of-range requests must fail cleanly.
    $bad = New-Object byte[] 4
    $badStatus = [MemoryProbe]::Read([uint32]($size - 2), $bad)
    "out_of_range_status=$badStatus"

    if (-not $match -or $before -eq $after -or -not $restoredMatch -or $badStatus -ne -2) {
        throw 'Memory ABI verification failed.'
    }
    'RESULT: PASS'
}
finally {
    [MemoryProbe]::Stop()
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and [MemoryProbe]::Running() -ne 0) {
        Start-Sleep -Milliseconds 200
    }
    [void][MemoryProbe]::Join()
}
