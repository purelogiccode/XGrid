namespace XGrid.Core.Xemu;

/// <summary>
/// Core-side video recording and instant replay. The core captures its own
/// composed picture and writes H.264 MP4 when built with x264, or MJPEG AVI
/// otherwise; the shell only chooses a path and polls the state. No frame data
/// crosses this interface.
/// </summary>
public interface ICoreRecorder
{
    /// <summary>Gets the container extension the core writes, without a dot.</summary>
    string FileExtension { get; }

    /// <summary>Gets a value indicating whether a live recording is active.</summary>
    bool IsRecording { get; }

    /// <summary>Gets a value indicating whether the replay ring is collecting frames.</summary>
    bool IsReplayActive { get; }

    /// <summary>Gets the number of frames currently buffered for replay.</summary>
    int ReplayFrameCount { get; }

    /// <summary>Gets the last recording or replay error, or an empty string.</summary>
    string Error { get; }

    /// <summary>Starts a live core-side recording.</summary>
    /// <param name="path">Destination video path.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core accepted the request.</returns>
    bool TryStart(string path, int fps, int quality, out string problem);

    /// <summary>Stops and finalizes the live recording, if any.</summary>
    void Stop();

    /// <summary>Starts or replaces the in-memory instant-replay ring.</summary>
    /// <param name="seconds">Seconds of history to keep, 1 to 120.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core accepted the request.</returns>
    bool TryStartReplay(int seconds, int fps, int quality, out string problem);

    /// <summary>Drops the replay ring and its frames.</summary>
    void StopReplay();

    /// <summary>Writes the current replay ring using the core's container.</summary>
    /// <param name="path">Destination video path.</param>
    /// <param name="problem">Why the save failed, if it did.</param>
    /// <returns>True when the file was written.</returns>
    bool TrySaveReplay(string path, out string problem);
}
