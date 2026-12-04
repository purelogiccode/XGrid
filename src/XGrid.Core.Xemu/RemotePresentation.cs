using System;
using System.Globalization;

namespace XGrid.Core.Xemu;

/// <summary>
/// Live presentation settings for a separate core process. Filters, colour,
/// geometry and pacing are applied by the core's render loop; only the values
/// travel over the local control channel.
/// </summary>
internal sealed class RemotePresentation
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemotePresentation(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <summary>Selects the core-side presentation filter.</summary>
    public bool TrySetFilter(string filter)
    {
        int value = XemuPresentationFilter.ToCoreValue(filter);
        return value >= 0 && Send("DISPLAY FILTER " + Number(value));
    }

    /// <summary>Turns the core-drawn frame-rate overlay on or off.</summary>
    public bool TrySetFpsOverlay(bool enabled)
    {
        return Send("DISPLAY OVERLAY " + (enabled ? "1" : "0"));
    }

    /// <summary>Turns the core-drawn diagnostics overlay on or off.</summary>
    public bool TrySetDiagnosticOverlay(bool enabled)
    {
        return Send("DISPLAY DIAGNOSTIC " + (enabled ? "1" : "0"));
    }

    /// <summary>Caps presented frames per second; 0 is unlimited.</summary>
    public bool TrySetFrameRateLimit(int fps)
    {
        return fps is >= 0 and <= 1000 && Send("DISPLAY FPS " + Number(fps));
    }

    /// <summary>Enables or disables dropping missed presentation deadlines.</summary>
    public bool TrySetFrameSkip(bool enabled)
    {
        return Send("DISPLAY FRAMESKIP " + (enabled ? "1" : "0"));
    }

    /// <summary>Selects the final-blit colour adjustments.</summary>
    public bool TrySetColorAdjust(int brightness, int contrast, int saturation, int gamma)
    {
        return Send(
            "DISPLAY COLOR " + Number(brightness) + " " + Number(contrast) + " "
            + Number(saturation) + " " + Number(gamma));
    }

    /// <summary>Selects integer scaling and overscan cropping.</summary>
    public bool TrySetGeometry(bool integerScale, int overscan)
    {
        return overscan is >= 0 and <= 100
               && Send(
                   "DISPLAY GEOMETRY " + (integerScale ? "1" : "0") + " "
                   + Number(overscan));
    }

    private bool Send(string line)
    {
        return _client.Send(line).Ok;
    }

    private static string Number(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
