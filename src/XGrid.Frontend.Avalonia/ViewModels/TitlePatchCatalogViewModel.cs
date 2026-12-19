using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Patches;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One signed catalog entry shown on a title's information page.</summary>
public sealed class PatchCatalogEntryItem : ObservableObject
{
    private readonly MainWindowViewModel _shell;
    private readonly TitlePatchCatalogViewModel _owner;
    private readonly PatchCatalogEntry _entry;
    private readonly bool _stale;
    private readonly string _catalogVersion;
    private readonly DateTimeOffset? _enabledUtc;
    private bool _enabled;
    private bool _changing;
    private string _conflictText = string.Empty;

    internal PatchCatalogEntryItem(
        MainWindowViewModel shell,
        TitlePatchCatalogViewModel owner,
        PatchCatalogEntry entry,
        PatchCatalogAppliedEntry? applied)
    {
        _shell = shell;
        _owner = owner;
        _entry = entry;
        _enabled = applied is not null;
        _stale = applied is not null
                 && !string.Equals(
                     applied.EntryFingerprint,
                     entry.EntryFingerprint,
                     StringComparison.OrdinalIgnoreCase);
        _enabledUtc = applied?.EnabledUtc;
        _catalogVersion = applied?.CatalogVersion ?? string.Empty;
    }

    /// <summary>Gets the catalog entry display title.</summary>
    public string Name => _entry.DisplayTitle;

    /// <summary>Gets the stable catalog entry id.</summary>
    public string EntryId => _entry.Id;

    /// <summary>Gets the author recorded by the signed catalog.</summary>
    public string Author => _entry.Author;

    /// <summary>Gets the author line.</summary>
    public string AuthorText => "by " + Author;

    /// <summary>Gets the license recorded by the signed catalog.</summary>
    public string License => _entry.License;

    /// <summary>Gets the license line.</summary>
    public string LicenseText => "License: " + License;

    /// <summary>Gets the compatibility notes or known issues, or an empty string.</summary>
    public string CompatibilityNotes => _entry.CompatibilityNotes;

    /// <summary>Gets a value indicating whether compatibility notes are present.</summary>
    public bool HasCompatibilityNotes => CompatibilityNotes.Length > 0;

    /// <summary>Gets the readable list of recommended per-title settings.</summary>
    public string RecommendedSettingsText => _entry.RecommendedSettings is null || !_entry.HasRecommendedSettings
        ? string.Empty
        : TitleOverrideDescription.DescribeDelta(_entry.RecommendedSettings)
            .Replace(Environment.NewLine, " · ", StringComparison.Ordinal);

    /// <summary>Gets a value indicating whether the entry recommends settings.</summary>
    public bool HasRecommendedSettings => _entry.HasRecommendedSettings;

    /// <summary>Gets the verified patch files supplied by the entry.</summary>
    public string PatchesText => _entry.Patches.Count == 0
        ? "No catalog patch files."
        : "Patches: " + string.Join(", ", _entry.Patches.Select(static patch => patch.File));

    /// <summary>Gets the version constraint of the catalog entry.</summary>
    public string VersionText => _entry.Version is { } version
        ? string.Create(
            CultureInfo.InvariantCulture,
            $"version {version >> 24}.{(version >> 16) & 0xFF}.{(version >> 8) & 0xFF}.{version & 0xFF}")
        : "any version";

    /// <summary>Gets a value indicating whether a different signed catalog version was recorded.</summary>
    public bool IsStale => _stale;

    /// <summary>Gets the catalog record summary, or an empty string when not enabled.</summary>
    public string StatusText
    {
        get
        {
            if (_stale)
            {
                return "The signed catalog changed since this entry was enabled; its patches are skipped. Disable to undo, then enable the updated entry.";
            }

            if (!_enabled)
            {
                return "Not enabled";
            }

            string when = _enabledUtc is { } timestamp
                ? timestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                : "just now";
            return _catalogVersion.Length > 0
                ? $"Enabled from catalog {_catalogVersion} at {when}; applies on the next launch or with Apply now."
                : $"Enabled at {when}; applies on the next launch or with Apply now.";
        }
    }

    /// <summary>Gets the conflict explanation, or an empty string.</summary>
    public string ConflictText => _conflictText;

    /// <summary>Gets a value indicating whether a catalog patch conflicts with another patch.</summary>
    public bool HasConflicts => ConflictText.Length > 0;

    /// <summary>Gets or sets the effective enabled state and persists the toggle.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_changing || value == _enabled)
            {
                return;
            }

            _changing = true;
            bool stored = _shell.TrySetPatchCatalogEntry(_entry, value, out string problem);
            _changing = false;
            if (!stored)
            {
                _shell.ShowToast(problem);
                OnPropertyChanged();
                return;
            }

            _enabled = value;
            OnPropertyChanged();
            _owner.Refresh();
        }
    }

    internal void SetConflicts(IReadOnlyList<TitlePatch> patches)
    {
        string[] conflicts = patches
            .Where(patch => string.Equals(
                patch.CatalogEntryKey,
                _entry.Key,
                StringComparison.OrdinalIgnoreCase)
                && patch.HasConflicts)
            .SelectMany(static patch => patch.Conflicts)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _conflictText = string.Join(Environment.NewLine, conflicts);
        OnPropertyChanged(nameof(ConflictText));
        OnPropertyChanged(nameof(HasConflicts));
    }
}

/// <summary>
/// Title-page section that lists verified signed patch-catalog entries for one
/// title and lets the user enable or undo each entry.
/// </summary>
public sealed class TitlePatchCatalogViewModel : ObservableObject
{
    private readonly uint _titleId;
    private readonly uint _version;
    private readonly PatchCatalogManager _catalog;
    private readonly MainWindowViewModel _shell;
    private string _statusText = string.Empty;
    private string _warning = string.Empty;

    /// <summary>Creates the title-page catalog section.</summary>
    /// <param name="titleId">XBE certificate title id of the game.</param>
    /// <param name="version">XBE certificate version of the game.</param>
    /// <param name="catalog">Signed patch catalog manager.</param>
    /// <param name="shell">Application shell.</param>
    internal TitlePatchCatalogViewModel(
        uint titleId,
        uint version,
        PatchCatalogManager catalog,
        MainWindowViewModel shell)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(shell);
        _titleId = titleId;
        _version = version;
        _catalog = catalog;
        _shell = shell;
        RefreshCommand = new RelayCommand(Refresh);
        OpenFolderCommand = new RelayCommand(() => shell.OpenPatchCatalogFolderCommand.Execute(null));
        Refresh();
    }

    /// <summary>Gets the catalog entries for this title.</summary>
    public ObservableCollection<PatchCatalogEntryItem> Entries { get; } = [];

    /// <summary>Gets a value indicating whether no entries target this title.</summary>
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>Gets the catalog section status line.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            _statusText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Gets catalog verification warnings, or an empty string.</summary>
    public string Warning
    {
        get => _warning;
        private set
        {
            _warning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasWarning));
        }
    }

    /// <summary>Gets a value indicating whether warnings are present.</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Gets the command that re-reads the signed catalog and state.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Gets the command that opens the catalog folder.</summary>
    public IRelayCommand OpenFolderCommand { get; }

    /// <summary>Re-loads and verifies the catalog and refreshes the title entries.</summary>
    public void Refresh()
    {
        PatchCatalog catalog = _catalog.LoadCatalog(out IReadOnlyList<string> catalogErrors);
        IReadOnlyList<PatchCatalogAppliedEntry> applied = _catalog.LoadApplied(out IReadOnlyList<string> stateErrors);
        var errors = new List<string>();
        errors.AddRange(catalogErrors);
        errors.AddRange(stateErrors);

        Entries.Clear();
        if (catalog.HasManifest)
        {
            IReadOnlyList<PatchCatalogEntry> matches =
                PatchCatalogManager.SelectForTitle(catalog, _titleId, _version);
            IReadOnlyList<TitlePatch> allPatches = _shell.PatchManager.LoadAll(out _);
            var records = new Dictionary<string, PatchCatalogAppliedEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (PatchCatalogAppliedEntry record in applied)
            {
                records[record.EntryKey] = record;
            }

            foreach (PatchCatalogEntry entry in matches)
            {
                records.TryGetValue(entry.Key, out PatchCatalogAppliedEntry? record);
                var item = new PatchCatalogEntryItem(_shell, this, entry, record);
                if (item.IsStale)
                {
                    errors.Add(
                        $"Catalog entry '{entry.Id}' changed since it was enabled; its patches are skipped until you disable and re-enable it.");
                }

                item.SetConflicts(allPatches);
                Entries.Add(item);
            }

            StatusText = matches.Count == 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Signed catalog {catalog.CatalogVersion} has no entries for title 0x{_titleId:X8}.")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"Signed catalog {catalog.CatalogVersion}: {matches.Count} verified entry/entries for title 0x{_titleId:X8}. Existing per-title values win over recommended settings.");
        }
        else
        {
            StatusText = catalogErrors.Count > 0
                ? "The signed patch catalog was not accepted; see the warning below. User-supplied patch files still load normally from the patches folder."
                : "No signed patch catalog is installed. User-supplied patch files still load normally from the patches folder.";
        }

        Warning = string.Join(Environment.NewLine, errors.Distinct(StringComparer.Ordinal));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
