namespace XGrid.Core.Xemu;

/// <summary>
/// Core-side input recording and replay. The core samples the four-pad XGDI
/// stream it reads and replays the samples at the same QEMU virtual times; the
/// shell only chooses the file and asks for start or stop.
/// </summary>
public interface ICoreInputRecording
{
    /// <summary>Gets a value indicating whether a recording is active.</summary>
    bool IsRecording { get; }

    /// <summary>
    /// Gets a value indicating whether replay is active, including the final
    /// sample that is held until playback is stopped.
    /// </summary>
    bool IsPlaying { get; }

    /// <summary>Gets a value indicating whether replay reached the last sample.</summary>
    bool IsFinished { get; }

    /// <summary>Gets the last recording or replay error, or an empty string.</summary>
    string Error { get; }

    /// <summary>Starts recording the core's input stream to a file.</summary>
    /// <param name="path">Destination <c>.xgin</c> file.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core started recording.</returns>
    bool TryStartRecording(string path, out string problem);

    /// <summary>Stops and finalizes the active input recording.</summary>
    void StopRecording();

    /// <summary>Starts replaying an input file.</summary>
    /// <param name="path">Input recording written by the core.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core started replaying.</returns>
    bool TryStartPlayback(string path, out string problem);

    /// <summary>Stops the active input replay.</summary>
    void StopPlayback();
}
