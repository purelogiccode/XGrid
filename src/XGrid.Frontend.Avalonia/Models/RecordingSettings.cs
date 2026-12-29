using System;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Core-side video recording options. The core encodes and stores the frames;
/// these values select its rate, quality and encoder preference.
/// </summary>
public sealed class RecordingSettings
{
    /// <summary>Default frame rate for recordings.</summary>
    public const int DefaultFps = 60;

    /// <summary>Default video quality for recordings.</summary>
    public const int DefaultQuality = 80;

    /// <summary>Lowest frame rate the core accepts.</summary>
    public const int MinimumFps = 1;

    /// <summary>Highest frame rate the core accepts.</summary>
    public const int MaximumFps = 120;

    /// <summary>Lowest video quality the core accepts.</summary>
    public const int MinimumQuality = 1;

    /// <summary>Highest video quality the core accepts.</summary>
    public const int MaximumQuality = 100;

    /// <summary>Default encoder preference: probe hardware, then fall back.</summary>
    public const string DefaultEncoder = RecordingEncoders.Auto;

    /// <summary>Gets or sets the recording frame rate.</summary>
    public int Fps { get; set; } = DefaultFps;

    /// <summary>Gets or sets the video quality used for recordings.</summary>
    public int Quality { get; set; } = DefaultQuality;

    /// <summary>
    /// Gets or sets the core encoder preference: <c>auto</c>, <c>hardware</c>,
    /// <c>software</c>, <c>nvenc</c>, <c>amf</c>, <c>qsv</c>, <c>videotoolbox</c>
    /// or <c>av1</c>.
    /// </summary>
    public string Encoder { get; set; } = DefaultEncoder;

    /// <summary>Creates an independent copy of these options.</summary>
    public RecordingSettings Clone()
    {
        return new RecordingSettings
        {
            Fps = Fps,
            Quality = Quality,
            Encoder = Encoder,
        };
    }

    /// <summary>Clamps values loaded from disk and canonicalizes the encoder token.</summary>
    public void Normalize()
    {
        Fps = Math.Clamp(Fps, MinimumFps, MaximumFps);
        Quality = Math.Clamp(Quality, MinimumQuality, MaximumQuality);
        Encoder = RecordingEncoders.Normalize(Encoder);
    }
}
