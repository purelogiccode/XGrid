using System;
using System.Globalization;

namespace XGrid.Core.Xemu;

/// <summary>
/// Video recording for the separate core process. The core captures its own
/// picture; this type sends only paths and options over the local control
/// channel.
/// </summary>
internal sealed class RemoteRecorder : ICoreRecorder
{
    private readonly CoreControlClient _client;
    private string _extension = "avi";

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteRecorder(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public string FileExtension
    {
        get
        {
            if (_client.TryGetString("RECORD EXTENSION", out string extension, out _)
                && extension.Length > 0)
            {
                _extension = extension;
            }

            return _extension;
        }
    }

    /// <inheritdoc />
    public bool IsRecording =>
        _client.TryGetInt("RECORD STATUS", out int active, out _) && active == 1;

    /// <inheritdoc />
    /// <remarks>
    /// A closed or not-yet-open control channel is a session lifecycle state,
    /// not a recording failure. The core liveness poll reports an unexpected
    /// exit; returning the channel problem here would surface a bogus
    /// "recording stopped" warning during startup and shutdown.
    /// </remarks>
    public string Error =>
        _client.TryGetString("RECORD ERROR", out string error, out _)
            ? error
            : string.Empty;

    /// <inheritdoc />
    public string ActiveEncoder =>
        _client.TryGetString("RECORD ENCODER", out string encoder, out _)
        && encoder.Length > 0
            ? encoder
            : "none";

    /// <inheritdoc />
    public bool TryStart(
        string path,
        int fps,
        int quality,
        string encoderPreference,
        out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (fps is < 1 or > 120 || quality is < 1 or > 100)
        {
            problem = "Recording supports 1 to 120 frames per second and quality 1 to 100.";
            return false;
        }

        if (!RecordingEncoders.IsKnown(encoderPreference))
        {
            problem = "Unknown recording encoder preference.";
            return false;
        }

        return Describe(
            _client.Send(
                "RECORD START " + CoreControlClient.Encode(path) + " "
                + fps.ToString(CultureInfo.InvariantCulture) + " "
                + quality.ToString(CultureInfo.InvariantCulture) + " "
                + RecordingEncoders.ToWireToken(encoderPreference)),
            "recording",
            out problem);
    }

    /// <inheritdoc />
    public void Stop()
    {
        _ = _client.Send("RECORD STOP");
    }

    private static bool Describe(ControlResponse response, string operation, out string problem)
    {
        if (response.Ok)
        {
            problem = string.Empty;
            return true;
        }

        problem = response.Status == -1
            ? "The core control channel is not ready."
            : response.Status == -2
                ? $"The emulator refused the {operation} request."
                : response.Problem;
        return false;
    }
}
