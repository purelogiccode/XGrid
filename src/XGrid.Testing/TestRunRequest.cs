using System.Collections.Generic;

namespace XGrid.Testing;

/// <summary>
/// Command-line options for one batch of scripted headless render tests.
/// Paths are resolved and validated by <see cref="RenderTestBatchRunner"/>.
/// </summary>
public sealed class TestRunRequest
{
    /// <summary>Built-in render smoke scenario name.</summary>
    public const string RenderSmokeScenario = "render-smoke";

    /// <summary>Built-in gameplay proof recording scenario name.</summary>
    public const string GameplayProofScenario = "gameplay-proof";

    /// <summary>Gets the disc images named explicitly on the command line.</summary>
    public List<string> Discs { get; } = [];

    /// <summary>Gets the folders scanned recursively for supported Xbox disc images.</summary>
    public List<string> Folders { get; } = [];

    /// <summary>Gets the text files that list disc image paths.</summary>
    public List<string> Lists { get; } = [];

    /// <summary>Gets or sets the folder that receives the report, screenshots and logs.</summary>
    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>Gets or sets the scenario name (<c>render-smoke</c>) or a JSON scenario file.</summary>
    public string Scenario { get; set; } = RenderSmokeScenario;

    /// <summary>Gets or sets the shell data folder used only to read saved firmware paths.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>Gets or sets an explicit core executable path.</summary>
    public string? CorePath { get; set; }

    /// <summary>Gets or sets an explicit flash BIOS path.</summary>
    public string? BiosPath { get; set; }

    /// <summary>Gets or sets an explicit MCPX boot ROM path.</summary>
    public string? McpxPath { get; set; }

    /// <summary>Gets or sets an explicit EEPROM image path.</summary>
    public string? EepromPath { get; set; }

    /// <summary>Gets or sets an explicit hard-disk image path.</summary>
    public string? HddPath { get; set; }

    /// <summary>Gets or sets a renderer override (<c>AUTO</c>, <c>OPENGL</c>, <c>VULKAN</c> or <c>NULL</c>).</summary>
    public string? Renderer { get; set; }

    /// <summary>Gets or sets an internal surface-scale override (1 to 8).</summary>
    public int? SurfaceScale { get; set; }

    /// <summary>Gets or sets a core texture-filtering override (<c>linear</c> or <c>nearest</c>).</summary>
    public string? Filtering { get; set; }

    /// <summary>Gets or sets a presentation-filter override.</summary>
    public string? PresentationFilter { get; set; }

    /// <summary>Gets or sets an audio-backend override; tests default to <c>none</c>.</summary>
    public string? AudioBackend { get; set; }

    /// <summary>Gets or sets a host audio-device override.</summary>
    public string? AudioDevice { get; set; }

    /// <summary>Gets or sets an override for the longest wall-clock run of one attempt.</summary>
    public double? MaxSeconds { get; set; }

    /// <summary>Gets or sets a value indicating whether completed results in the output folder are reused.</summary>
    public bool Resume { get; set; }

    /// <summary>Gets or sets a value indicating whether <see cref="Resume"/> reruns failed titles.</summary>
    public bool RerunFailed { get; set; }

    /// <summary>Gets or sets a value indicating whether the batch stops after the first failed title.</summary>
    public bool FailFast { get; set; }

    /// <summary>Gets or sets a value indicating whether per-title scratch folders are kept.</summary>
    public bool KeepScratch { get; set; }

    /// <summary>Gets or sets a value indicating whether the dashboard baseline check is skipped.</summary>
    public bool SkipDashboardBaseline { get; set; }

    /// <summary>Gets or sets a value indicating whether <c>report.html</c> is skipped.</summary>
    public bool NoHtml { get; set; }

    /// <summary>Gets or sets the dashboard perceptual-hash Hamming distance treated as the same picture.</summary>
    public int DashboardDistance { get; set; } = 8;

    /// <summary>Gets or sets a value indicating whether the selected scenario must record a video.</summary>
    public bool RequireRecording { get; set; }

    /// <summary>Gets or sets a recording frame-rate override (1 to 120).</summary>
    public int? RecordingFps { get; set; }

    /// <summary>Gets or sets a recording quality override (1 to 100).</summary>
    public int? RecordingQuality { get; set; }

    /// <summary>Gets or sets a recording encoder preference override.</summary>
    public string? RecordingEncoder { get; set; }

    /// <summary>Gets or sets a recording start-time override in seconds.</summary>
    public double? RecordingStartSeconds { get; set; }

    /// <summary>Gets or sets a recording duration override in seconds.</summary>
    public double? RecordingDurationSeconds { get; set; }
}
