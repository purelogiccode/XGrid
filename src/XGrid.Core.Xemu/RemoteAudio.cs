using System;
using System.Globalization;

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
    /// <param name="device">Backend device name; empty selects the system default.</param>
    public bool TrySetDevice(string device)
    {
        string trimmed = string.IsNullOrWhiteSpace(device) ? string.Empty : device.Trim();
        string command = trimmed.Length == 0 ? "AUDIO DEVICE" : "AUDIO DEVICE " + trimmed;
        return _client.Send(command).Ok;
    }

    /// <summary>Reopens the running host output endpoint.</summary>
    /// <returns>True when the core reports that the endpoint was reopened.</returns>
    public bool TryReopen()
    {
        return _client.TryGetInt("AUDIO REOPEN", out int result, out _) && result == 0;
    }

    /// <summary>Sets the running host output volume.</summary>
    /// <param name="volume">Output gain from 0 to 1.</param>
    /// <returns>True when the core accepted the volume.</returns>
    public bool TrySetVolume(double volume)
    {
        if (!double.IsFinite(volume) || volume < 0.0 || volume > 1.0)
        {
            return false;
        }

        return _client.Send(
            "AUDIO VOLUME " + volume.ToString("0.###", CultureInfo.InvariantCulture)).Ok;
    }
}
