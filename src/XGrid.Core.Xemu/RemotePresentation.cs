using System;
using System.Globalization;
using System.Text;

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

    /// <summary>Turns the core-drawn 5DO-style statistics overlay on or off.</summary>
    public bool TrySetStatsOverlay(bool enabled)
    {
        return Send("DISPLAY STATS-OVERLAY " + (enabled ? "1" : "0"));
    }

    /// <summary>Turns the core-drawn input display overlay on or off.</summary>
    public bool TrySetInputOverlay(bool enabled)
    {
        return Send("DISPLAY INPUT-OVERLAY " + (enabled ? "1" : "0"));
    }

    private static readonly string[] OverlayOptionNames =
    [
        "OVERLAY-POSITION",
        "OVERLAY-SCALE",
        "OVERLAY-OPACITY",
        "OVERLAY-DETAIL",
        "OVERLAY-INTERVAL",
        "OVERLAY-MARGIN",
    ];

    private readonly int?[] _overlayOptions = new int?[6];

    /// <summary>
    /// Changes the core-drawn overlay style. Only fields whose value changed
    /// since the last accepted request are sent.
    /// </summary>
    public bool TrySetOverlayOptions(int position, int scale, int opacity, int detail, int intervalMs, int margin)
    {
        int[] values = [position, scale, opacity, detail, intervalMs, margin];
        bool ok = true;
        for (int index = 0; index < values.Length; index++)
        {
            if (_overlayOptions[index] == values[index])
            {
                continue;
            }

            if (Send("DISPLAY " + OverlayOptionNames[index] + " " + Number(values[index])))
            {
                _overlayOptions[index] = values[index];
            }
            else
            {
                ok = false;
            }
        }

        return ok;
    }

    /// <summary>Caps presented frames per second; -1 is Auto, 0 is unlimited.</summary>
    public bool TrySetFrameRateLimit(int fps)
    {
        return fps is >= -1 and <= 1000 && Send("DISPLAY FPS " + Number(fps));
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

    /// <summary>Selects integer scaling and signed overscan.</summary>
    public bool TrySetGeometry(bool integerScale, int overscan)
    {
        return overscan is >= -20 and <= 20
               && Send(
                   "DISPLAY GEOMETRY " + (integerScale ? "1" : "0") + " "
                   + Number(overscan));
    }

    /// <summary>
    /// Selects the picture aspect ratio and fit mode. Unknown values fall back
    /// to Auto and Scale.
    /// </summary>
    public bool TrySetAspectFit(string? aspect, string? fit)
    {
        string aspectValue = (aspect ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "native" => "native",
            "4x3" or "4:3" => "4x3",
            "16x9" or "16:9" => "16x9",
            _ => "auto",
        };
        string fitValue = (fit ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "center" => "center",
            "stretch" => "stretch",
            _ => "scale",
        };
        return Send("DISPLAY ASPECT " + aspectValue + " " + fitValue);
    }

    /// <summary>Selects per-edge cropping in console pixels.</summary>
    public bool TrySetCrop(int left, int right, int top, int bottom)
    {
        return left is >= 0 and <= 96
               && right is >= 0 and <= 96
               && top is >= 0 and <= 72
               && bottom is >= 0 and <= 72
               && Send(
                   "DISPLAY CROP " + Number(left) + " " + Number(right) + " "
                   + Number(top) + " " + Number(bottom));
    }

    /// <summary>Selects host-forced anisotropic filtering.</summary>
    public bool TrySetAnisotropy(int anisotropy)
    {
        return anisotropy is 0 or 2 or 4 or 8 or 16
               && Send("DISPLAY ANISOTROPY " + Number(anisotropy));
    }

    /// <summary>Enables or disables presentation anti-aliasing.</summary>
    public bool TrySetFxaa(bool enabled)
    {
        return Send("DISPLAY FXAA " + (enabled ? "1" : "0"));
    }

    /// <summary>Selects the downsampling target.</summary>
    public bool TrySetDownsample(int factor)
    {
        return factor is 0 or 1 or 2 or 4
               && Send("DISPLAY DOWNSAMPLE " + Number(factor));
    }

    /// <summary>
    /// Selects the Vulkan swapchain presentation mode through the core's
    /// runtime settings (both cores rebuild their swapchain on the next frame).
    /// </summary>
    public bool TrySetPresentMode(string? mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("auto" or "vsync" or "mailbox" or "immediate" or "vrr"))
        {
            return false;
        }

        return Send("CONFIG SET present.mode=" + normalized);
    }

    /// <summary>
    /// Applies HDR output enablement, format, white points and tone map through
    /// the core's runtime settings. Values are validated before any request.
    /// </summary>
    public bool TrySetHdr(
        bool enabled,
        string? format,
        int paperWhiteNits,
        int peakWhiteNits,
        string? toneMap)
    {
        string formatName = string.Equals(format, "scrg", StringComparison.OrdinalIgnoreCase)
            ? "scrg"
            : "hdr10";
        string toneName = string.Equals(toneMap, "soft", StringComparison.OrdinalIgnoreCase)
            ? "soft"
            : "clip";
        if (paperWhiteNits is < 100 or > 1000
            || peakWhiteNits is < 400 or > 4000
            || peakWhiteNits < paperWhiteNits)
        {
            return false;
        }

        bool ok = true;
        if (!enabled)
        {
            ok &= Send("CONFIG SET present.hdr=0");
        }

        ok &= Send("CONFIG SET present.hdr-mode=" + formatName);
        ok &= Send("CONFIG SET present.paper-white=" + Number(paperWhiteNits));
        ok &= Send("CONFIG SET present.peak-white=" + Number(peakWhiteNits));
        ok &= Send("CONFIG SET present.tone-map=" + toneName);
        if (enabled)
        {
            ok &= Send("CONFIG SET present.hdr=1");
        }

        return ok;
    }

    /// <summary>Selects the Vulkan shader preset path, or disables it when empty.</summary>
    public bool TrySetShaderPreset(string? preset)
    {
        string path = preset?.Trim() ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(path) > 511
            || path.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            return false;
        }

        return path.Length == 0
            ? Send("DISPLAY PRESET")
            : Send("DISPLAY PRESET "
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(path)));
    }

    /// <summary>Sets the Vulkan shader preset tuning text; empty resets defaults.</summary>
    public bool TrySetShaderPresetParams(string? parameters)
    {
        string text = parameters?.Trim() ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(text) > 4095 || text.Contains('\0'))
        {
            return false;
        }

        return text.Length == 0
            ? Send("DISPLAY PRESET-PARAMS")
            : Send("DISPLAY PRESET-PARAMS "
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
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
