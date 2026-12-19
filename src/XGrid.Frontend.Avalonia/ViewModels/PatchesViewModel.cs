using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.Patches;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Patches grouped under the title they target.</summary>
public sealed class PatchGroupItem
{
    /// <summary>Creates a title group.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="title">Display title.</param>
    /// <param name="patches">Patches for the title.</param>
    public PatchGroupItem(uint titleId, string title, IReadOnlyList<PatchItem> patches)
    {
        TitleId = titleId;
        Title = title;
        Patches = new ObservableCollection<PatchItem>(patches);
    }

    /// <summary>Gets the XBE certificate title id.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the display title.</summary>
    public string Title { get; }

    /// <summary>Gets the patches in apply order.</summary>
    public ObservableCollection<PatchItem> Patches { get; }

    /// <summary>Gets the title id text.</summary>
    public string TitleIdText => string.Create(CultureInfo.InvariantCulture, $"0x{TitleId:X8}");

    /// <summary>Gets the patch count text.</summary>
    public string PatchCountText => Patches.Count == 1
        ? "1 patch"
        : Patches.Count.ToString(CultureInfo.InvariantCulture) + " patches";
}

/// <summary>One patch file in the patch manager.</summary>
public sealed class PatchItem : ObservableObject
{
    private readonly MainWindowViewModel _shell;
    private readonly TitlePatch _patch;
    private bool _enabled;
    private bool _settingEnabled;

    /// <summary>Creates a patch row.</summary>
    /// <param name="shell">Application shell.</param>
    /// <param name="patch">Loaded patch.</param>
    internal PatchItem(MainWindowViewModel shell, TitlePatch patch)
    {
        _shell = shell;
        _patch = patch;
        _enabled = shell.PatchManager.IsEnabled(patch);
    }

    /// <summary>Gets the display name.</summary>
    public string Name => _patch.Name;

    /// <summary>Gets the bare file name.</summary>
    public string FileName => _patch.FileName;

    /// <summary>Gets a value indicating whether the patch came from a signed catalog.</summary>
    public bool IsCatalogPatch => _patch.IsCatalogPatch;

    /// <summary>Gets the signed catalog source label, or an empty string.</summary>
    public string SourceText => _patch.IsCatalogPatch
        ? "Signed catalog: " + _patch.CatalogEntryId
        : string.Empty;

    /// <summary>Gets the version text.</summary>
    public string VersionText => _patch.Version is { } version
        ? $"version {version >> 24}.{(version >> 16) & 0xFF}.{(version >> 8) & 0xFF}.{version & 0xFF}"
        : "any version";

    /// <summary>Gets the author, or an empty string.</summary>
    public string Author => _patch.Author;

    /// <summary>Gets the author line with a prefix, or an empty string.</summary>
    public string AuthorText => Author.Length == 0 ? string.Empty : "by " + Author;

    /// <summary>Gets a value indicating whether an author is recorded.</summary>
    public bool HasAuthor => Author.Length > 0;

    /// <summary>Gets the description, or an empty string.</summary>
    public string Description => _patch.Description;

    /// <summary>Gets a value indicating whether a description is recorded.</summary>
    public bool HasDescription => Description.Length > 0;

    /// <summary>Gets the notes, or an empty string.</summary>
    public string Notes => _patch.Notes;

    /// <summary>Gets a value indicating whether notes are recorded.</summary>
    public bool HasNotes => Notes.Length > 0;

    /// <summary>Gets the write count text.</summary>
    public string WriteCountText => _patch.WriteCount == 1
        ? "1 write"
        : _patch.WriteCount.ToString(CultureInfo.InvariantCulture) + " writes";

    /// <summary>Gets the apply order.</summary>
    public int Order => _patch.Order;

    /// <summary>Gets the apply order text.</summary>
    public string OrderText => "order " + _patch.Order.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets the conflict explanation, or an empty string.</summary>
    public string ConflictText => string.Join(Environment.NewLine, _patch.Conflicts);

    /// <summary>Gets a value indicating whether another patch conflicts with this one.</summary>
    public bool HasConflicts => _patch.HasConflicts;

    /// <summary>Gets a value indicating whether the file is valid and conflict-free.</summary>
    public bool IsReady => _enabled && !HasConflicts;

    /// <summary>Gets the status text.</summary>
    public string StatusText => HasConflicts
        ? "Conflict: skipped until resolved"
        : _enabled
            ? "Enabled"
            : "Disabled";

    /// <summary>Gets or sets the effective enabled state.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_settingEnabled || value == _enabled)
            {
                return;
            }

            _settingEnabled = true;
            bool stored = _shell.PatchManager.SetEnabled(_patch, value, out string problem);
            _settingEnabled = false;
            if (!stored)
            {
                _shell.AddLog(LogLevel.Warning, "Could not save the patch toggle: " + problem, reportBug: false, category: LogCategory.Patches);
                _shell.ShowToast("Could not save the patch toggle.");
                OnPropertyChanged();
                return;
            }

            _enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(StatusText));
            _shell.Patches.RefreshPatches();
        }
    }
}

/// <summary>Per-title patch manager: labels, toggles, conflicts and apply-now.</summary>
public sealed partial class PatchesViewModel : PageViewModel
{
    private uint _filterTitleId;
    private bool _filterPending;

    /// <summary>Creates the patch manager.</summary>
    /// <param name="shell">Application shell.</param>
    public PatchesViewModel(MainWindowViewModel shell)
        : base(shell)
    {
    }

    [ObservableProperty]
    private PatchGroupItem? _selectedGroup;

    [ObservableProperty]
    private bool _hasPatches;

    [ObservableProperty]
    private string _warning = string.Empty;

    [ObservableProperty]
    private string _lastApplyText = string.Empty;

    /// <summary>Gets the title groups.</summary>
    public ObservableCollection<PatchGroupItem> Groups { get; } = [];

    /// <summary>Gets a value indicating whether the empty state should be shown.</summary>
    public bool IsEmpty => !HasPatches;

    /// <summary>Gets a value indicating whether the loader reported invalid files.</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Gets a value indicating whether a title group is selected.</summary>
    public bool HasSelectedGroup => SelectedGroup is not null;

    /// <summary>Gets a value indicating whether Apply now targets the running title.</summary>
    public bool CanApplyNow => Shell.IsRunning
                               && (SelectedGroup is null
                                   || SelectedGroup.TitleId == Shell.CurrentTitleId);

    /// <summary>Gets a value indicating whether per-patch toggles are used at launch.</summary>
    public bool ApplyAtLaunch => Shell.Config.ApplyPatches;

    /// <summary>Gets the explanation of the global switch.</summary>
    public string ApplyAtLaunchText => ApplyAtLaunch
        ? "Apply patches is on: enabled, conflict-free patches run automatically when a matching title starts."
        : "Apply patches is off: toggles are saved but only Apply now runs a patch. Enable it in Settings > Titles for automatic launch application.";

    /// <summary>Public command: re-reads the patch folder and conflict state.</summary>
    [RelayCommand]
    public void RefreshPatches()
    {
        IReadOnlyList<TitlePatch> patches = Shell.PatchManager.LoadAll(out IReadOnlyList<string> errors);
        Warning = errors.Count == 0 ? string.Empty : string.Join(" ", errors);
        LastApplyText = Shell.LastPatchApplySummary;

        var groups = new Dictionary<uint, List<PatchItem>>();
        foreach (TitlePatch patch in patches)
        {
            if (!groups.TryGetValue(patch.TitleId, out List<PatchItem>? list))
            {
                list = [];
                groups[patch.TitleId] = list;
            }

            list.Add(new PatchItem(Shell, patch));
        }

        ReleaseGroups();
        foreach (KeyValuePair<uint, List<PatchItem>> pair in groups
                     .OrderByDescending(static pair => pair.Value.Any(patch => patch.IsReady))
                     .ThenBy(static pair => pair.Key))
        {
            List<PatchItem> ordered = pair.Value
                .OrderBy(static patch => patch.Order)
                .ThenBy(static patch => patch.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            Groups.Add(new PatchGroupItem(pair.Key, DescribeTitle(pair.Key), ordered));
        }

        HasPatches = Groups.Count > 0;
        PatchGroupItem? selected = _filterPending
            ? Groups.FirstOrDefault(group => group.TitleId == _filterTitleId)
            : null;
        selected ??= SelectedGroup is null
            ? null
            : Groups.FirstOrDefault(group => group.TitleId == SelectedGroup.TitleId);
        selected ??= Shell.IsRunning
            ? Groups.FirstOrDefault(group => group.TitleId == Shell.CurrentTitleId)
            : null;
        SelectedGroup = selected ?? Groups.FirstOrDefault();
        _filterPending = false;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ApplyAtLaunch));
        OnPropertyChanged(nameof(ApplyAtLaunchText));
        OnPropertyChanged(nameof(CanApplyNow));
    }

    /// <summary>Public command: opens the folder that holds the patch files.</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        Shell.OpenPatchesFolderCommand.Execute(null);
    }

    /// <summary>Public command: applies the enabled, conflict-free patches now.</summary>
    [RelayCommand]
    private void ApplyNow()
    {
        if (!Shell.TryApplyPatchesNow(out string problem))
        {
            Shell.ShowToast(problem);
            return;
        }

        LastApplyText = Shell.LastPatchApplySummary;
        OnPropertyChanged(nameof(LastApplyText));
        RefreshPatches();
    }

    /// <summary>Refreshes the page when navigation selects it.</summary>
    public void OnNavigatedTo()
    {
        RefreshPatches();
    }

    /// <summary>Selects the group for a title.</summary>
    /// <param name="game">Title to select, or null for the first group.</param>
    public void FilterTo(GameEntry? game)
    {
        _filterTitleId = game?.TitleId ?? 0;
        _filterPending = game is not null && _filterTitleId != 0;
        if (_filterPending)
        {
            RefreshPatches();
            SelectedGroup = Groups.FirstOrDefault(group => group.TitleId == _filterTitleId)
                            ?? SelectedGroup;
        }
    }

    partial void OnHasPatchesChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsEmpty));
    }

    partial void OnSelectedGroupChanged(PatchGroupItem? value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasSelectedGroup));
        OnPropertyChanged(nameof(CanApplyNow));
    }

    partial void OnWarningChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasWarning));
    }

    private string DescribeTitle(uint titleId)
    {
        foreach (GameListItem item in Shell.Library.Games)
        {
            if (item.Game.TitleId == titleId)
            {
                return item.Title;
            }
        }

        foreach (SaveStateEntry entry in Shell.ReadSaveStateEntries(out _))
        {
            if (entry.TitleId == titleId && !string.IsNullOrWhiteSpace(entry.Title))
            {
                return entry.Title;
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"Title {titleId:X8}");
    }

    private void ReleaseGroups()
    {
        Groups.Clear();
        HasPatches = false;
    }
}
