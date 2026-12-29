using System;
using System.Collections.Generic;
using System.Linq;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>The outcome of applying the enabled, conflict-free patches.</summary>
internal sealed class TitlePatchApplyResult
{
    /// <summary>Creates an apply result.</summary>
    /// <param name="applied">Patches applied successfully.</param>
    /// <param name="skipped">Patches skipped because of a conflict.</param>
    /// <param name="failed">The patch that failed, or an empty string.</param>
    /// <param name="problem">The failure reason, or an empty string.</param>
    public TitlePatchApplyResult(int applied, int skipped, string failed = "", string problem = "")
    {
        Applied = applied;
        Skipped = skipped;
        Failed = failed;
        Problem = problem;
    }

    /// <summary>Gets the number of patches applied successfully.</summary>
    public int Applied { get; }

    /// <summary>Gets the number of conflicted patches skipped.</summary>
    public int Skipped { get; }

    /// <summary>Gets the patch that failed, or an empty string.</summary>
    public string Failed { get; }

    /// <summary>Gets the failure reason, or an empty string.</summary>
    public string Problem { get; }

    /// <summary>Gets a value indicating whether no write failed.</summary>
    public bool Succeeded => Problem.Length == 0;
}

/// <summary>
/// Loads the shell's patch folder, applies the persisted per-file toggles,
/// orders the enabled patches and refuses to choose a winner between
/// conflicting files.
/// </summary>
internal sealed class TitlePatchManager
{
    private readonly string _directory;
    private readonly TitlePatchSettingsStore _settings;
    private readonly PatchCatalogManager _catalog;

    /// <summary>Creates a manager for a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public TitlePatchManager(string dataDirectory)
        : this(dataDirectory, null)
    {
    }

    /// <summary>Creates a manager with an explicit catalog verification key.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="catalogPublicKeyPem">Catalog public key, or null for the embedded patch-catalog key.</param>
    internal TitlePatchManager(string dataDirectory, string? catalogPublicKeyPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _directory = TitlePatchStore.Directory(dataDirectory);
        _settings = new TitlePatchSettingsStore(dataDirectory);
        _catalog = catalogPublicKeyPem is null
            ? new PatchCatalogManager(dataDirectory)
            : new PatchCatalogManager(dataDirectory, catalogPublicKeyPem);
    }

    /// <summary>Gets the folder that holds the patch files.</summary>
    public string DirectoryPath => _directory;

    /// <summary>Loads every patch file and attaches conflict explanations.</summary>
    /// <param name="errors">Receives one message per skipped file.</param>
    /// <returns>The loaded patches in file-name order.</returns>
    public IReadOnlyList<TitlePatch> LoadAll(out IReadOnlyList<string> errors)
    {
        TitlePatchLoadResult result = TitlePatchStore.Load(_directory);
        var allPatches = new List<TitlePatch>(result.Patches);
        var allErrors = new List<string>(result.Errors);

        IReadOnlyList<TitlePatch> catalogPatches = _catalog.LoadEnabledPatches(out IReadOnlyList<string> catalogErrors);
        allPatches.AddRange(catalogPatches);
        allErrors.AddRange(catalogErrors);
        errors = allErrors;

        // The page reflects the effective launch set: a disabled side of a
        // conflict must not keep the enabled side marked as blocked.
        IReadOnlyList<TitlePatch> enabled = allPatches
            .Where(IsEnabled)
            .ToArray();
        _ = TitlePatchConflictAnalyzer.Analyze(enabled);
        return allPatches;
    }

    /// <summary>Gets the patches that match one title and version.</summary>
    /// <param name="patches">Loaded patches.</param>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="version">XBE certificate version.</param>
    /// <returns>Matching patches in file-name order.</returns>
    public static IReadOnlyList<TitlePatch> SelectForTitle(
        IReadOnlyList<TitlePatch> patches,
        uint titleId,
        uint version)
    {
        ArgumentNullException.ThrowIfNull(patches);
        return patches
            .Where(patch => patch.Matches(titleId, version))
            .OrderBy(static patch => patch.Order)
            .ThenBy(static patch => patch.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Gets the effective enabled state for a patch.</summary>
    /// <param name="patch">Loaded patch.</param>
    public bool IsEnabled(TitlePatch patch)
    {
        return _settings.IsEnabled(patch);
    }

    /// <summary>Persists an enable toggle for one patch file.</summary>
    /// <param name="patch">Loaded patch.</param>
    /// <param name="enabled">New effective state.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the toggle was stored.</returns>
    public bool SetEnabled(TitlePatch patch, bool enabled, out string problem)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return _settings.SetEnabled(patch.EffectiveSettingsKey, enabled, out problem);
    }

    /// <summary>
    /// Gets the patches an apply may run: enabled, conflict-free and in order.
    /// </summary>
    /// <param name="patches">Patches for the running title.</param>
    /// <param name="skipped">Receives the patches skipped because of a conflict.</param>
    /// <returns>The applicable patches.</returns>
    public IReadOnlyList<TitlePatch> Applicable(
        IReadOnlyList<TitlePatch> patches,
        out IReadOnlyList<TitlePatch> skipped)
    {
        ArgumentNullException.ThrowIfNull(patches);
        var applicable = new List<TitlePatch>();
        var blocked = new List<TitlePatch>();
        var enabled = new List<TitlePatch>();
        foreach (TitlePatch patch in patches
                     .OrderBy(static patch => patch.Order)
                     .ThenBy(static patch => patch.FileName, StringComparer.OrdinalIgnoreCase))
        {
            if (IsEnabled(patch))
            {
                enabled.Add(patch);
            }
            else
            {
                blocked.Add(patch);
            }
        }

        // A conflict only matters while both sides are enabled. Re-evaluate
        // the enabled subset so disabling one file lets the other run.
        _ = TitlePatchConflictAnalyzer.Analyze(enabled);
        foreach (TitlePatch patch in enabled)
        {
            if (patch.HasConflicts)
            {
                blocked.Add(patch);
            }
            else
            {
                applicable.Add(patch);
            }
        }

        skipped = blocked;
        return applicable;
    }

    /// <summary>
    /// Applies the enabled, conflict-free patches once through the core's
    /// guest-memory channel. A failed write stops the remaining patches.
    /// </summary>
    /// <param name="memory">Guest memory channel of the running core.</param>
    /// <param name="patches">Patches for the running title.</param>
    /// <returns>The apply result.</returns>
    public TitlePatchApplyResult Apply(ICoreMemory memory, IReadOnlyList<TitlePatch> patches)
    {
        ArgumentNullException.ThrowIfNull(memory);
        IReadOnlyList<TitlePatch> applicable = Applicable(patches, out IReadOnlyList<TitlePatch> skipped);
        int applied = 0;
        foreach (TitlePatch patch in applicable)
        {
            if (!patch.Apply(memory, out string problem))
            {
                return new TitlePatchApplyResult(applied, skipped.Count, patch.Name, problem);
            }

            applied++;
        }

        return new TitlePatchApplyResult(applied, skipped.Count);
    }
}
