namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// One title's result from the published render smoke test. It is explicitly
/// not a playability rating: it only records whether the core presented a
/// non-black frame during the compatibility scan.
/// </summary>
public sealed class RenderTestResult
{
    /// <summary>Gets or sets the raw status key (<c>rendered</c>, <c>black</c>, ...).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the scan saw a rendered frame.</summary>
    public bool Rendered { get; set; }

    /// <summary>Gets or sets the screenshot path, or null when the scan has none.</summary>
    public string? ScreenshotPath { get; set; }

    /// <summary>Gets the short badge label.</summary>
    public string Label => Rendered
        ? "Render OK"
        : Status switch
        {
            "dashboard" => "Dashboard",
            "black" => "Black screen",
            "no-capture" => "No capture",
            "boot" => "Boot only",
            _ => "No render",
        };

    /// <summary>Gets the tooltip that keeps the smoke-test scope explicit.</summary>
    public string Detail => Label + " · render smoke test, not playability";

    /// <summary>Gets a value indicating whether the scan recorded a rendered frame.</summary>
    public bool Passed => Rendered;

    /// <summary>Gets a value indicating whether the scan recorded a non-render result.</summary>
    public bool Failed => !Rendered;
}
