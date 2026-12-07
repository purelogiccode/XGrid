using System;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Core-side video recording options. The core encodes and stores the frames;
/// these values only select its rate and quality.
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

    /// <summary>Gets or sets the recording frame rate.</summary>
    public int Fps { get; set; } = DefaultFps;

    /// <summary>Gets or sets the video quality used for recordings.</summary>
    public int Quality { get; set; } = DefaultQuality;

    /// <summary>Creates an independent copy of these options.</summary>
    public RecordingSettings Clone()
    {
        return new RecordingSettings
        {
            Fps = Fps,
            Quality = Quality,
        };
    }

    /// <summary>Clamps values loaded from disk.</summary>
    public void Normalize()
    {
        Fps = Math.Clamp(Fps, MinimumFps, MaximumFps);
        Quality = Math.Clamp(Quality, MinimumQuality, MaximumQuality);
    }
}
