using System;
using System.IO;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Compatibility record and commit pointer for the automatic session snapshot.
/// The snapshot lives in the core's qcow2 store; this sidecar records which
/// build and title wrote it and which generation is current, so a later launch
/// does not load an incompatible or interrupted machine state.
/// </summary>
public sealed class SessionStateMetadata
{
    /// <summary>The sidecar format written by this build.</summary>
    public const int CurrentSchemaVersion = 3;

    /// <summary>Gets or sets the sidecar format version.</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Gets or sets the core version that wrote the snapshot.</summary>
    public string CoreVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the core source commit that wrote the snapshot.</summary>
    public string CoreBuild { get; set; } = string.Empty;

    /// <summary>Gets or sets the core id that wrote the snapshot (<c>xgrid</c> or <c>xbased</c>).</summary>
    public string CoreId { get; set; } = string.Empty;

    /// <summary>Gets or sets the core executable path used for the save.</summary>
    public string CorePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the guest title id, or 0 for the dashboard.</summary>
    public uint TitleId { get; set; }

    /// <summary>Gets or sets the guest title shown when this snapshot was saved.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the disc image path, or an empty string for the dashboard.</summary>
    public string DiscPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the hard-disk image path used for the save.</summary>
    public string HddPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the snapshot generation that holds this state. Empty for a
    /// sidecar written before the two-generation layout; the primary name is
    /// preferred in that case.
    /// </summary>
    public string SnapshotName { get; set; } = string.Empty;

    /// <summary>Gets or sets when the snapshot was saved.</summary>
    public DateTimeOffset SavedAtUtc { get; set; }

    /// <summary>
    /// Explains why this sidecar cannot be resumed by the current launch, or
    /// null when the core build and title are compatible.
    /// </summary>
    /// <param name="coreVersion">Core version of the current launch.</param>
    /// <param name="titleId">Current guest title id, or 0 for the dashboard.</param>
    /// <param name="hddPath">Current hard-disk path, or an empty string.</param>
    /// <param name="coreBuild">Current core source commit, or an empty string.</param>
    /// <param name="coreId">Current core id, or an empty string when unknown.</param>
    /// <returns>A readable mismatch description, or null when compatible.</returns>
    public string? DescribeIncompatibility(
        string coreVersion,
        uint titleId,
        string hddPath,
        string coreBuild = "",
        string coreId = "")
    {
        if (!string.IsNullOrWhiteSpace(SnapshotName)
            && !SessionSnapshotNames.IsSession(SnapshotName))
        {
            return "the session sidecar names an unknown snapshot";
        }

        if (!string.IsNullOrWhiteSpace(CoreId)
            && !string.IsNullOrWhiteSpace(coreId)
            && !string.Equals(CoreId, coreId, StringComparison.OrdinalIgnoreCase))
        {
            return $"the snapshot was written by the {CoreIdentity.Label(null, CoreId)} core, this launch uses {CoreIdentity.Label(null, coreId)}";
        }

        if (!string.IsNullOrWhiteSpace(CoreVersion)
            && !string.IsNullOrWhiteSpace(coreVersion)
            && !string.Equals(CoreVersion, coreVersion, StringComparison.Ordinal))
        {
            return $"the snapshot was written by core {CoreVersion}, this launch uses {coreVersion}";
        }

        if (!string.IsNullOrWhiteSpace(CoreBuild)
            && !string.IsNullOrWhiteSpace(coreBuild)
            && !string.Equals(CoreBuild, coreBuild, StringComparison.Ordinal))
        {
            return $"the snapshot was written by core build {ShortBuild(CoreBuild)}, this launch uses {ShortBuild(coreBuild)}";
        }

        if (TitleId != 0 && titleId != 0 && TitleId != titleId)
        {
            string savedTitle = string.IsNullOrWhiteSpace(Title) ? $"title {TitleId:X8}" : Title;
            return $"the snapshot belongs to {savedTitle}";
        }

        if (!string.IsNullOrWhiteSpace(HddPath)
            && !string.IsNullOrWhiteSpace(hddPath)
            && !PathEquals(HddPath, hddPath))
        {
            return "the snapshot belongs to a different hard-disk image";
        }

        return null;
    }

    private static string ShortBuild(string build)
    {
        return build.Length <= 12 ? build : build[..12];
    }

    private static bool PathEquals(string left, string right)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            return string.Equals(left, right, comparison);
        }
    }
}
