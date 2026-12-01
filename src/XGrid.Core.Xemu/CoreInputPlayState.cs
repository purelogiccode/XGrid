namespace XGrid.Core.Xemu;

/// <summary>The core's input-replay state.</summary>
public enum CoreInputPlayState
{
    /// <summary>No input replay is active.</summary>
    Idle = 0,

    /// <summary>Recorded samples are being applied.</summary>
    Playing = 1,

    /// <summary>The last sample is held until playback is stopped.</summary>
    Finished = 2,
}
