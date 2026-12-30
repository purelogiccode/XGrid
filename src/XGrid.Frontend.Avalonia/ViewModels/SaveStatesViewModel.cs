using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Views;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Saved states grouped under the title that owns them.</summary>
public sealed class SaveStateGroupItem
{
    /// <summary>Creates a title group.</summary>
    /// <param name="titleId">Title id, or 0 for legacy/unidentified states.</param>
    /// <param name="title">Display title.</param>
    /// <param name="states">States newest first.</param>
    public SaveStateGroupItem(uint titleId, string title, IReadOnlyList<SaveStateItem> states)
    {
        TitleId = titleId;
        Title = title;
        States = new ObservableCollection<SaveStateItem>(states);
    }

    /// <summary>Gets the title id, or 0 for legacy/unidentified states.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the display title.</summary>
    public string Title { get; }

    /// <summary>Gets the states, newest first.</summary>
    public ObservableCollection<SaveStateItem> States { get; }

    /// <summary>Gets the title id shown under the group name.</summary>
    public string TitleIdText => TitleId == 0
        ? "Unmanaged"
        : string.Create(CultureInfo.InvariantCulture, $"0x{TitleId:X8}");

    /// <summary>Gets the number of states in the group.</summary>
    public string StateCountText => States.Count == 1
        ? "1 state"
        : States.Count.ToString(CultureInfo.InvariantCulture) + " states";

    /// <summary>Gets the newest state's local save time.</summary>
    public string LastSavedText => States.Count == 0 || States[0].SavedAtUtc is not { } saved
        ? string.Empty
        : saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Releases the preview bitmaps of this group.</summary>
    public void Dispose()
    {
        foreach (SaveStateItem state in States)
        {
            state.Dispose();
        }

        States.Clear();
    }
}

/// <summary>One snapshot row in the save-state manager.</summary>
public sealed class SaveStateItem : IDisposable
{
    private const int ThumbnailWidth = 320;

    private readonly SaveStatesViewModel _owner;
    private readonly SaveStateEntry? _entry;
    private readonly string? _mismatch;
    private readonly bool _inStore;
    private Bitmap? _preview;

    /// <summary>Creates a row for one snapshot.</summary>
    /// <param name="owner">Manager that owns the row.</param>
    /// <param name="entry">Sidecar metadata, or null for an unmanaged snapshot.</param>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="bytes">VM-state size, or 0.</param>
    /// <param name="inStore">True when the running core reported the snapshot.</param>
    /// <param name="session">True for the automatic session state.</param>
    /// <param name="mismatch">Why the state cannot be loaded, or null.</param>
    public SaveStateItem(
        SaveStatesViewModel owner,
        SaveStateEntry? entry,
        string snapshotName,
        long bytes,
        bool inStore,
        bool session,
        string? mismatch)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
        _entry = entry;
        _mismatch = mismatch;
        _inStore = inStore;
        SnapshotName = snapshotName;
        Bytes = bytes;
        IsSession = session;

        if (entry is not null && !string.IsNullOrWhiteSpace(entry.PreviewPath))
        {
            _preview = LoadPreview(entry.PreviewPath);
        }

        LoadCommand = new AsyncRelayCommand(LoadAsync, () => CanLoad);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => CanDelete);
        RenameCommand = new AsyncRelayCommand(RenameAsync, () => CanRename);
        OverwriteCommand = new RelayCommand(Overwrite, () => CanOverwrite);
    }

    /// <summary>Gets the snapshot name.</summary>
    public string SnapshotName { get; }

    /// <summary>Gets the VM-state size in bytes, or 0.</summary>
    public long Bytes { get; }

    /// <summary>Gets a value indicating whether this is the automatic session snapshot.</summary>
    public bool IsSession { get; }

    /// <summary>Gets the sidecar entry, or null for an unmanaged snapshot.</summary>
    public SaveStateEntry? Entry => _entry;

    /// <summary>Gets the display label.</summary>
    public string Label => IsSession
        ? "Automatic session state"
        : _entry?.DisplayLabel ?? SnapshotName;

    /// <summary>Gets the slot or origin text.</summary>
    public string OriginText => IsSession
        ? "Automatic"
        : _entry is { Slot: > 0 } entry
            ? string.Create(CultureInfo.InvariantCulture, $"Slot {entry.Slot}")
            : _entry is null
                ? "Unmanaged"
                : "Named state";

    /// <summary>Gets the title the state belongs to.</summary>
    public string TitleText => _entry?.Title is { Length: > 0 } title
        ? title
        : IsSession
            ? "Xbox dashboard"
            : "Unidentified snapshot";

    /// <summary>Gets the title id text, or an empty string.</summary>
    public string TitleIdText => _entry is { TitleId: > 0 } entry
        ? string.Create(CultureInfo.InvariantCulture, $"0x{entry.TitleId:X8}")
        : string.Empty;

    /// <summary>Gets the local save time.</summary>
    public DateTimeOffset? SavedAtUtc => _entry?.SavedAtUtc;

    /// <summary>Gets the formatted save time.</summary>
    public string SavedText => SavedAtUtc is { } saved
        ? saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : "Unknown";

    /// <summary>Gets the formatted VM-state size.</summary>
    public string SizeText => Bytes > 0 ? FormatBytes(Bytes) : "—";

    /// <summary>Gets the core version/build text.</summary>
    public string CoreText => _entry is null
        ? string.Empty
        : string.IsNullOrWhiteSpace(_entry.CoreBuild)
            ? _entry.CoreVersion
            : "Core " + _entry.CoreVersion + " · " + ShortBuild(_entry.CoreBuild);

    /// <summary>Gets the snapshot name shown in the row.</summary>
    public string NameText => SnapshotName;

    /// <summary>Gets the decoded preview, or null.</summary>
    public Bitmap? Preview => _preview;

    /// <summary>Gets the compatibility/status text.</summary>
    public string StatusText
    {
        get
        {
            if (IsSession)
            {
                return "Shown read-only; automatic resume validates it on the next launch.";
            }

            if (!string.IsNullOrWhiteSpace(_mismatch))
            {
                return "Not loadable: " + _mismatch;
            }

            if (!_inStore && _owner.Shell.IsRunning)
            {
                return "Not present in the running snapshot store.";
            }

            if (_entry is null)
            {
                return "Legacy snapshot without sidecar metadata.";
            }

            return _inStore ? "Ready to load." : "Compatible.";
        }
    }

    /// <summary>Gets a value indicating whether the state can be loaded or booted.</summary>
    public bool CanLoad
    {
        get
        {
            if (IsSession || !string.IsNullOrWhiteSpace(_mismatch))
            {
                return false;
            }

            if (!_inStore && _owner.Shell.IsRunning)
            {
                return false;
            }

            return _owner.Shell.IsRunning || _entry is not null;
        }
    }

    /// <summary>Gets a value indicating whether the state can be deleted or forgotten.</summary>
    public bool CanDelete => !IsSession && _owner.Shell.IsRunning && (_inStore || _entry is not null);

    /// <summary>Gets a value indicating whether the label can be changed.</summary>
    public bool CanRename => !IsSession && _entry is not null;

    /// <summary>Gets a value indicating whether this row can overwrite its slot now.</summary>
    public bool CanOverwrite => !IsSession
                                && _owner.Shell.IsRunning
                                && _entry is { Slot: > 0 }
                                && _owner.Shell.CurrentTitleId == _entry.TitleId;

    /// <summary>Gets the command that loads or boots the state.</summary>
    public IAsyncRelayCommand LoadCommand { get; }

    /// <summary>Gets the command that deletes the snapshot.</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

    /// <summary>Gets the command that renames the user label.</summary>
    public IAsyncRelayCommand RenameCommand { get; }

    /// <summary>Gets the command that overwrites the slot with the running state.</summary>
    public IRelayCommand OverwriteCommand { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        _preview?.Dispose();
        _preview = null;
    }

    private async Task LoadAsync()
    {
        if (_owner.Shell.IsRunning)
        {
            if (!_owner.Shell.TryLoadSaveState(SnapshotName, out string problem))
            {
                _owner.Shell.ShowToast(problem);
            }

            return;
        }

        if (_entry is null)
        {
            _owner.Shell.ShowToast("The state has no metadata and cannot be booted on its own.");
            return;
        }

        GameEntry? game = _owner.Shell.FindGameForSaveState(_entry);
        if (game is null)
        {
            _owner.Shell.ShowToast("The title for this save state is not in the library.");
            return;
        }

        _owner.Shell.BootWithSaveState(game, _entry);
        await Task.CompletedTask.ConfigureAwait(true);
    }

    private async Task DeleteAsync()
    {
        Window? owner = _owner.Shell.Dialogs.Window;
        if (owner is null)
        {
            return;
        }

        bool confirmed = await ConfirmWindow.ShowAsync(
                owner,
                "Delete save state?",
                $"Delete '{Label}' from the snapshot store? This cannot be undone.",
                "Delete")
            .ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        if (!_owner.Shell.TryDeleteSaveState(SnapshotName, out string problem))
        {
            _owner.Shell.ShowToast(problem);
        }
    }

    private async Task RenameAsync()
    {
        if (_entry is null)
        {
            return;
        }

        Window? owner = _owner.Shell.Dialogs.Window;
        if (owner is null)
        {
            return;
        }

        string? label = await TextPromptWindow.ShowAsync(
                owner,
                "Rename save state",
                "Label shown in the save-state manager:",
                _entry.DisplayLabel,
                hint: "The snapshot file name and the game image are not changed.")
            .ConfigureAwait(true);
        if (label is null)
        {
            return;
        }

        if (!_owner.Shell.RenameSaveState(SnapshotName, label, out string problem))
        {
            _owner.Shell.ShowToast(problem);
        }
    }

    private void Overwrite()
    {
        if (_entry is { Slot: > 0 } entry)
        {
            _owner.Shell.SaveStateToSlot(entry.Slot);
        }
    }

    private static Bitmap? LoadPreview(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using FileStream stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, ThumbnailWidth);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            Log.Debug(exception, "Could not decode a save-state preview: {Path}", path);
            return null;
        }
    }

    private static string ShortBuild(string build)
    {
        return build.Length <= 12 ? build : build[..12];
    }

    private static string FormatBytes(long bytes)
    {
        const double kib = 1024;
        const double mib = kib * 1024;
        const double gib = mib * 1024;
        return bytes >= gib
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes / gib:0.0} GiB")
            : bytes >= mib
                ? string.Create(CultureInfo.InvariantCulture, $"{bytes / mib:0.0} MiB")
                : string.Create(CultureInfo.InvariantCulture, $"{bytes / kib:0.0} KiB");
    }
}

/// <summary>Save-state manager: games, states, previews and the automatic session state.</summary>
public sealed partial class SaveStatesViewModel : PageViewModel, IDisposable
{
    private readonly SessionStateStore _sessionStore = new();
    private uint _filterTitleId;
    private bool _filterPending;

    /// <summary>Creates the save-state manager.</summary>
    /// <param name="shell">Application shell.</param>
    public SaveStatesViewModel(MainWindowViewModel shell)
        : base(shell)
    {
    }

    [ObservableProperty]
    private SaveStateGroupItem? _selectedGroup;

    [ObservableProperty]
    private SaveStateItem? _sessionState;

    [ObservableProperty]
    private bool _hasStates;

    [ObservableProperty]
    private bool _hasSessionState;

    [ObservableProperty]
    private string _warning = string.Empty;

    /// <summary>Gets the title groups, newest first.</summary>
    public ObservableCollection<SaveStateGroupItem> Groups { get; } = [];

    /// <summary>Gets a value indicating whether there are no states to show.</summary>
    public bool IsEmpty => !HasStates && !HasSessionState;

    /// <summary>Gets a value indicating whether the sidecar reported a warning.</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Gets a value indicating whether a title group is selected.</summary>
    public bool HasSelectedGroup => SelectedGroup is not null;

    /// <summary>Gets a value indicating whether a save-state operation is pending.</summary>
    public bool HasPendingOperation => Shell.HasSaveStatePending;

    /// <summary>Gets the pending save-state description with elapsed seconds.</summary>
    public string PendingOperationText => Shell.SaveStatePendingText;

    /// <summary>Gets a value indicating whether the selected title can accept a new save.</summary>
    public bool CanSaveCurrent => Shell.IsRunning
                                  && !Shell.HasSaveStatePending
                                  && (SelectedGroup is null
                                      || SelectedGroup.TitleId == 0
                                      || SelectedGroup.TitleId == Shell.CurrentTitleId);

    /// <summary>Refreshes the pending-state bindings after the shell queue changes.</summary>
    public void RefreshPendingOperation()
    {
        OnPropertyChanged(nameof(HasPendingOperation));
        OnPropertyChanged(nameof(PendingOperationText));
        OnPropertyChanged(nameof(CanSaveCurrent));
    }

    /// <summary>Public command: re-reads the sidecar and the running core's snapshot list.</summary>
    [RelayCommand]
    public void RefreshSaveStates()
    {
        IReadOnlyList<SaveStateEntry> entries = Shell.ReadSaveStateEntries(out string sidecarProblem);
        IReadOnlyList<SaveStateSnapshot> snapshots = Shell.ReadSaveStateSnapshots();
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (SaveStateSnapshot snapshot in snapshots)
        {
            names.Add(snapshot.Name);
            sizes[snapshot.Name] = snapshot.VmStateBytes;
        }

        bool running = Shell.IsRunning;
        var groups = new Dictionary<uint, List<SaveStateItem>>();
        var groupTitles = new Dictionary<uint, string>();
        var managedNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (SaveStateEntry entry in entries)
        {
            managedNames.Add(entry.SnapshotName);
            Add(entry.TitleId, entry.Title, CreateItem(entry, name: null, running, names, sizes));
        }

        foreach (string name in names)
        {
            if (SessionSnapshotNames.IsSession(name) || managedNames.Contains(name))
            {
                continue;
            }

            uint titleId = SaveStateSlotNames.TryParse(name, out uint parsedTitleId, out _)
                ? parsedTitleId
                : 0;
            string title = titleId == 0
                ? "Legacy quick slots"
                : string.Create(CultureInfo.InvariantCulture, $"Title {titleId:X8}");
            Add(titleId, title, CreateItem(entry: null, name, running, names, sizes));
        }

        var nextGroups = new List<SaveStateGroupItem>(groups.Count);
        foreach (KeyValuePair<uint, List<SaveStateItem>> pair in groups)
        {
            List<SaveStateItem> states = pair.Value
                .OrderByDescending(static state => state.SavedAtUtc)
                .ThenBy(static state => state.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            nextGroups.Add(new SaveStateGroupItem(
                pair.Key,
                groupTitles.TryGetValue(pair.Key, out string? title) ? title : "Unidentified states",
                states));
        }

        nextGroups.Sort(static (left, right) =>
        {
            DateTimeOffset l = left.States.Count > 0 && left.States[0].SavedAtUtc is { } ls
                ? ls
                : DateTimeOffset.MinValue;
            DateTimeOffset r = right.States.Count > 0 && right.States[0].SavedAtUtc is { } rs
                ? rs
                : DateTimeOffset.MinValue;
            return r.CompareTo(l);
        });

        ReleaseGroups();
        foreach (SaveStateGroupItem group in nextGroups)
        {
            Groups.Add(group);
        }

        HasStates = Groups.Count > 0;
        BuildSessionState(names, sizes, running);
        Warning = sidecarProblem;

        SaveStateGroupItem? select = null;
        if (_filterPending && _filterTitleId != 0)
        {
            select = Groups.FirstOrDefault(group => group.TitleId == _filterTitleId);
        }

        select ??= SelectedGroup is null
            ? null
            : Groups.FirstOrDefault(group => group.TitleId == SelectedGroup.TitleId);
        select ??= running
            ? Groups.FirstOrDefault(group => group.TitleId == Shell.CurrentTitleId)
            : null;
        SelectedGroup = select ?? Groups.FirstOrDefault();
        _filterPending = false;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanSaveCurrent));

        void Add(uint titleId, string title, SaveStateItem item)
        {
            if (!groups.TryGetValue(titleId, out List<SaveStateItem>? list))
            {
                list = [];
                groups[titleId] = list;
                groupTitles[titleId] = string.IsNullOrWhiteSpace(title)
                    ? "Unidentified states"
                    : title;
            }

            list.Add(item);
        }
    }

    /// <summary>Public command: opens the folder that holds the sidecar and previews.</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        Shell.OpenSaveStatesFolderCommand.Execute(null);
    }

    /// <summary>Saves the running machine to a quick slot.</summary>
    /// <param name="slotText">Slot number as command text.</param>
    [RelayCommand]
    private void SaveCurrent(string? slotText)
    {
        if (!int.TryParse(slotText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
            || !SaveStateSlotNames.IsValidSlot(slot))
        {
            return;
        }

        Shell.SaveStateToSlot(slot);
    }

    /// <summary>Refreshes the page when navigation selects it.</summary>
    public void OnNavigatedTo()
    {
        RefreshPendingOperation();
        RefreshSaveStates();
    }

    /// <summary>Selects the group for a title, or the newest group when null.</summary>
    /// <param name="game">Title to select, or null.</param>
    public void FilterTo(GameEntry? game)
    {
        _filterTitleId = game?.TitleId ?? 0;
        _filterPending = game is not null && _filterTitleId != 0;
        if (game is not null && _filterTitleId == 0)
        {
            Shell.ShowToast("The selected title has no title id yet; choose its save-state group manually.");
        }

        if (_filterPending)
        {
            RefreshSaveStates();
            SelectedGroup = Groups.FirstOrDefault(group => group.TitleId == _filterTitleId)
                            ?? SelectedGroup;
        }
    }

    /// <summary>Releases the decoded previews.</summary>
    public void Dispose()
    {
        ReleaseGroups();
        SessionState?.Dispose();
        SessionState = null;
        Groups.Clear();
        HasStates = false;
        HasSessionState = false;
    }

    partial void OnSelectedGroupChanged(SaveStateGroupItem? value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSelectedGroup));
        OnPropertyChanged(nameof(CanSaveCurrent));
    }

    partial void OnWarningChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasWarning));
    }

    partial void OnHasStatesChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsEmpty));
    }

    partial void OnHasSessionStateChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsEmpty));
    }

    private SaveStateItem CreateItem(
        SaveStateEntry? entry,
        string? name,
        bool running,
        HashSet<string> names,
        Dictionary<string, long> sizes)
    {
        string snapshotName = name ?? entry!.SnapshotName;
        bool inStore = !running || names.Contains(snapshotName);
        sizes.TryGetValue(snapshotName, out long bytes);
        if (bytes == 0 && entry is not null)
        {
            bytes = entry.SnapshotBytes;
        }

        string? mismatch;
        if (entry is null)
        {
            mismatch = null;
        }
        else if (running)
        {
            mismatch = Shell.DescribeSaveStateMismatch(entry);
        }
        else
        {
            // Booting validates the core version and store once the core runs.
            mismatch = Shell.FindGameForSaveState(entry) is null
                ? "the title is not in the library"
                : null;
        }

        return new SaveStateItem(this, entry, snapshotName, bytes, inStore, session: false, mismatch);
    }

    private void BuildSessionState(
        HashSet<string> names,
        Dictionary<string, long> sizes,
        bool running)
    {
        SessionState?.Dispose();
        SessionState = null;

        string snapshotName;
        if (_sessionStore.TryLoad(out SessionStateMetadata metadata)
            && SessionSnapshotNames.IsSession(metadata.SnapshotName))
        {
            snapshotName = metadata.SnapshotName;
            sizes.TryGetValue(snapshotName, out long bytes);
            var entry = new SaveStateEntry
            {
                SnapshotName = snapshotName,
                TitleId = metadata.TitleId,
                Title = metadata.Title,
                Label = "Automatic session state",
                CoreVersion = metadata.CoreVersion,
                CoreBuild = metadata.CoreBuild,
                CoreId = metadata.CoreId,
                DiscPath = metadata.DiscPath,
                HddPath = metadata.HddPath,
                SavedAtUtc = metadata.SavedAtUtc,
                SnapshotBytes = bytes,
            };
            SessionState = new SaveStateItem(
                this,
                entry,
                snapshotName,
                bytes,
                inStore: !running || names.Contains(snapshotName),
                session: true,
                mismatch: null);
        }
        else if (names.Contains(SessionSnapshotNames.Primary)
                 || names.Contains(SessionSnapshotNames.Backup))
        {
            snapshotName = names.Contains(SessionSnapshotNames.Primary)
                ? SessionSnapshotNames.Primary
                : SessionSnapshotNames.Backup;
            sizes.TryGetValue(snapshotName, out long bytes);
            SessionState = new SaveStateItem(
                this,
                entry: null,
                snapshotName,
                bytes,
                inStore: true,
                session: true,
                mismatch: null);
        }

        HasSessionState = SessionState is not null;
    }

    private void ReleaseGroups()
    {
        foreach (SaveStateGroupItem group in Groups)
        {
            group.Dispose();
        }

        Groups.Clear();
        HasStates = false;
    }
}
