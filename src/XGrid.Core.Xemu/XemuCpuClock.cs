using System;
using System.Collections.Generic;

namespace XGrid.Core.Xemu;

/// <summary>
/// CPU clock cap keys shared by both cores. The cap limits guest instruction
/// issue to the modelled Xbox CPU clock; it does not change guest timers or the
/// reported CPU frequency.
/// </summary>
public static class XemuCpuClock
{
    /// <summary>Leave guest instruction issue uncapped (host speed).</summary>
    public const string Off = "off";

    /// <summary>Cap guest instruction issue at the stock 733 MHz Xbox CPU.</summary>
    public const string Stock = "stock";

    /// <summary>Cap guest instruction issue at a 1.4 GHz modded Xbox CPU.</summary>
    public const string Boost = "boost";

    /// <summary>Gets the known clock keys, in display order.</summary>
    public static IReadOnlyList<string> Known { get; } =
    [
        Off,
        Stock,
        Boost,
    ];

    /// <summary>Returns true when the key names a supported CPU clock cap.</summary>
    /// <param name="key">Persisted or launch clock key.</param>
    /// <returns>True when the key is known.</returns>
    public static bool IsKnown(string? key)
    {
        return key is not null
               && (string.Equals(key, Off, StringComparison.Ordinal)
                   || string.Equals(key, Stock, StringComparison.Ordinal)
                   || string.Equals(key, Boost, StringComparison.Ordinal));
    }

    /// <summary>Repairs an unknown clock key to <see cref="Off"/>.</summary>
    /// <param name="key">Persisted or launch clock key.</param>
    /// <returns>A known key.</returns>
    public static string Normalize(string? key)
    {
        return IsKnown(key) ? key! : Off;
    }

    /// <summary>Returns the modelled clock in MHz, or zero when uncapped.</summary>
    /// <param name="key">Clock cap key.</param>
    /// <returns>0, 733 or 1400.</returns>
    public static int Mhz(string? key)
    {
        return key switch
        {
            Stock => 733,
            Boost => 1400,
            _ => 0,
        };
    }

    /// <summary>Returns the user-facing label for a clock key.</summary>
    /// <param name="key">Clock cap key.</param>
    /// <returns>A short label.</returns>
    public static string Label(string? key)
    {
        return key switch
        {
            Stock => "Stock Xbox (733 MHz)",
            Boost => "1.4 GHz (modded)",
            _ => "Off (uncapped)",
        };
    }
}
