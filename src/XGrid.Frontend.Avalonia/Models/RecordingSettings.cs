using System;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Core-side video recording and instant-replay options. The core encodes and
/// stores the frames; these values only select its rate, quality and history.
/// </summary>
public sealed class RecordingSettings
{
    /// <summary>Default frame rate for recordings and the replay ring.</summary>
    public const int DefaultFps = 60;

    /// <summary>Default video quality for recordings and the replay ring.</summary>
    public const int DefaultQuality = 80;

    /// <summary>Default seconds of history kept by instant replay.</summary>
    public const int DefaultReplaySeconds = 30;

    /// <summary>Lowest frame rate the core accepts.</summary>
    public const int MinimumFps = 1;

    /// <summary>Highest frame rate the core accepts.</summary>
    public const int MaximumFps = 120;

    /// <summary>Lowest video quality the core accepts.</summary>
    public const int MinimumQuality = 1;

    /// <summary>Highest video quality the core accepts.</summary>
    public const int MaximumQuality = 100;

    /// <summary>Lowest replay length the core accepts.</summary>
    public const int MinimumReplaySeconds = 1;

    /// <summary>Highest replay length the core accepts.</summary>
    public const int MaximumReplaySeconds = 120;

    /// <summary>
    /// Gets or sets a value indicating whether the core keeps the instant
    /// replay ring collecting while a machine runs.
    /// </summary>
    public bool InstantReplay { get; set; } = true;

    /// <summary>Gets or sets the recording and replay frame rate.</summary>
    public int Fps { get; set; } = DefaultFps;

    /// <summary>Gets or sets the video quality used for recordings and replay.</summary>
    public int Quality { get; set; } = DefaultQuality;

    /// <summary>Gets or sets the seconds of history kept by instant replay.</summary>
    public int ReplaySeconds { get; set; } = DefaultReplaySeconds;

    /// <summary>Creates an independent copy of these options.</summary>
    public RecordingSettings Clone()
    {
        return new RecordingSettings
        {
            InstantReplay = InstantReplay,
            Fps = Fps,
            Quality = Quality,
            ReplaySeconds = ReplaySeconds,
        };
    }

    /// <summary>Clamps values loaded from disk.</summary>
    public void Normalize()
    {
        Fps = Math.Clamp(Fps, MinimumFps, MaximumFps);
        Quality = Math.Clamp(Quality, MinimumQuality, MaximumQuality);
        ReplaySeconds = Math.Clamp(ReplaySeconds, MinimumReplaySeconds, MaximumReplaySeconds);
    }
}
