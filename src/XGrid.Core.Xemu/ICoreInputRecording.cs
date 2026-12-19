namespace XGrid.Core.Xemu;

/// <summary>
/// Core-side input recording and replay. The core samples the four-pad XGDI
/// stream it reads and replays the samples at the same guest frames; the shell
/// only chooses the file and asks for start or stop.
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

    /// <summary>
    /// Starts a replay that pauses the machine when the guest frame is
    /// reached, for timeline scrubbing and deterministic checks.
    /// </summary>
    /// <param name="path">Input recording written by the core.</param>
    /// <param name="untilFrame">Relative guest frame to replay to.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core started the bounded replay.</returns>
    bool TryStartPlaybackUntil(
        string path,
        ulong untilFrame,
        out string problem);

    /// <summary>Reads the live input recording and replay status.</summary>
    /// <param name="info">Receives the status when the core answers.</param>
    /// <param name="problem">Why the status could not be read, if it could not.</param>
    /// <returns>True when the core returned the status.</returns>
    bool TryGetInfo(out CoreInputInfo info, out string problem);

    /// <summary>
    /// Starts a rerecord session: the core replays <paramref name="playbackPath"/>
    /// until <paramref name="replayUntilFrame"/> and then records live input to
    /// <paramref name="recordingPath"/>.
    /// </summary>
    /// <param name="playbackPath">Recording to replay first.</param>
    /// <param name="recordingPath">Destination for the new tail recording.</param>
    /// <param name="replayUntilFrame">Relative guest frame where recording takes over.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core started the rerecord session.</returns>
    bool TryStartRerecord(
        string playbackPath,
        string recordingPath,
        ulong replayUntilFrame,
        out string problem);
}
