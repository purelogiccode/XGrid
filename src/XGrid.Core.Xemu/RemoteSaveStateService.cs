using System;
using System.Collections.Generic;

namespace XGrid.Core.Xemu;

/// <summary>
/// Save states for the separate core process. The core still owns the QEMU
/// snapshot store and performs the save/load on its main loop; this service
/// only sends the request and polls the protocol status.
/// </summary>
internal sealed class RemoteSaveStateService : ISaveStateService, ISaveStateDetails
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteSaveStateService(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public XemuSaveStateStatus Status
    {
        get
        {
            if (!_client.TryGetInt("SNAPSHOT STATUS", out int status, out _))
            {
                return XemuSaveStateStatus.Failed;
            }

            return Enum.IsDefined(typeof(XemuSaveStateStatus), status)
                ? (XemuSaveStateStatus)status
                : XemuSaveStateStatus.Failed;
        }
    }

    /// <inheritdoc />
    public string Error
    {
        get
        {
            return _client.TryGetString("SNAPSHOT ERROR", out string error, out string problem)
                ? error
                : problem;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Names
    {
        get
        {
            if (!_client.TryGetInt("SNAPSHOT COUNT", out int count, out _) || count <= 0)
            {
                return Array.Empty<string>();
            }

            var names = new List<string>(count);
            for (int index = 0; index < count; index++)
            {
                if (_client.TryGetString("SNAPSHOT NAME " + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        out string name,
                        out _))
                {
                    names.Add(name);
                }
            }

            return names;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SaveStateSnapshot> Snapshots
    {
        get
        {
            if (!_client.TryGetInt("SNAPSHOT COUNT", out int count, out _) || count <= 0)
            {
                return Array.Empty<SaveStateSnapshot>();
            }

            var snapshots = new List<SaveStateSnapshot>(count);
            for (int index = 0; index < count; index++)
            {
                string query = "SNAPSHOT NAME " + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!_client.TryGetString(query, out string name, out _))
                {
                    continue;
                }

                long bytes = 0;
                string sizeQuery = "SNAPSHOT SIZE " + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (_client.TryGetInt(sizeQuery, out int size, out _) && size > 0)
                {
                    bytes = size;
                }

                snapshots.Add(new SaveStateSnapshot(name, bytes));
            }

            return snapshots;
        }
    }

    /// <inheritdoc />
    public bool TrySave(string name, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Describe(_client.Send("SNAPSHOT SAVE " + CoreControlClient.Encode(name)), out problem);
    }

    /// <inheritdoc />
    public bool TryLoad(string name, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Describe(_client.Send("SNAPSHOT LOAD " + CoreControlClient.Encode(name)), out problem);
    }

    /// <inheritdoc />
    public bool TryDelete(string name, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Describe(_client.Send("SNAPSHOT DELETE " + CoreControlClient.Encode(name)), out problem);
    }

    /// <inheritdoc />
    public bool TryRefresh(out string problem)
    {
        return Describe(_client.Send("SNAPSHOT REFRESH"), out problem);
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
                -2 => "The save-state name is invalid.",
                -3 => "The emulator is still working on the previous save state.",
                _ => response.Problem,
            };
        return false;
    }
}
