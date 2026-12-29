using System;
using System.Collections.Generic;
using System.Linq;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>
/// Loads the optional signed patch catalog, verifies every patch through
/// <see cref="PatchCatalogStore"/> and records which entries were enabled so a
/// user can undo recommended settings and catalog patches together.
/// </summary>
internal sealed class PatchCatalogManager
{
    private readonly string _catalogDirectory;
    private readonly IReadOnlyList<string> _publicKeyPems;
    private readonly PatchCatalogStateStore _stateStore;

    /// <summary>Creates a catalog manager for a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public PatchCatalogManager(string dataDirectory)
        : this(dataDirectory, UpdateSigningKeys.PublicKeyPems)
    {
    }

    /// <summary>Creates a catalog manager with an explicit verification key.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="publicKeyPem">PEM-encoded ECDSA P-256 public key.</param>
    internal PatchCatalogManager(string dataDirectory, string publicKeyPem)
        : this(dataDirectory, [publicKeyPem])
    {
    }

    private PatchCatalogManager(string dataDirectory, IReadOnlyList<string> publicKeyPems)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(publicKeyPems);
        if (publicKeyPems.Count == 0)
        {
            throw new ArgumentException("At least one verification key is required.", nameof(publicKeyPems));
        }

        _catalogDirectory = PatchCatalogStore.Directory(dataDirectory);
        _publicKeyPems = publicKeyPems;
        _stateStore = new PatchCatalogStateStore(dataDirectory);
    }

    /// <summary>Gets the folder that holds the optional signed catalog.</summary>
    public string CatalogDirectory => _catalogDirectory;

    /// <summary>Gets the sidecar path that records enabled catalog entries.</summary>
    public string StateFilePath => _stateStore.FilePath;

    /// <summary>Loads and verifies the signed catalog; a missing catalog is empty.</summary>
    /// <param name="errors">Receives catalog rejection or entry errors.</param>
    public PatchCatalog LoadCatalog(out IReadOnlyList<string> errors)
    {
        PatchCatalogLoadResult result = PatchCatalogStore.Load(_catalogDirectory, _publicKeyPems);
        errors = result.Errors;
        return result.Catalog;
    }

    /// <summary>Selects catalog entries that target one title and certificate version.</summary>
    /// <param name="catalog">Verified catalog.</param>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="version">XBE certificate version.</param>
    public static IReadOnlyList<PatchCatalogEntry> SelectForTitle(
        PatchCatalog catalog,
        uint titleId,
        uint version)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.Entries
            .Where(entry => entry.Matches(titleId, version))
            .OrderBy(static entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Loads enabled catalog entries and their previous overrides.</summary>
    /// <param name="errors">Receives a state load warning, if any.</param>
    public IReadOnlyList<PatchCatalogAppliedEntry> LoadApplied(out IReadOnlyList<string> errors)
    {
        PatchCatalogState state = _stateStore.Load(out string problem);
        errors = problem.Length == 0 ? [] : [problem];
        return state.Entries.Values
            .OrderBy(static record => record.EntryKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Loads the verified patches of enabled catalog entries. Entries whose
    /// signed manifest changed since they were enabled are refused until the
    /// user reviews and enables them again.
    /// </summary>
    /// <param name="errors">Receives catalog, patch and stale-state explanations.</param>
    public IReadOnlyList<TitlePatch> LoadEnabledPatches(out IReadOnlyList<string> errors)
    {
        var errorList = new List<string>();
        PatchCatalog catalog = LoadCatalog(out IReadOnlyList<string> catalogErrors);
        errorList.AddRange(catalogErrors);
        PatchCatalogState state = _stateStore.Load(out string stateProblem);
        if (stateProblem.Length > 0)
        {
            errorList.Add(stateProblem);
        }

        var patches = new List<TitlePatch>();
        foreach (PatchCatalogAppliedEntry record in state.Entries.Values
                     .OrderBy(static value => value.EntryKey, StringComparer.OrdinalIgnoreCase))
        {
            PatchCatalogEntry? entry = catalog.Entries.FirstOrDefault(candidate =>
                string.Equals(candidate.Key, record.EntryKey, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                errorList.Add(
                    $"Catalog entry '{record.EntryId}' is enabled in the state file but is missing from the verified catalog.");
                continue;
            }

            if (!string.Equals(entry.EntryFingerprint, record.EntryFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                errorList.Add(
                    $"Catalog entry '{entry.Id}' changed since it was enabled; its patches were not applied. Disable and re-enable it from the game information panel.");
                continue;
            }

            foreach (PatchCatalogPatch patch in entry.Patches)
            {
                patches.Add(patch.Patch.WithCatalogSource(
                    patch.Patch.EffectiveSettingsKey,
                    entry.Key,
                    entry.Id));
            }
        }

        errors = errorList;
        return patches;
    }

    /// <summary>Enables a verified catalog entry and applies its recommended settings.</summary>
    /// <param name="entry">Entry loaded from the verified catalog.</param>
    /// <param name="settings">Current shell settings; the caller's instance is not mutated.</param>
    /// <param name="saveSettings">Saves the updated settings, returning false on failure.</param>
    /// <param name="updated">Receives the settings with the recommended override merged.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when both settings and the catalog state were saved.</returns>
    public bool TryEnable(
        PatchCatalogEntry entry,
        EmulatorSettings settings,
        Func<EmulatorSettings, bool> saveSettings,
        out EmulatorSettings updated,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(saveSettings);
        updated = settings.Clone();
        problem = string.Empty;

        PatchCatalog catalog = LoadCatalog(out _);
        PatchCatalogEntry? canonical = catalog.Entries.FirstOrDefault(candidate =>
            string.Equals(candidate.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
        {
            problem = "The catalog entry is not in the verified patch catalog.";
            return false;
        }

        if (!string.Equals(canonical.EntryFingerprint, entry.EntryFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            problem = "The catalog entry changed since it was loaded; reopen the game information panel and review it.";
            return false;
        }

        PatchCatalogState state = _stateStore.Load(out string stateProblem);
        if (stateProblem.Length > 0)
        {
            problem = stateProblem;
            return false;
        }

        string titleKey = EmulatorSettings.TitleIdKey(canonical.TitleId);
        TitleOverride? previousOverride = null;
        if (state.Entries.TryGetValue(canonical.Key, out PatchCatalogAppliedEntry? existing))
        {
            if (string.Equals(existing.EntryFingerprint, canonical.EntryFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                problem = "That catalog entry is already enabled.";
                return false;
            }

            // A newer signed catalog changed this entry. Start from the
            // override that existed before the old catalog entry was enabled,
            // so stale recommended values do not mask the new recommendation.
            previousOverride = existing.PreviousOverride?.Clone();
            if (previousOverride is null)
            {
                updated.TitleOverrides.Remove(titleKey);
            }
            else
            {
                updated.TitleOverrides[titleKey] = previousOverride.Clone();
            }
        }
        else if (updated.TitleOverrides.TryGetValue(titleKey, out TitleOverride? current))
        {
            previousOverride = current.Clone();
        }

        if (!updated.TitleOverrides.TryGetValue(titleKey, out TitleOverride? baseOverride))
        {
            baseOverride = new TitleOverride();
        }

        TitleOverride merged = MergeUnder(baseOverride, canonical.RecommendedSettings);
        if (merged.IsEmpty)
        {
            updated.TitleOverrides.Remove(titleKey);
        }
        else
        {
            updated.TitleOverrides[titleKey] = merged;
        }

        updated.Normalize();
        if (!saveSettings(updated))
        {
            problem = "The recommended settings could not be saved; the catalog entry was not enabled.";
            return false;
        }

        var record = new PatchCatalogAppliedEntry
        {
            EntryKey = canonical.Key,
            EntryId = canonical.Id,
            TitleId = canonical.TitleId,
            CatalogVersion = catalog.CatalogVersion,
            EntryFingerprint = canonical.EntryFingerprint,
            EnabledUtc = DateTimeOffset.UtcNow,
            PreviousOverride = previousOverride?.Clone(),
            AppliedSummary = DescribeApplied(canonical),
            Patches = canonical.Patches.Select(static patch => patch.File).ToArray(),
        };
        state.Entries[canonical.Key] = record;
        if (!_stateStore.TrySave(state, out string stateError))
        {
            _ = saveSettings(settings);
            problem = stateError;
            return false;
        }

        return true;
    }

    /// <summary>Disables an enabled catalog entry and restores its previous per-title override.</summary>
    /// <param name="entry">Catalog entry to disable.</param>
    /// <param name="settings">Current shell settings; the caller's instance is not mutated.</param>
    /// <param name="saveSettings">Saves the restored settings, returning false on failure.</param>
    /// <param name="updated">Receives the settings with the previous override restored.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when both settings and the catalog state were saved.</returns>
    public bool TryDisable(
        PatchCatalogEntry entry,
        EmulatorSettings settings,
        Func<EmulatorSettings, bool> saveSettings,
        out EmulatorSettings updated,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(saveSettings);
        updated = settings.Clone();
        problem = string.Empty;

        PatchCatalogState state = _stateStore.Load(out string stateProblem);
        if (stateProblem.Length > 0)
        {
            problem = stateProblem;
            return false;
        }

        if (!state.Entries.TryGetValue(entry.Key, out PatchCatalogAppliedEntry? record))
        {
            problem = "That catalog entry is not enabled.";
            return false;
        }

        string titleKey = EmulatorSettings.TitleIdKey(record.TitleId);
        if (record.PreviousOverride is null)
        {
            updated.TitleOverrides.Remove(titleKey);
        }
        else
        {
            updated.TitleOverrides[titleKey] = record.PreviousOverride.Clone();
        }

        updated.Normalize();
        if (!saveSettings(updated))
        {
            problem = "The previous per-title settings could not be saved; the catalog entry was not disabled.";
            return false;
        }

        state.Entries.Remove(entry.Key);
        if (!_stateStore.TrySave(state, out string stateError))
        {
            _ = saveSettings(settings);
            problem = stateError;
            return false;
        }

        return true;
    }

    private static string DescribeApplied(PatchCatalogEntry entry)
    {
        var parts = new List<string>(2);
        if (entry.RecommendedSettings is not null)
        {
            string settingsText = TitleOverrideDescription.DescribeDelta(entry.RecommendedSettings);
            if (settingsText.Length > 0)
            {
                parts.Add("recommended settings: "
                          + settingsText.Replace(Environment.NewLine, ", ", StringComparison.Ordinal));
            }
        }

        if (entry.Patches.Count > 0)
        {
            parts.Add("patch files: " + string.Join(", ", entry.Patches.Select(static patch => patch.File)));
        }

        return parts.Count == 0 ? "enabled catalog entry" : string.Join("; ", parts);
    }

    private static TitleOverride MergeUnder(TitleOverride? existing, TitleOverride? recommended)
    {
        TitleOverride result = existing?.Clone() ?? new TitleOverride();
        result.Normalize();
        if (recommended is null)
        {
            return result;
        }

        TitleOverride rec = recommended.Clone();
        rec.Normalize();
        result.RamMb ??= rec.RamMb;
        result.Filter ??= rec.Filter;
        if (rec.Graphics is not null)
        {
            result.Graphics ??= new TitleGraphicsOverride();
            FillGraphicsMissing(result.Graphics, rec.Graphics);
        }

        if (rec.VideoFlags is not null)
        {
            result.VideoFlags ??= new TitleVideoFlagsOverride();
            FillVideoFlagsMissing(result.VideoFlags, rec.VideoFlags);
        }

        if (result.Input is null && rec.Input is not null)
        {
            result.Input = rec.Input.Clone();
        }

        result.Normalize();
        return result;
    }

    private static void FillGraphicsMissing(TitleGraphicsOverride target, TitleGraphicsOverride source)
    {
        target.Renderer ??= source.Renderer;
        target.PresentMode ??= source.PresentMode;
        target.Hdr ??= source.Hdr;
        target.HdrFormat ??= source.HdrFormat;
        target.HdrPaperWhiteNits ??= source.HdrPaperWhiteNits;
        target.HdrPeakNits ??= source.HdrPeakNits;
        target.HdrToneMap ??= source.HdrToneMap;
        target.SurfaceScale ??= source.SurfaceScale;
        target.Brightness ??= source.Brightness;
        target.Contrast ??= source.Contrast;
        target.Saturation ??= source.Saturation;
        target.Gamma ??= source.Gamma;
        target.IntegerScale ??= source.IntegerScale;
        target.Overscan ??= source.Overscan;
        target.CropLeft ??= source.CropLeft;
        target.CropRight ??= source.CropRight;
        target.CropTop ??= source.CropTop;
        target.CropBottom ??= source.CropBottom;
        target.Anisotropy ??= source.Anisotropy;
        target.Fxaa ??= source.Fxaa;
        target.Downsample ??= source.Downsample;
        target.ShaderPreset ??= source.ShaderPreset;
        target.ShaderPresetParams ??= source.ShaderPresetParams;
        target.Filtering ??= source.Filtering;
        target.StartupSize ??= source.StartupSize;
        target.VSync ??= source.VSync;
        target.FrameRateLimit ??= source.FrameRateLimit;
        target.FrameSkip ??= source.FrameSkip;
        target.FullscreenOnStartup ??= source.FullscreenOnStartup;
        target.FullscreenExclusive ??= source.FullscreenExclusive;
        target.AspectRatio ??= source.AspectRatio;
        target.Fit ??= source.Fit;
        target.AvPack ??= source.AvPack;
    }

    private static void FillVideoFlagsMissing(
        TitleVideoFlagsOverride target,
        TitleVideoFlagsOverride source)
    {
        target.Aspect ??= source.Aspect;
        target.Hdtv480p ??= source.Hdtv480p;
        target.Hdtv720p ??= source.Hdtv720p;
        target.Hdtv1080i ??= source.Hdtv1080i;
        target.Pal60 ??= source.Pal60;
    }
}
