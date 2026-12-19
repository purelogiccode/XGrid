using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>One address/byte write in a per-title patch.</summary>
internal sealed class TitlePatchWrite
{
    /// <summary>Gets the guest physical address to write.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the bytes written at <see cref="Address"/>.</summary>
    public required byte[] Bytes { get; init; }

    /// <summary>Gets the exclusive end address of the write.</summary>
    public ulong End => Address + (ulong)Bytes.Length;
}

/// <summary>
/// A user-supplied per-title patch, loaded from a JSON file in the shell's
/// <c>patches</c> folder. Patches only write guest RAM through the core's
/// memory command; they are not emulator settings or bundled game data.
/// </summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
internal sealed class TitlePatch
{
    /// <summary>Gets the source file path.</summary>
    public required string FilePath { get; init; }

    /// <summary>Gets the bare file name shown by the patch manager.</summary>
    public string FileName => System.IO.Path.GetFileName(FilePath);

    /// <summary>Gets the persistence key used by the enable-toggle sidecar.</summary>
    public string SettingsKey { get; init; } = string.Empty;

    /// <summary>Gets the verified catalog entry key when this patch came from a catalog, or empty.</summary>
    public string CatalogEntryKey { get; init; } = string.Empty;

    /// <summary>Gets the verified catalog entry id when this patch came from a catalog, or empty.</summary>
    public string CatalogEntryId { get; init; } = string.Empty;

    /// <summary>Gets the key used to persist this patch's toggle.</summary>
    public string EffectiveSettingsKey => string.IsNullOrWhiteSpace(SettingsKey) ? FileName : SettingsKey;

    /// <summary>Gets a value indicating whether the patch came from a verified signed catalog.</summary>
    public bool IsCatalogPatch => CatalogEntryKey.Length > 0;

    /// <summary>Gets the display name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the XBE certificate title id this patch targets.</summary>
    public required uint TitleId { get; init; }

    /// <summary>Gets the optional XBE certificate version, or null for any version.</summary>
    public uint? Version { get; init; }

    /// <summary>Gets the optional author shown by the patch manager.</summary>
    public string Author { get; init; } = string.Empty;

    /// <summary>Gets the optional description shown by the patch manager.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Gets the optional free-form notes shown by the patch manager.</summary>
    public string Notes { get; init; } = string.Empty;

    /// <summary>Gets the file's default enabled state.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Gets the apply order. Patches with a lower value apply first; equal
    /// values use the file name as the tie-breaker.
    /// </summary>
    public int Order { get; init; }

    /// <summary>Gets the writes in file order.</summary>
    public required IReadOnlyList<TitlePatchWrite> Writes { get; init; }

    /// <summary>Gets the number of writes in the patch.</summary>
    public int WriteCount => Writes.Count;

    /// <summary>Gets the conflict explanations stored by the loader.</summary>
    public IReadOnlyList<string> Conflicts { get; internal set; } = [];

    /// <summary>Gets a value indicating whether another patch conflicts with this one.</summary>
    public bool HasConflicts => Conflicts.Count > 0;

    /// <summary>Returns true when the patch targets this title and version.</summary>
    /// <param name="titleId">Running XBE certificate title id.</param>
    /// <param name="version">Running XBE certificate version.</param>
    public bool Matches(uint titleId, uint version)
    {
        return TitleId == titleId && (Version is null || Version == version);
    }

    /// <summary>
    /// Returns a fresh copy tagged as coming from a verified catalog entry so
    /// conflict analysis never mutates the loaded catalog document.
    /// </summary>
    /// <param name="settingsKey">Namespaced toggle key for the catalog patch.</param>
    /// <param name="catalogEntryKey">Catalog entry key that owns the patch.</param>
    /// <param name="catalogEntryId">Catalog entry display id.</param>
    /// <returns>A copy of this patch with catalog provenance.</returns>
    internal TitlePatch WithCatalogSource(
        string settingsKey,
        string catalogEntryKey,
        string catalogEntryId)
    {
        return new TitlePatch
        {
            FilePath = FilePath,
            SettingsKey = settingsKey,
            CatalogEntryKey = catalogEntryKey,
            CatalogEntryId = catalogEntryId,
            Name = Name,
            TitleId = TitleId,
            Version = Version,
            Author = Author,
            Description = Description,
            Notes = Notes,
            Enabled = true,
            Order = Order,
            Writes = Writes,
        };
    }

    /// <summary>Applies every write through the core's guest-memory command.</summary>
    /// <param name="memory">Guest memory channel of the running core.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when every write succeeded.</returns>
    public bool Apply(ICoreMemory memory, out string problem)
    {
        ArgumentNullException.ThrowIfNull(memory);
        for (int index = 0; index < Writes.Count; index++)
        {
            TitlePatchWrite write = Writes[index];
            if (!memory.TryWrite(write.Address, write.Bytes, out string message))
            {
                problem = $"Write {index + 1} at 0x{write.Address:X8} failed: {message}";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }
}

/// <summary>Result of loading the shell's patch folder.</summary>
internal sealed class TitlePatchLoadResult
{
    /// <summary>Gets the valid patches, ordered by file name.</summary>
    public IReadOnlyList<TitlePatch> Patches { get; init; } = [];

    /// <summary>Gets one message per skipped or invalid file.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
}
