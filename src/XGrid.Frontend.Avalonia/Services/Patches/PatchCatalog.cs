using System;
using System.Collections.Generic;
using System.Globalization;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>One verified patch file referenced by a signed catalog entry.</summary>
internal sealed class PatchCatalogPatch
{
    /// <summary>Gets the slash-separated path relative to the catalog folder.</summary>
    public required string File { get; init; }

    /// <summary>Gets the lower-case SHA-256 of the patch file bytes.</summary>
    public required string Sha256 { get; init; }

    /// <summary>Gets the parsed, verified patch.</summary>
    public required TitlePatch Patch { get; init; }
}

/// <summary>One signed catalog entry for a title id and optional certificate version.</summary>
internal sealed class PatchCatalogEntry
{
    /// <summary>Gets the stable catalog entry id within the manifest.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the XBE certificate title id this entry targets.</summary>
    public required uint TitleId { get; init; }

    /// <summary>Gets the optional XBE certificate version, or null for any version.</summary>
    public uint? Version { get; init; }

    /// <summary>Gets the optional human-readable title.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Gets the catalog entry author.</summary>
    public required string Author { get; init; }

    /// <summary>Gets the catalog entry license.</summary>
    public required string License { get; init; }

    /// <summary>Gets optional compatibility notes or known issues.</summary>
    public string CompatibilityNotes { get; init; } = string.Empty;

    /// <summary>Gets optional recommended per-title settings.</summary>
    public TitleOverride? RecommendedSettings { get; init; }

    /// <summary>Gets the verified patch files supplied by this entry.</summary>
    public IReadOnlyList<PatchCatalogPatch> Patches { get; init; } = [];

    /// <summary>Gets the fingerprint of the signed manifest and this entry key.</summary>
    public required string EntryFingerprint { get; init; }

    /// <summary>Gets the stable state key for this catalog entry.</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{TitleId:X8}:{Id}");

    /// <summary>Gets the display title, falling back to the title id.</summary>
    public string DisplayTitle => Title.Length > 0
        ? Title
        : string.Create(CultureInfo.InvariantCulture, $"Title 0x{TitleId:X8}");

    /// <summary>Gets a value indicating whether recommended settings are present.</summary>
    public bool HasRecommendedSettings => RecommendedSettings is not null;

    /// <summary>Gets a value indicating whether the entry supplies patch files.</summary>
    public bool HasPatches => Patches.Count > 0;

    /// <summary>Returns true when this entry targets a title id and certificate version.</summary>
    /// <param name="titleId">Running XBE certificate title id.</param>
    /// <param name="version">Running XBE certificate version.</param>
    public bool Matches(uint titleId, uint version)
    {
        return TitleId == titleId && (Version is null || Version == version);
    }
}

/// <summary>A verified signed patch catalog manifest.</summary>
internal sealed class PatchCatalog
{
    /// <summary>Gets the empty catalog used when no catalog is installed.</summary>
    public static PatchCatalog Empty { get; } = new();

    /// <summary>Gets the signed catalog version label.</summary>
    public string CatalogVersion { get; init; } = string.Empty;

    /// <summary>Gets the optional publication timestamp.</summary>
    public DateTimeOffset? PublishedUtc { get; init; }

    /// <summary>Gets the catalog folder that held the verified manifest.</summary>
    public string SourceDirectory { get; init; } = string.Empty;

    /// <summary>Gets the valid entries from the manifest.</summary>
    public IReadOnlyList<PatchCatalogEntry> Entries { get; init; } = [];

    /// <summary>Gets a value indicating whether a signed manifest was loaded.</summary>
    public bool HasManifest => SourceDirectory.Length > 0;
}

/// <summary>The outcome of loading and verifying the optional patch catalog.</summary>
internal sealed class PatchCatalogLoadResult
{
    /// <summary>Gets the verified catalog, or <see cref="PatchCatalog.Empty"/>.</summary>
    public PatchCatalog Catalog { get; init; } = PatchCatalog.Empty;

    /// <summary>Gets one message per rejected manifest, entry or patch.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>The persisted set of enabled catalog entries.</summary>
internal sealed class PatchCatalogState
{
    /// <summary>Gets or sets the state schema version.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Gets or sets the enabled catalog entries keyed by entry key.</summary>
    public Dictionary<string, PatchCatalogAppliedEntry> Entries { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One enabled catalog entry recorded in the catalog state sidecar.</summary>
internal sealed class PatchCatalogAppliedEntry
{
    /// <summary>Gets or sets the stable catalog entry key.</summary>
    public string EntryKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the catalog entry id.</summary>
    public string EntryId { get; set; } = string.Empty;

    /// <summary>Gets or sets the catalog title id.</summary>
    public uint TitleId { get; set; }

    /// <summary>Gets or sets the signed catalog version label.</summary>
    public string CatalogVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the fingerprint of the verified catalog entry.</summary>
    public string EntryFingerprint { get; set; } = string.Empty;

    /// <summary>Gets or sets when the entry was enabled.</summary>
    public DateTimeOffset EnabledUtc { get; set; }

    /// <summary>Gets or sets the per-title override that existed before the entry was enabled.</summary>
    public TitleOverride? PreviousOverride { get; set; }

    /// <summary>Gets or sets the readable record of what the entry applied.</summary>
    public string AppliedSummary { get; set; } = string.Empty;

    /// <summary>Gets or sets the verified patch paths supplied by the entry.</summary>
    public string[] Patches { get; set; } = [];
}
