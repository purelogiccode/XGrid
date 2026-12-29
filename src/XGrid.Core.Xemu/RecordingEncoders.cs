using System.Collections.Generic;

namespace XGrid.Core.Xemu;

/// <summary>
/// Recording encoder preference tokens shared with the core's <c>RECORD START</c>
/// command. The names match the core parser case-insensitively.
/// </summary>
public static class RecordingEncoders
{
    /// <summary>Probes hardware encoders, then falls back to software.</summary>
    public const string Auto = "auto";

    /// <summary>Uses any available hardware encoder, then software.</summary>
    public const string Hardware = "hardware";

    /// <summary>Forces the x264 software H.264 encoder.</summary>
    public const string Software = "software";

    /// <summary>Tries NVIDIA NVENC, then software.</summary>
    public const string Nvenc = "nvenc";

    /// <summary>Tries AMD AMF, then software.</summary>
    public const string Amf = "amf";

    /// <summary>Tries Intel Quick Sync (oneVPL/QSV), then software.</summary>
    public const string Qsv = "qsv";

    /// <summary>Tries Apple VideoToolbox, then software.</summary>
    public const string VideoToolbox = "videotoolbox";

    /// <summary>Probes hardware AV1 encoders, then software H.264.</summary>
    public const string Av1 = "av1";

    /// <summary>Gets the selectable encoder preference tokens in display order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Auto,
        Hardware,
        Software,
        Nvenc,
        Amf,
        Qsv,
        VideoToolbox,
        Av1,
    ];

    /// <summary>Canonicalizes one encoder preference token.</summary>
    /// <param name="value">Stored or user-supplied token.</param>
    /// <returns>A canonical token, or <see cref="Auto"/> when unknown.</returns>
    public static string Normalize(string? value)
    {
        string token = (value ?? string.Empty).Trim().ToLowerInvariant();
        return token switch
        {
            Hardware => Hardware,
            Software or "x264" => Software,
            Nvenc => Nvenc,
            Amf => Amf,
            Qsv => Qsv,
            VideoToolbox => VideoToolbox,
            Av1 => Av1,
            _ => Auto,
        };
    }

    /// <summary>Returns whether a token names a supported encoder preference.</summary>
    /// <param name="value">Candidate token.</param>
    /// <returns>True for a known preference, including the legacy <c>x264</c> alias.</returns>
    public static bool IsKnown(string? value)
    {
        string token = (value ?? string.Empty).Trim().ToLowerInvariant();
        return token is Auto or Hardware or Software or "x264" or Nvenc or Amf or Qsv
            or VideoToolbox or Av1;
    }

    /// <summary>Returns the canonical token to send over the control channel.</summary>
    /// <param name="value">Stored or user-supplied token.</param>
    /// <returns>A canonical token.</returns>
    public static string ToWireToken(string? value)
    {
        return Normalize(value);
    }
}
