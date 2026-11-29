using System;
using System.Collections.Generic;

namespace XGrid.Core.Xemu;

/// <summary>
/// The presentation filters the core implements in its final blit shader. The
/// shell only selects one; it never processes picture pixels.
/// </summary>
public static class XemuPresentationFilter
{
    /// <summary>Filter key: nearest-neighbour, the sharpest and cheapest.</summary>
    public const string Nearest = "nearest";

    /// <summary>Filter key: bilinear upscale.</summary>
    public const string Bilinear = "bilinear";

    /// <summary>Filter key: nearest plus a scanline mask.</summary>
    public const string Scanline = "scanline";

    /// <summary>Filter key: smooth CRT beam and aperture-grille mask.</summary>
    public const string Crt = "crt";

    /// <summary>Filter key: crisp source-pixel transitions with bilinear smoothing.</summary>
    public const string SharpBilinear = "sharp-bilinear";

    /// <summary>Filter key: CRT beam/grille plus tube curvature and vignette.</summary>
    public const string CrtCurved = "crt-curved";

    /// <summary>Filter key: four-tap Catmull-Rom bicubic scaling.</summary>
    public const string Bicubic = "bicubic";

    /// <summary>Filter key: four-tap Lanczos-2 scaling.</summary>
    public const string Lanczos = "lanczos";

    /// <summary>Gets the selectable filters, in display order.</summary>
    public static IReadOnlyList<(string Key, string Label)> All { get; } =
    [
        (Nearest, "Nearest (sharp)"),
        (Bilinear, "Bilinear (smooth)"),
        (Scanline, "Scanlines"),
        (Crt, "CRT mask"),
        (SharpBilinear, "Sharp bilinear"),
        (CrtCurved, "CRT curved"),
        (Bicubic, "Bicubic (smooth)"),
        (Lanczos, "Lanczos (crisp)"),
    ];

    /// <summary>Repairs a filter key loaded from settings.</summary>
    /// <param name="key">Persisted key.</param>
    /// <returns>A key this build implements.</returns>
    public static string Normalize(string? key)
    {
        foreach ((string candidate, _) in All)
        {
            if (string.Equals(candidate, key, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return Nearest;
    }

    /// <summary>
    /// Maps a filter key to the value the core's ABI expects.
    /// </summary>
    /// <param name="key">Filter key.</param>
    /// <returns>The core value, or -1 for an unknown key.</returns>
    public static int ToCoreValue(string? key)
    {
        return NormalizeOrUnknown(key) switch
        {
            Nearest => 0,
            Bilinear => 1,
            Scanline => 2,
            Crt => 3,
            SharpBilinear => 4,
            CrtCurved => 5,
            Bicubic => 6,
            Lanczos => 7,
            _ => -1,
        };
    }

    private static string NormalizeOrUnknown(string? key)
    {
        foreach ((string candidate, _) in All)
        {
            if (string.Equals(candidate, key, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return string.Empty;
    }
}
