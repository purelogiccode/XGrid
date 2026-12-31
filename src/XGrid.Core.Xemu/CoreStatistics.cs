using System.Globalization;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// A snapshot of the running core's frame and NV2A counters. The shell reads
/// it for diagnostics; no picture data crosses the control channel.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct CoreStatistics
{
    /// <summary>Guest flips since the machine started.</summary>
    public ulong FrameCount;

    /// <summary>Guest flips per second, as measured by the core.</summary>
    public uint FrameRate;

    /// <summary>Duration of the last guest frame in microseconds.</summary>
    public uint FrameTimeMicroseconds;

    /// <summary>Draw calls submitted in the last guest frame.</summary>
    public uint DrawCalls;

    /// <summary>Emulated VRAM size in bytes.</summary>
    public uint VramBytes;

    /// <summary>Running XBE title ID, or zero when it is not known yet.</summary>
    public uint TitleId;

    /// <summary>Reserved for a later layout revision; always zero.</summary>
    public uint Reserved;

    /// <summary>Audio output mode: 0 none, 1 WASAPI shared, 2 WASAPI exclusive, 3 WASAPI silent, 4 SDL.</summary>
    public uint AudioMode;

    /// <summary>Audio render buffer size in frames.</summary>
    public uint AudioBufferFrames;

    /// <summary>Audio render frequency in Hz.</summary>
    public uint AudioFrequency;

    /// <summary>Frames currently queued in the audio buffer.</summary>
    public uint AudioPaddingFrames;

    /// <summary>Audio underruns since the voice opened.</summary>
    public ulong AudioUnderruns;

    /// <summary>Gets the title ID as eight uppercase hex digits, or <c>--------</c>.</summary>
    public readonly string TitleIdText => TitleId == 0
        ? "--------"
        : TitleId.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>Gets the audio mode label, or an empty string for no audio.</summary>
    public readonly string AudioModeText => AudioMode switch
    {
        1 => "shared",
        2 => "exclusive",
        3 => "silent",
        4 => "sdl",
        _ => string.Empty,
    };

    /// <summary>Gets the emulated VRAM size in MiB.</summary>
    public readonly uint VramMegabytes => VramBytes / (1024u * 1024u);
}
