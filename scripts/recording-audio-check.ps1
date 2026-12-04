# Recording audio acceptance check.
#
# Starts the in-process core, records a short video through the ABI, and
# verifies that the file has a 48 kHz stereo PCM audio track aligned with the
# video. Works for the x264 MP4 build and the MJPEG AVI fallback.
# Needs the built core, development firmware, a bootable disc and ffprobe.
#
# Usage:
#   pwsh -File scripts/recording-audio-check.ps1 -Disc 'D:\Games\Halo.iso'
param(
    [string]$Disc = 'data/test-samples/corpus/hello.iso',
    [string]$Firmware = 'data/xemu',
    [int]$Seconds = 5
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'xemu/dist'
$fw = if ([System.IO.Path]::IsPathRooted($Firmware)) { $Firmware } else { Join-Path $root $Firmware }
$discPath = if ([System.IO.Path]::IsPathRooted($Disc)) { $Disc } else { Join-Path $root $Disc }
$dir = Join-Path $root 'wt-data/recording-audio'
New-Item -ItemType Directory -Force $dir | Out-Null
Remove-Item (Join-Path $dir 'audio-check.mp4'), (Join-Path $dir 'audio-check.avi') `
    -Force -ErrorAction SilentlyContinue

foreach ($required in @(
        (Join-Path $fw 'mcpx_1.0.bin'),
        (Join-Path $fw 'Complex_4627.bin'),
        (Join-Path $fw 'eeprom.bin'),
        (Join-Path $fw 'xbox_hdd.qcow2'),
        $discPath)) {
    if (-not (Test-Path $required)) { throw "missing $required" }
}
if (-not (Get-Command ffprobe -ErrorAction SilentlyContinue)) {
    throw 'ffprobe is required for the recording audio check'
}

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

[input.bindings]
port1 = 'keyboard'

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
public static class RecordingAudioProbe
{
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int xgrid_core_start(string config, string display, string input, IntPtr argv, int argc);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_command(ref XGridCommand command, out XGridCommandResult result);
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void xgrid_core_request_stop();
    [DllImport("xgrid_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xgrid_core_join();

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

    private static int Send(uint id, int argc, int arg0, int arg1, string text, out XGridCommandResult result)
    {
        IntPtr nativeText = IntPtr.Zero;
        try
        {
            if (text != null) nativeText = Marshal.StringToCoTaskMemUTF8(text);
            var command = new XGridCommand
            {
                Version = 1, Id = id, Argc = (uint)argc, Arg0 = arg0, Arg1 = arg1,
                Text = nativeText,
            };
            return xgrid_core_command(ref command, out result);
        }
        finally
        {
            if (nativeText != IntPtr.Zero) Marshal.FreeCoTaskMem(nativeText);
        }
    }

    public static int Start(string config) { return xgrid_core_start(config, "Local\\XGridRecordingAudioCheck", null, IntPtr.Zero, 0); }
    public static int RecordStart(string path) {
        int status = Send(70, 2, 30, 80, path, out XGridCommandResult result);
        return status == 0 ? result.Value : -1;
    }
    public static void RecordStop() { _ = Send(71, 0, 0, 0, null, out XGridCommandResult _); }
    public static void Stop() { xgrid_core_request_stop(); }
    public static int Join() { return xgrid_core_join(); }
    public static string Error() {
        int status = Send(73, 0, 0, 0, null, out XGridCommandResult result);
        return status == 0 && result.Text != IntPtr.Zero
            ? Marshal.PtrToStringUTF8(result.Text) : string.Empty;
    }
    public static string Extension() {
        int status = Send(74, 0, 0, 0, null, out XGridCommandResult result);
        return status == 0 && result.Text != IntPtr.Zero
            ? Marshal.PtrToStringUTF8(result.Text) : string.Empty;
    }
}
'@
Add-Type -TypeDefinition $code

$env:PATH = "$dist;$env:PATH"
$extension = [RecordingAudioProbe]::Extension()
if ([string]::IsNullOrEmpty($extension)) { $extension = 'mp4' }
$output = Join-Path $dir "audio-check.$extension"

$start = [RecordingAudioProbe]::Start($configPath)
if ($start -ne 0) { throw "core start failed: $start" }
try {
    Start-Sleep -Seconds 8
    if ([RecordingAudioProbe]::RecordStart($output) -ne 0) {
        throw "recording start failed: $([RecordingAudioProbe]::Error())"
    }
    Start-Sleep -Seconds $Seconds
    [RecordingAudioProbe]::RecordStop()
    Start-Sleep -Seconds 2
}
finally {
    [RecordingAudioProbe]::Stop()
    Start-Sleep -Seconds 2
    [void][RecordingAudioProbe]::Join()
}

$streams = ffprobe -v error -show_entries stream=codec_type,codec_name,sample_rate,channels,duration -of json $output | ConvertFrom-Json
$format = ffprobe -v error -show_entries format=duration -of json $output | ConvertFrom-Json
$video = @($streams.streams | Where-Object codec_type -eq 'video')
$audio = @($streams.streams | Where-Object codec_type -eq 'audio')
if ($video.Count -ne 1) { throw "expected one video stream, found $($video.Count)" }
if ($audio.Count -ne 1) { throw "expected one audio stream, found $($audio.Count)" }
if ($audio[0].codec_name -ne 'pcm_s16le') { throw "unexpected audio codec $($audio[0].codec_name)" }
if ([int]$audio[0].sample_rate -ne 48000) { throw "unexpected sample rate $($audio[0].sample_rate)" }
if ([int]$audio[0].channels -ne 2) { throw "unexpected channel count $($audio[0].channels)" }

$videoDuration = [double]$video[0].duration
# AVI PCM streams report no per-stream duration; the container duration covers
# the interleaved audio and video chunks.
$audioDurationText = [string]$audio[0].duration
$audioDuration = if ([string]::IsNullOrEmpty($audioDurationText) -or
    $audioDurationText -eq 'N/A') {
    [double]$format.format.duration
} else {
    [double]$audioDurationText
}
if ([Math]::Abs($videoDuration - $audioDuration) -gt 0.2) {
    throw "A/V duration mismatch: video=$videoDuration audio=$audioDuration"
}

"RECORDING AUDIO OK: $([IO.Path]::GetFileName($output)) video=$videoDuration s audio=$audioDuration s codec=$($audio[0].codec_name) rate=$($audio[0].sample_rate) channels=$($audio[0].channels)"
