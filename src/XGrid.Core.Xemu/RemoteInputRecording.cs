using System;
using System.Buffers.Binary;
using System.Globalization;

namespace XGrid.Core.Xemu;

/// <summary>
/// Input recording and replay for a separate core process. The core samples
/// the four-pad XGDI stream and replays it at the original virtual times; this
/// type sends only the file path and maps the state codes.
/// </summary>
internal sealed class RemoteInputRecording : ICoreInputRecording
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteInputRecording(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public bool IsRecording =>
        _client.TryGetInt("INPUT RECORD STATE", out int active, out _) && active == 1;

    /// <inheritdoc />
    public bool IsPlaying =>
        _client.TryGetInt("INPUT PLAY STATE", out int state, out _) && state != 0;

    /// <inheritdoc />
    public bool IsFinished =>
        _client.TryGetInt("INPUT PLAY STATE", out int state, out _) && state == 2;

    /// <inheritdoc />
    /// <remarks>
    /// A closed or not-yet-open control channel is a session lifecycle state,
    /// not an input recording failure. The core liveness poll reports an
    /// unexpected exit; returning the channel problem here would surface a
    /// bogus "recording stopped" warning during startup and shutdown.
    /// </remarks>
    public string Error =>
        _client.TryGetString("INPUT ERROR", out string error, out _)
            ? error
            : string.Empty;

    /// <inheritdoc />
    public bool TryStartRecording(string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(
            _client.Send("INPUT RECORD START " + CoreControlClient.Encode(path)),
            "input recording",
            out problem);
    }

    /// <inheritdoc />
    public void StopRecording()
    {
        _ = _client.Send("INPUT RECORD STOP");
    }

    /// <inheritdoc />
    public bool TryStartPlayback(string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(
            _client.Send("INPUT PLAY START " + CoreControlClient.Encode(path)),
            "input replay",
            out problem);
    }

    /// <inheritdoc />
    public void StopPlayback()
    {
        _ = _client.Send("INPUT PLAY STOP");
    }

    /// <inheritdoc />
    public bool TryStartPlaybackUntil(
        string path,
        ulong untilFrame,
        out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ulong high = untilFrame >> 32;
        ulong low = untilFrame & 0xFFFFFFFFUL;
        string command = "INPUT PLAY UNTIL "
                         + CoreControlClient.Encode(path)
                         + " " + high.ToString(CultureInfo.InvariantCulture)
                         + " " + low.ToString(CultureInfo.InvariantCulture);
        return Describe(_client.Send(command), "input replay", out problem);
    }

    /// <inheritdoc />
    public bool TryGetInfo(out CoreInputInfo info, out string problem)
    {
        info = default;
        if (!_client.TryGetBytes("INPUT INFO", out byte[] data, out problem))
        {
            return false;
        }

        if (data.Length < 40)
        {
            problem = "The core returned an invalid input status.";
            return false;
        }

        uint playState = BinaryPrimitives.ReadUInt32LittleEndian(data);
        uint recordActive = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        ulong elapsed = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(8));
        ulong frame = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(16));
        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(24));
        ulong entries = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(32));
        info = new CoreInputInfo(
            (CoreInputPlayState)(int)playState,
            recordActive != 0,
            elapsed,
            frame,
            offset,
            entries);
        problem = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public bool TryStartRerecord(
        string playbackPath,
        string recordingPath,
        ulong replayUntilFrame,
        out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playbackPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordingPath);
        ulong high = replayUntilFrame >> 32;
        ulong low = replayUntilFrame & 0xFFFFFFFFUL;
        string command = "INPUT RERECORD START "
                         + CoreControlClient.Encode(playbackPath + "\n" + recordingPath)
                         + " " + high.ToString(CultureInfo.InvariantCulture)
                         + " " + low.ToString(CultureInfo.InvariantCulture);
        return Describe(_client.Send(command), "input rerecord", out problem);
    }

    private bool Describe(ControlResponse response, string operation, out string problem)
    {
        if (response.Ok)
        {
            problem = string.Empty;
            return true;
        }

        string error = Error;
        problem = !string.IsNullOrWhiteSpace(error)
            ? error
            : response.Status == -1
                ? "The core control channel is not ready."
                : response.Status == -2
                    ? $"The emulator refused the {operation} request."
                    : response.Problem;
        return false;
    }
}
