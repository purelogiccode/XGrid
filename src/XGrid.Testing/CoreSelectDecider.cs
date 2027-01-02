using System;
using System.Globalization;

namespace XGrid.Testing;

/// <summary>The core chosen for one title and a readable explanation.</summary>
/// <param name="WinnerCore">Winning core id (<c>xgrid</c> or <c>xbased</c>), or null when unresolved.</param>
/// <param name="Status"><c>primary</c>, <c>secondary</c> or <c>unresolved</c>.</param>
/// <param name="Reason">Human-readable comparison of the two runs.</param>
internal sealed record CoreSelectDecision(string? WinnerCore, string Status, string Reason);

/// <summary>
/// Compares the two core measurements. A core is scored as
/// <c>guestFps × (1 − hitchRatio)</c>, where the hitch ratio is
/// <c>max(0, presentedP99 / presentedP50 − 1)</c> from each core's presented
/// cadence window, so more guest frames per second and fewer long-frame hitches
/// both raise the score. A core that did not produce a valid render cannot win.
/// Core2 must beat the primary score by the configured gain threshold; ties
/// and near-ties stay on the primary core.
/// </summary>
internal static class CoreSelectDecider
{
    public static double ComputeHitchRatio(double p50Ms, double p99Ms)
    {
        return p50Ms > 0 && p99Ms > 0
            ? Math.Max(0.0, (p99Ms / p50Ms) - 1.0)
            : 0.0;
    }

    public static double ComputeScore(double guestFps, double hitchRatio)
    {
        double fps = Math.Max(0, guestFps);
        double penalty = Math.Min(1.0, Math.Max(0.0, hitchRatio));
        return fps * (1.0 - penalty);
    }

    public static CoreSelectDecision Decide(
        CoreSelectRunReport? primary,
        CoreSelectRunReport? secondary,
        double minSecondaryGainPercent)
    {
        bool primaryUsable = primary is { Valid: true };
        bool secondaryUsable = secondary is { Valid: true };
        if (!primaryUsable && !secondaryUsable)
        {
            return new CoreSelectDecision(
                null,
                "unresolved",
                "Neither core produced a usable measurement: primary "
                + Describe(primary)
                + "; Core2 "
                + Describe(secondary)
                + ".");
        }

        if (primaryUsable && !secondaryUsable)
        {
            return new CoreSelectDecision(
                "xgrid",
                "primary",
                "Primary rendered; Core2 " + Describe(secondary) + ".");
        }

        if (!primaryUsable && secondaryUsable)
        {
            return new CoreSelectDecision(
                "xbased",
                "secondary",
                "Core2 rendered; primary " + Describe(primary) + ".");
        }

        CoreSelectRunReport primaryRun = primary!;
        CoreSelectRunReport secondaryRun = secondary!;
        double primaryScore = primaryRun.Score;
        double secondaryScore = secondaryRun.Score;
        double threshold = Math.Max(0, minSecondaryGainPercent);
        double required = primaryScore * (1.0 + (threshold / 100.0));

        if (secondaryScore > required)
        {
            double gain = primaryScore > 0
                ? ((secondaryScore - primaryScore) / primaryScore) * 100.0
                : 100.0;
            return new CoreSelectDecision(
                "xbased",
                "secondary",
                "Core2 wins: score "
                + Format(secondaryScore)
                + " vs "
                + Format(primaryScore)
                + " ("
                + DescribeMetrics(secondaryRun)
                + " vs "
                + DescribeMetrics(primaryRun)
                + "); "
                + Format(gain)
                + "% gain exceeds the "
                + Format(threshold)
                + "% switch threshold.");
        }

        string reason = secondaryScore > primaryScore
            ? "Keeping primary: score "
              + Format(primaryScore)
              + " vs "
              + Format(secondaryScore)
              + " ("
              + DescribeMetrics(primaryRun)
              + " vs "
              + DescribeMetrics(secondaryRun)
              + "); Core2's "
              + Format(primaryScore > 0 ? ((secondaryScore - primaryScore) / primaryScore) * 100.0 : 0)
              + "% gain is within the "
              + Format(threshold)
              + "% switch threshold."
            : "Primary wins: score "
              + Format(primaryScore)
              + " vs "
              + Format(secondaryScore)
              + " ("
              + DescribeMetrics(primaryRun)
              + " vs "
              + DescribeMetrics(secondaryRun)
              + ").";
        return new CoreSelectDecision("xgrid", "primary", reason);
    }

    private static string Describe(CoreSelectRunReport? run)
    {
        if (run is null)
        {
            return "was not run";
        }

        if (run.Error is { Length: > 0 } error)
        {
            return run.Status + " (" + error + ")";
        }

        return run.Status;
    }

    private static string DescribeMetrics(CoreSelectRunReport run)
    {
        return Format(run.GuestFps)
               + " guest fps, "
               + Format(run.HitchRatio * 100.0)
               + "% hitch";
    }

    private static string Format(double value)
    {
        return value.ToString("0.0##", CultureInfo.InvariantCulture);
    }
}
