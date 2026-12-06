using System;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Resolves the configured HDR paper-white value. Automatic follows the
/// desktop's Windows SDR white level, then the 200-nit default.
/// </summary>
internal static class HdrPaperWhite
{
    internal const int FallbackNits = 200;

    /// <summary>Resolves the paper-white value used by the core launch.</summary>
    /// <param name="configuredNits">User setting, or <see cref="GraphicsSettings.HdrPaperWhiteAuto"/>.</param>
    /// <param name="displaySdrWhiteNits">Desktop SDR white level, or null when unavailable.</param>
    /// <returns>A value in the core's 100-1000 nit range.</returns>
    internal static int Resolve(int configuredNits, int? displaySdrWhiteNits)
    {
        int nits = configuredNits > 0
            ? configuredNits
            : displaySdrWhiteNits ?? FallbackNits;
        return Math.Clamp(nits, 100, 1000);
    }
}
