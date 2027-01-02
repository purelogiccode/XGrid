using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// One curated recommendation for the best emulation core on a title.
/// </summary>
/// <param name="TitleId">XBE certificate title id.</param>
/// <param name="Title">Display name used to keep the list readable.</param>
/// <param name="Core">Recommended core id: <c>xgrid</c> or <c>xbased</c>.</param>
/// <param name="Reason">Short explanation shown beside the suggestion.</param>
public sealed record CoreRecommendation(uint TitleId, string Title, string Core, string Reason)
{
    /// <summary>Gets a value indicating whether the entry recommends HLE.</summary>
    public bool RecommendsSecondary =>
        string.Equals(Core, CoreCapabilities.CoreXBased, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the user-facing label for the recommended core.</summary>
    public string CoreLabel => RecommendsSecondary
        ? EmulatorSettings.HleCoreLabel
        : EmulatorSettings.LleCoreLabel;
}

/// <summary>
/// Curated map from XBE title id to the core that works best for that title.
/// An entry is added only after the title has been checked on both cores and
/// the reason is recorded. Recommendations are suggestions only; they never
/// override a per-title Core value or the global Settings core selection.
/// </summary>
public static class CoreRecommendationCatalog
{
    /// <summary>Gets the curated entries, in no particular order.</summary>
    public static IReadOnlyList<CoreRecommendation> Entries { get; } =
    [
        new(
            0x54540086u,
            "Grand Theft Auto: San Andreas (Europe)",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the Rockstar North logo and startup; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x545400A5u,
            "Grand Theft Auto: San Andreas (Germany, Rev 1)",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the Rockstar North logo and startup; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x4D57000Du,
            "Gravity Games Bike: Street Vert Dirt",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the intro and gameplay; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x4D53000Bu,
            "NBA Inside Drive 2004 (Beta)",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the Bink, legal and team-logo intro after the xbdm import fix; the LLE (Low Level Emulation Core) stays black in the render sweep. The beta still stops at its own 64 MiB XBE limit."),
        new(
            0x4D53004Du,
            "NFL Fever 2004",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the NFL intro at ~56 fps after the SyncSets volume-info quirk; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x534300FDu,
            "Tomb Raider: Legend",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the title screen; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x56560011u,
            "Mace Griffin: Bounty Hunter (Europe)",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders a game frame; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x43430007u,
            "Marvel vs. Capcom 2: New Age of Heroes",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the title screen; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x5553001Du,
            "Prince of Persia: The Sands of Time (Europe)",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders a game frame; the LLE (Low Level Emulation Core) stays black in the render sweep."),
        new(
            0x41540003u,
            "Pro Fishing Challenge",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the ATLUS logo and game frame; the LLE (Low Level Emulation Core) only produces corrupt stripes."),
        new(
            0xFFD00001u,
            "Test Equipment Boot Loader Utility",
            CoreCapabilities.CoreXBased,
            "HLE (High Level Emulation Core) renders the utility screen; the LLE (Low Level Emulation Core) stays black in the render sweep."),
    ];

    /// <summary>Finds the suggestion for one title id.</summary>
    /// <param name="titleId">XBE certificate title id, or 0 when unknown.</param>
    /// <returns>The curated recommendation, or null when the title has none.</returns>
    public static CoreRecommendation? Find(uint titleId)
    {
        return Find(Entries, titleId);
    }

    /// <summary>Finds a suggestion in a supplied catalog list.</summary>
    /// <param name="entries">Catalog entries to search.</param>
    /// <param name="titleId">XBE certificate title id, or 0 when unknown.</param>
    /// <returns>The matching recommendation, or null.</returns>
    internal static CoreRecommendation? Find(IReadOnlyList<CoreRecommendation> entries, uint titleId)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (titleId == 0)
        {
            return null;
        }

        for (int index = 0; index < entries.Count; index++)
        {
            if (entries[index].TitleId == titleId)
            {
                return entries[index];
            }
        }

        return null;
    }
}
