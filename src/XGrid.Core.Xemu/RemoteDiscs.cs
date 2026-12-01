using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Disc changes for a separate core process. The core owns the block backend
/// and tray cycle; this service sends the request over the local control
/// channel and reads the same status values as the in-process ABI.
/// </summary>
internal sealed class RemoteDiscs : ICoreDiscs
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteDiscs(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public XemuDiscStatus Status
    {
        get
        {
            if (!_client.TryGetInt("DISC STATUS", out int status, out _))
            {
                return XemuDiscStatus.Failed;
            }

            return Enum.IsDefined(typeof(XemuDiscStatus), status)
                ? (XemuDiscStatus)status
                : XemuDiscStatus.Failed;
        }
    }

    /// <inheritdoc />
    public string Error
    {
        get
        {
            return _client.TryGetString("DISC ERROR", out string error, out string problem)
                ? error
                : problem;
        }
    }

    /// <inheritdoc />
    public bool TryLoad(string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(_client.Send("DISC LOAD " + CoreControlClient.Encode(path)), out problem);
    }

    /// <inheritdoc />
    public bool TryEject(out string problem)
    {
        return Describe(_client.Send("DISC EJECT"), out problem);
    }

    private bool Describe(ControlResponse response, out string problem)
    {
        if (response.Ok)
        {
            problem = string.Empty;
            return true;
        }

        string detail = Error;
        problem = !string.IsNullOrWhiteSpace(detail)
            ? detail
            : response.Status switch
            {
                -1 => "The core control channel is not ready.",
                -2 => "That disc image path cannot be used.",
                -3 => "A disc change is still in progress.",
                _ => response.Problem,
            };
        return false;
    }
}
