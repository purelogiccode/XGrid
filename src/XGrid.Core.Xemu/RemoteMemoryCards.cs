using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Memory units for a separate core process. The commands travel over the local
/// control channel and run on the core's own main loop; this type maps the
/// protocol replies into the same vocabulary as the in-process ABI.
/// </summary>
internal sealed class RemoteMemoryCards : ICoreMemoryCards
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteMemoryCards(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public XemuMemoryCardStatus Status
    {
        get
        {
            if (!_client.TryGetInt("XMU STATUS", out int status, out _))
            {
                return XemuMemoryCardStatus.Failed;
            }

            return Enum.IsDefined(typeof(XemuMemoryCardStatus), status)
                ? (XemuMemoryCardStatus)status
                : XemuMemoryCardStatus.Failed;
        }
    }

    /// <inheritdoc />
    public string Error
    {
        get
        {
            return _client.TryGetString("XMU ERROR", out string error, out string problem)
                ? error
                : problem;
        }
    }

    /// <inheritdoc />
    public bool IsAttached(int player, int slot)
    {
        return _client.TryGetInt(
                   "XMU ATTACHED " + Slot(player, slot),
                   out int attached,
                   out _)
               && attached == 1;
    }

    /// <inheritdoc />
    public string GetPath(int player, int slot)
    {
        return _client.TryGetString(
                   "XMU PATH " + Slot(player, slot),
                   out string path,
                   out _)
            ? path
            : string.Empty;
    }

    /// <inheritdoc />
    public bool TryAttach(int player, int slot, string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(
            _client.Send(
                "XMU ATTACH " + Slot(player, slot) + ":" + CoreControlClient.Encode(path)),
            out problem);
    }

    /// <inheritdoc />
    public bool TryDetach(int player, int slot, out string problem)
    {
        return Describe(_client.Send("XMU DETACH " + Slot(player, slot)), out problem);
    }

    private static string Slot(int player, int slot)
    {
        return player.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + ":"
            + slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
                -2 => "That memory-card image cannot be used.",
                -3 => "A memory-card change is still in progress.",
                _ => response.Problem,
            };
        return false;
    }
}
