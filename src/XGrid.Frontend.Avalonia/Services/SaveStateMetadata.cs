using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// One managed save-state entry in <c>xemu/xgrid-slots.json</c>. The snapshot
/// itself is QEMU's internal snapshot of the hard-disk/snapshot store; this
/// record identifies the title and store that own the snapshot name and carries
/// the shell-side preview and user label.
/// </summary>
public sealed class SaveStateEntry
{
    /// <summary>Gets or sets the snapshot name inside the store.</summary>
    public string SnapshotName { get; set; } = string.Empty;

    /// <summary>Gets or sets the guest title id, or 0 for the dashboard.</summary>
    public uint TitleId { get; set; }

    /// <summary>Gets or sets the XBE certificate version, or 0 when unknown.</summary>
    public uint XbeVersion { get; set; }

    /// <summary>Gets or sets the title shown when the state was saved.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the slot number when the name is a quick slot, or 0.</summary>
    public int Slot { get; set; }

    /// <summary>Gets or sets the shell-side user label.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Gets or sets the fingerprint of the store that owns the snapshot.</summary>
    public string StoreFingerprint { get; set; } = string.Empty;

    /// <summary>Gets or sets the store path used when the state was saved.</summary>
    public string StorePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the core version that wrote the snapshot.</summary>
    public string CoreVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the core source commit that wrote the snapshot.</summary>
    public string CoreBuild { get; set; } = string.Empty;

    /// <summary>Gets or sets the core id that wrote the snapshot (<c>xgrid</c> or <c>xbased</c>).</summary>
    public string CoreId { get; set; } = string.Empty;

    /// <summary>Gets or sets the disc image path, or an empty string for the dashboard.</summary>
    public string DiscPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the hard-disk image path used for the save.</summary>
    public string HddPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the preview PNG path, or an empty string.</summary>
    public string PreviewPath { get; set; } = string.Empty;

    /// <summary>Gets or sets when the snapshot was saved.</summary>
    public DateTimeOffset SavedAtUtc { get; set; }

    /// <summary>Gets or sets the snapshot's VM-state size reported by the core, or 0.</summary>
    public long SnapshotBytes { get; set; }

    /// <summary>Gets the display label, falling back to the slot or snapshot name.</summary>
    /// <returns>A non-empty user-facing label.</returns>
    [JsonIgnore]
    public string DisplayLabel
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Label))
            {
                return Label.Trim();
            }

            return SaveStateSlotNames.Describe(SnapshotName);
        }
    }

    /// <summary>
    /// Explains why this state cannot be loaded by the current launch, or null
    /// when it is compatible. Missing metadata is handled by the caller for
    /// legacy snapshots; this method only validates a record that exists.
    /// </summary>
    /// <param name="coreVersion">Core version of the current launch.</param>
    /// <param name="coreBuild">Core source commit of the current launch.</param>
    /// <param name="titleId">Current guest title id, or 0 for the dashboard.</param>
    /// <param name="storeFingerprint">Current snapshot store fingerprint, or an empty string.</param>
    /// <param name="storePath">Current snapshot store path, or an empty string.</param>
    /// <param name="xbeVersion">Current XBE certificate version, or 0 when unknown.</param>
    /// <param name="coreId">Current core id, or an empty string when unknown.</param>
    /// <returns>A readable mismatch description, or null when compatible.</returns>
    public string? DescribeIncompatibility(
        string coreVersion,
        string coreBuild,
        uint titleId,
        string storeFingerprint,
        string storePath = "",
        uint xbeVersion = 0,
        string coreId = "")
    {
        if (string.IsNullOrWhiteSpace(SnapshotName))
        {
            return "the state metadata has no snapshot name";
        }

        if (!string.IsNullOrWhiteSpace(CoreId)
            && !string.IsNullOrWhiteSpace(coreId)
            && !string.Equals(CoreId, coreId, StringComparison.OrdinalIgnoreCase))
        {
            return $"the state was written by the {CoreIdentity.Label(null, CoreId)} core, this launch uses {CoreIdentity.Label(null, coreId)}";
        }

        if (!string.IsNullOrWhiteSpace(CoreVersion)
            && !string.IsNullOrWhiteSpace(coreVersion)
            && !string.Equals(CoreVersion, coreVersion, StringComparison.Ordinal))
        {
            return $"the state was written by core {CoreVersion}, this launch uses {coreVersion}";
        }

        if (!string.IsNullOrWhiteSpace(CoreBuild)
            && !string.IsNullOrWhiteSpace(coreBuild)
            && !string.Equals(CoreBuild, coreBuild, StringComparison.Ordinal))
        {
            return $"the state was written by core build {ShortBuild(CoreBuild)}, this launch uses {ShortBuild(coreBuild)}";
        }

        if (TitleId == 0 && titleId != 0)
        {
            return "the state was saved on the Xbox dashboard";
        }

        if (TitleId != 0 && TitleId != titleId)
        {
            string savedTitle = string.IsNullOrWhiteSpace(Title)
                ? $"title {TitleId:X8}"
                : Title;
            return titleId == 0
                ? $"the state belongs to {savedTitle}; power on that title first"
                : $"the state belongs to {savedTitle}";
        }

        if (XbeVersion != 0
            && xbeVersion != 0
            && XbeVersion != xbeVersion)
        {
            return $"the state was written for XBE version {XbeVersion:X8}, this launch uses {xbeVersion:X8}";
        }

        if (!string.IsNullOrWhiteSpace(StoreFingerprint)
            && !string.IsNullOrWhiteSpace(storeFingerprint)
            && !string.Equals(StoreFingerprint, storeFingerprint, StringComparison.Ordinal))
        {
            return "the state belongs to a different snapshot store";
        }

        if (string.IsNullOrWhiteSpace(StoreFingerprint)
            && !string.IsNullOrWhiteSpace(StorePath)
            && !string.IsNullOrWhiteSpace(storePath)
            && !PathEquals(StorePath, storePath))
        {
            return "the state belongs to a different snapshot store";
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

/// <summary>The versioned content of <c>xemu/xgrid-slots.json</c>.</summary>
public sealed class SaveStateCatalog
{
    /// <summary>The sidecar format written by this build.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Gets or sets the sidecar format version.</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Gets or sets the managed entries as stored in JSON.</summary>
    public List<SaveStateEntry>? Entries { get; set; } = [];

    /// <summary>Gets the entries as a list that is never null after deserialization.</summary>
    [JsonIgnore]
    public List<SaveStateEntry> Items => Entries ??= [];

    /// <summary>Finds an entry by snapshot name.</summary>
    /// <param name="name">Snapshot name.</param>
    /// <returns>The entry, or null when no entry has that name.</returns>
    public SaveStateEntry? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        foreach (SaveStateEntry entry in Items)
        {
            if (string.Equals(entry.SnapshotName, name, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }
}
