using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Playback control for a separate core process. The commands travel over the
/// local control channel; the core applies them on its own main loop.
/// </summary>
internal sealed class RemotePlayback : ICorePlayback
{
    private readonly CoreControlClient _client;
    private int _speed = 1;
    private long _nextSpeedQuery;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemotePlayback(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public bool TrySetPaused(bool paused, out string problem)
    {
        ControlResponse response = _client.Send(paused ? "PAUSE 1" : "PAUSE 0");
        return Describe(response, "pause", out problem);
    }

    /// <inheritdoc />
    public bool TryStepFrame(out string problem)
    {
        ControlResponse response = _client.Send("STEP");
        problem = response.Ok
            ? string.Empty
            : response.Status switch
            {
                -1 => "The core control channel is not ready.",
                -2 => "Pause the emulator before stepping.",
                -3 => "The emulator is still stepping.",
                _ => response.Problem,
            };
        return response.Ok;
    }

    /// <inheritdoc />
    public bool TrySetSpeed(int multiplier, out string problem)
    {
        ControlResponse response = _client.Send(
            "SPEED " + multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (response.Ok)
        {
            _speed = multiplier;
        }

        return Describe(response, "speed", out problem);
    }

    /// <inheritdoc />
    public bool TryToggleFullscreen(out string problem)
    {
        ControlResponse response = _client.Send("WINDOW FULLSCREEN 0");
        return Describe(response, "fullscreen", out problem);
    }

    /// <inheritdoc />
    public bool TrySetFullscreenExclusive(bool exclusive, out string problem)
    {
        ControlResponse response = _client.Send(
            "WINDOW EXCLUSIVE " + (exclusive ? "1" : "0"));
        return Describe(response, "fullscreen mode", out problem);
    }

    /// <inheritdoc />
    public int SpeedMultiplier
    {
        get
        {
            long now = Environment.TickCount64;
            if (now >= _nextSpeedQuery)
            {
                _nextSpeedQuery = now + 250;
                if (_client.TryGetInt("SPEED", out int speed, out _) && speed is >= 1 and <= 8)
                {
                    _speed = speed;
                }
            }

            return _speed;
        }
    }

    private static bool Describe(ControlResponse response, string operation, out string problem)
    {
        problem = response.Ok
            ? string.Empty
            : response.Status == -1
                ? "The core control channel is not ready."
                : response.Status == -2
                    ? $"The emulator refused the {operation} request."
                    : response.Problem;
        return response.Ok;
    }
}
