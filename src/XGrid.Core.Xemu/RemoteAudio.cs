using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Host audio control for a separate core process. QEMU builds its audio
/// backend once, so a backend or device change is recorded for the next launch
/// and the core reports that; the running WASAPI endpoint can be reopened live.
/// </summary>
internal sealed class RemoteAudio
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteAudio(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <summary>Returns the active host audio backend name, or an empty string.</summary>
    public string GetBackendName()
    {
        return _client.TryGetString("AUDIO", out string name, out _) ? name : string.Empty;
    }

    /// <summary>Records a host audio backend choice for the next launch.</summary>
    public bool TrySetBackend(string backend)
    {
        return !string.IsNullOrWhiteSpace(backend)
               && _client.Send("AUDIO BACKEND " + backend.Trim()).Ok;
    }

    /// <summary>Records a host audio device choice for the next launch.</summary>
    public bool TrySetDevice(string device)
    {
        // An empty device means "system default", which needs no core request.
        return !string.IsNullOrWhiteSpace(device)
               && _client.Send("AUDIO DEVICE " + device.Trim()).Ok;
    }

    /// <summary>Reopens the running host output endpoint.</summary>
    /// <returns>True when the core reports that the endpoint was reopened.</returns>
    public bool TryReopen()
    {
        return _client.TryGetInt("AUDIO REOPEN", out int result, out _) && result == 0;
    }
}
