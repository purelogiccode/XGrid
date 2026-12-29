namespace XGrid.Core.Xemu;

/// <summary>
/// Core-side video recording. The core captures its own composed picture and
/// writes H.264 MP4 when built with x264, or MJPEG AVI otherwise; the shell only
/// chooses a path and polls the state. No frame data crosses this interface.
/// </summary>
public interface ICoreRecorder
{
    /// <summary>Gets the container extension the core writes, without a dot.</summary>
    string FileExtension { get; }

    /// <summary>Gets a value indicating whether a live recording is active.</summary>
    bool IsRecording { get; }

    /// <summary>Gets the last recording error, or an empty string.</summary>
    string Error { get; }

    /// <summary>Gets the active encoder name reported by the core, or <c>none</c>.</summary>
    string ActiveEncoder { get; }

    /// <summary>Starts a live core-side recording.</summary>
    /// <param name="path">Destination video path.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    /// <param name="encoderPreference">
    /// Core encoder preference token: <c>auto</c>, <c>hardware</c>,
    /// <c>software</c>, <c>nvenc</c>, <c>amf</c>, <c>qsv</c>,
    /// <c>videotoolbox</c> or <c>av1</c>.
    /// </param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core accepted the request.</returns>
    bool TryStart(
        string path,
        int fps,
        int quality,
        string encoderPreference,
        out string problem);

    /// <summary>Stops and finalizes the live recording, if any.</summary>
    void Stop();
}
