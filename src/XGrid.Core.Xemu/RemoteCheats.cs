using System;
using System.Globalization;

namespace XGrid.Core.Xemu;

/// <summary>Scripted cheat upload and toggle service over the control channel.</summary>
internal sealed class RemoteCheats : ICoreCheats
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteCheats(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public bool TryClear(out string problem)
    {
        ControlResponse response = _client.Send("CHEAT CLEAR");
        problem = response.Ok ? string.Empty : response.Problem;
        return response.Ok;
    }

    /// <inheritdoc />
    public int Add(string name, bool once, bool enabled, out string problem)
    {
        ArgumentNullException.ThrowIfNull(name);
        string command = "CHEAT ADD "
                         + (enabled ? "1" : "0") + " "
                         + (once ? "1" : "0") + " "
                         + CoreControlClient.Encode(name);
        if (!_client.TryGetInt(command, out int index, out problem))
        {
            return -1;
        }

        if (index < 0)
        {
            problem = "The core could not add the scripted cheat.";
            return -1;
        }

        problem = string.Empty;
        return index;
    }

    /// <inheritdoc />
    public bool TryAddLine(int index, string line, out string problem)
    {
        ArgumentNullException.ThrowIfNull(line);
        string command = "CHEAT LINE "
                         + index.ToString(CultureInfo.InvariantCulture)
                         + " "
                         + CoreControlClient.Encode(line);
        if (!_client.TryGetString(command, out string error, out problem))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(error))
        {
            problem = error;
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public bool TrySetEnabled(int index, bool enabled, out string problem)
    {
        string command = "CHEAT SET "
                         + index.ToString(CultureInfo.InvariantCulture)
                         + " "
                         + (enabled ? "1" : "0");
        ControlResponse response = _client.Send(command);
        if (!response.Ok)
        {
            problem = response.Problem;
            return false;
        }

        // The primary core reports the toggle as a plain status while Core2
        // returns the integer result (0 or a negative error), so accept both.
        if (!string.IsNullOrEmpty(response.Payload))
        {
            if (!int.TryParse(
                    response.Payload,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int result))
            {
                problem = "The core sent an invalid integer control response.";
                return false;
            }

            if (result < 0)
            {
                problem = "The core refused the scripted cheat toggle.";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }
}
