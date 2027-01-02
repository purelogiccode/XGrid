using System.Collections.Generic;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>
/// Command-line options for one automatic core-selection batch. Every input is
/// benchmarked headlessly on the primary core and Core2; the faster core with
/// fewer late presentations wins, and the per-title Core override can be
/// written to <c>settings.json</c>.
/// </summary>
public sealed class CoreSelectOptions
{
    /// <summary>Default warm-up time in seconds before the measured window.</summary>
    public const double DefaultWarmupSeconds = 20;

    /// <summary>Default measured window in seconds.</summary>
    public const double DefaultMeasureSeconds = 20;

    /// <summary>Default percentage by which Core2 must beat the primary core to switch.</summary>
    public const double DefaultMinSecondaryGainPercent = 2.0;

    /// <summary>Gets the disc images named explicitly on the command line.</summary>
    public List<string> Discs { get; } = [];

    /// <summary>Gets the folders scanned recursively for supported Xbox disc images.</summary>
    public List<string> Folders { get; } = [];

    /// <summary>Gets the text files that list disc image paths.</summary>
    public List<string> Lists { get; } = [];

    /// <summary>Gets or sets the folder that receives the report, screenshots and logs.</summary>
    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>Gets or sets the shell data folder used for firmware paths and <c>settings.json</c>.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>Gets or sets an explicit primary core executable path.</summary>
    public string? PrimaryCorePath { get; set; }

    /// <summary>Gets or sets an explicit Core2 executable path.</summary>
    public string? SecondaryCorePath { get; set; }

    /// <summary>Gets or sets an explicit flash BIOS path for the primary core.</summary>
    public string? BiosPath { get; set; }

    /// <summary>Gets or sets an explicit MCPX boot ROM path for the primary core.</summary>
    public string? McpxPath { get; set; }

    /// <summary>Gets or sets an explicit EEPROM image path for the primary core.</summary>
    public string? EepromPath { get; set; }

    /// <summary>Gets or sets an explicit hard-disk image path for the primary core.</summary>
    public string? HddPath { get; set; }

    /// <summary>Gets or sets the renderer override (<c>AUTO</c>, <c>OPENGL</c>, <c>VULKAN</c> or <c>NULL</c>).</summary>
    public string Renderer { get; set; } = CoreCapabilities.RendererAuto;

    /// <summary>Gets or sets the internal surface scale (1 to 8).</summary>
    public int SurfaceScale { get; set; } = 1;

    /// <summary>Gets or sets the core texture filtering (<c>linear</c> or <c>nearest</c>).</summary>
    public string Filtering { get; set; } = "nearest";

    /// <summary>Gets or sets the presentation filter key.</summary>
    public string PresentationFilter { get; set; } = XemuPresentationFilter.Nearest;

    /// <summary>Gets or sets the warm-up time in seconds before the measured window.</summary>
    public double WarmupSeconds { get; set; } = DefaultWarmupSeconds;

    /// <summary>Gets or sets the measured window in seconds.</summary>
    public double MeasureSeconds { get; set; } = DefaultMeasureSeconds;

    /// <summary>
    /// Gets or sets the percentage by which Core2's score must exceed the
    /// primary core's score before Core2 is selected. Ties and near-ties stay on
    /// the primary core so measurements do not churn between runs.
    /// </summary>
    public double MinSecondaryGainPercent { get; set; } = DefaultMinSecondaryGainPercent;

    /// <summary>Gets or sets a value indicating whether completed results from <c>report.json</c> are reused.</summary>
    public bool Resume { get; set; }

    /// <summary>Gets or sets a value indicating whether winners are written to <c>settings.json</c>.</summary>
    public bool Apply { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether an existing per-title Core value
    /// may be replaced when applying winners.
    /// </summary>
    public bool Overwrite { get; set; }

    /// <summary>Gets or sets a value indicating whether per-title scratch folders are kept.</summary>
    public bool KeepScratch { get; set; }

    /// <summary>Gets or sets the zero-based shard index for splitting a large input set across hosts.</summary>
    public int ShardIndex { get; set; }

    /// <summary>Gets or sets the shard count; 1 keeps the whole input set in one run.</summary>
    public int ShardCount { get; set; } = 1;
}
