using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One controller expansion slot on the memory-cards page.</summary>
public sealed partial class MemoryCardSlotItem : ObservableObject
{
    [ObservableProperty]
    private string _displayPath = string.Empty;

    [ObservableProperty]
    private string _state = string.Empty;

    [ObservableProperty]
    private bool _isAttached;

    [ObservableProperty]
    private bool _hasImage;

    /// <summary>Creates a slot row.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public MemoryCardSlotItem(int player, int slot)
    {
        Player = player;
        Slot = slot;
    }

    /// <summary>Gets the controller port.</summary>
    public int Player { get; }

    /// <summary>Gets the expansion slot.</summary>
    public int Slot { get; }

    /// <summary>Gets the row title.</summary>
    public string Title => $"Player {Player + 1} - Slot {(char)('A' + Slot)}";
}

/// <summary>One file or directory in a memory card's FATX tree.</summary>
public sealed class MemoryCardEntryItem
{
    /// <summary>Creates a browser row.</summary>
    /// <param name="name">Entry name.</param>
    /// <param name="path">FATX path including the current directory.</param>
    /// <param name="isDirectory">True for a directory.</param>
    /// <param name="size">Entry size in bytes.</param>
    /// <param name="open">Callback for a directory.</param>
    /// <param name="export">Callback for a file.</param>
    /// <param name="rename">Callback that starts a rename.</param>
    /// <param name="delete">Callback that starts a delete.</param>
    /// <param name="indices">
    /// Media-browse directory indices that reach this entry, or null for a
    /// listing that came from the managed reader.
    /// </param>
    /// <param name="isReadOnly">True when the FATX entry carries the read-only attribute.</param>
    public MemoryCardEntryItem(
        string name,
        string path,
        bool isDirectory,
        uint size,
        Func<MemoryCardEntryItem, Task> open,
        Func<MemoryCardEntryItem, Task> export,
        Func<MemoryCardEntryItem, Task> rename,
        Func<MemoryCardEntryItem, Task> delete,
        IReadOnlyList<int>? indices = null,
        bool isReadOnly = false)
    {
        Name = name;
        Path = path;
        IsDirectory = isDirectory;
        IsReadOnly = isReadOnly;
        Indices = indices ?? [];
        SizeLabel = isDirectory ? string.Empty : FormatSize(size);
        OpenCommand = new AsyncRelayCommand(() => open(this), () => IsDirectory);
        ExportCommand = new AsyncRelayCommand(() => export(this), () => !IsDirectory);
        RenameCommand = new AsyncRelayCommand(() => rename(this), () => !IsReadOnly);
        DeleteCommand = new AsyncRelayCommand(() => delete(this), () => !IsReadOnly);
    }

    /// <summary>Gets the entry name.</summary>
    public string Name { get; }

    /// <summary>Gets the FATX path.</summary>
    public string Path { get; }

    /// <summary>Gets a value indicating whether this is a directory.</summary>
    public bool IsDirectory { get; }

    /// <summary>Gets a value indicating whether the entry is marked read-only.</summary>
    public bool IsReadOnly { get; }

    /// <summary>Gets the media-browse indices that reach this entry.</summary>
    public IReadOnlyList<int> Indices { get; }

    /// <summary>Gets the formatted size, or an empty string for a directory.</summary>
    public string SizeLabel { get; }

    /// <summary>Gets the command that opens a directory.</summary>
    public IAsyncRelayCommand OpenCommand { get; }

    /// <summary>Gets the command that exports a file.</summary>
    public IAsyncRelayCommand ExportCommand { get; }

    /// <summary>Gets the command that starts renaming this entry.</summary>
    public IAsyncRelayCommand RenameCommand { get; }

    /// <summary>Gets the command that starts deleting this entry.</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

    private static string FormatSize(uint size)
    {
        return size < 1024
            ? size.ToString("N0", CultureInfo.CurrentCulture) + " B"
            : (size / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
    }
}

/// <summary>
/// Memory-card manager: attaches FATX memory units to controller expansion
/// slots, creates blank cards and browses or exports save data. The core owns
/// the live USB device; this page only selects images and reads them for export.
/// </summary>
public sealed partial class MemoryCardsViewModel : PageViewModel
{
    private const int PlayerCount = 4;
    private const int SlotCount = 2;

    private readonly DispatcherTimer _timer;
    private MemoryCardChangeRunner? _runner;
    private MemoryCardSlotItem? _pendingSlot;
    private string _pendingPath = string.Empty;
    private string _browserPath = "\\";
    private readonly List<int> _browserIndices = [];

    [ObservableProperty]
    private MemoryCardSlotItem? _selectedSlot;

    [ObservableProperty]
    private string _currentPath = "\\";

    [ObservableProperty]
    private string _browserStatus = "Select a slot to browse its saves.";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _canGoUp;

    [ObservableProperty]
    private bool _hasEntries;

    [ObservableProperty]
    private bool _hasBackup;

    [ObservableProperty]
    private bool _isRestorePending;

    [ObservableProperty]
    private string _restorePrompt = string.Empty;

    [ObservableProperty]
    private bool _isRenameOpen;

    [ObservableProperty]
    private string _renameText = string.Empty;

    [ObservableProperty]
    private string _renamePrompt = string.Empty;

    [ObservableProperty]
    private bool _isDeletePending;

    [ObservableProperty]
    private string _deletePrompt = string.Empty;

    [ObservableProperty]
    private bool _isNewFolderOpen;

    [ObservableProperty]
    private string _newFolderText = string.Empty;

    private MemoryCardEntryItem? _renameEntry;
    private MemoryCardEntryItem? _deleteEntry;

    /// <summary>Creates the memory-cards page.</summary>
    /// <param name="shell">Application shell.</param>
    public MemoryCardsViewModel(MainWindowViewModel shell)
        : base(shell)
    {
        for (int player = 0; player < PlayerCount; player++)
        {
            for (int slot = 0; slot < SlotCount; slot++)
            {
                Slots.Add(new MemoryCardSlotItem(player, slot));
            }
        }

        SelectedSlot = Slots[0];
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += OnTimerTick;
        UpdateSlotStates();
    }

    /// <summary>Gets the eight controller expansion slots.</summary>
    public ObservableCollection<MemoryCardSlotItem> Slots { get; } = [];

    /// <summary>Gets the files and folders in the current directory.</summary>
    public ObservableCollection<MemoryCardEntryItem> Entries { get; } = [];

    /// <summary>Gets a value indicating whether the selected core does not support memory units.</summary>
    public bool IsUnsupported => !Shell.SupportsMemoryUnits;

    /// <summary>Gets a value indicating whether a card can be attached right now.</summary>
    public bool CanAttach => Shell.SupportsMemoryUnits && SelectedSlot is not null && !IsBusy;

    /// <summary>Gets a value indicating whether the selected slot holds an image.</summary>
    public bool CanEject => Shell.SupportsMemoryUnits && SelectedSlot?.HasImage == true && !IsBusy;

    /// <summary>
    /// Gets a value indicating whether the card's contents can be edited. The
    /// card must not be attached to a running core while its image is rewritten.
    /// </summary>
    public bool CanEdit => Shell.SupportsMemoryUnits
        && SelectedSlot is { HasImage: true, IsAttached: false } && !IsBusy;

    /// <summary>Gets a value indicating whether the selected card can be restored from its backup.</summary>
    public bool CanRestoreBackup => CanEdit && HasBackup;

    partial void OnHasBackupChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(CanRestoreBackup));
        RestoreBackupCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Refreshes the slot states from the saved configuration and the core.</summary>
    public void OnNavigatedTo()
    {
        CloseEditors();
        OnPropertyChanged(nameof(IsUnsupported));
        UpdateSlotStates();
        ReloadEntries();
    }

    partial void OnSelectedSlotChanged(MemoryCardSlotItem? value)
    {
        _ = value;
        _browserPath = "\\";
        _browserIndices.Clear();
        CloseEditors();
        ReloadEntries();
        AttachCommand.NotifyCanExecuteChanged();
        EjectCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanEject));
        NotifyEditState();
    }

    [RelayCommand(CanExecute = nameof(CanAttach))]
    private async Task AttachAsync()
    {
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            return;
        }

        if (!Shell.SupportsMemoryUnits)
        {
            Report("Memory units are not supported by the selected core.", error: true);
            return;
        }

        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose a memory-unit image",
            FileDialogService.MemoryCardTypes);
        if (path is null)
        {
            return;
        }

        UseImage(slot, path);
    }

    [RelayCommand(CanExecute = nameof(CanAttach))]
    private async Task CreateAsync()
    {
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            return;
        }

        if (!Shell.SupportsMemoryUnits)
        {
            Report("Memory units are not supported by the selected core.", error: true);
            return;
        }

        string? path = await Shell.Dialogs.PickSaveFileAsync(
            "Create a memory unit",
            "memory-unit.img");
        if (path is null)
        {
            return;
        }

        try
        {
            MemoryCardImage.Create(path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Report("The memory unit could not be created: " + exception.Message, error: true);
            return;
        }

        UseImage(slot, path);
    }

    [RelayCommand(CanExecute = nameof(CanEject))]
    private void Eject()
    {
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            return;
        }

        if (!Shell.SupportsMemoryUnits)
        {
            Report("Memory units are not supported by the selected core.", error: true);
            return;
        }

        if (Shell.IsRunning && Shell.CoreMemoryCards is { } cards)
        {
            var runner = new MemoryCardChangeRunner(cards);
            if (!runner.TryDetach(slot.Player, slot.Slot, out string problem))
            {
                Report(problem, error: true);
                UpdateSlotStates();
                return;
            }

            BeginRequest(runner);
        }
        else
        {
            SaveSlotPath(slot, string.Empty);
            UpdateSlotStates();
            ReloadEntries();
        }
    }

    [RelayCommand]
    private void Up()
    {
        if (string.Equals(_browserPath, "\\", StringComparison.Ordinal))
        {
            return;
        }

        int separator = _browserPath.LastIndexOf('\\');
        _browserPath = separator <= 0 ? "\\" : _browserPath[..separator];
        if (_browserIndices.Count > 0)
        {
            _browserIndices.RemoveAt(_browserIndices.Count - 1);
        }

        ReloadEntries();
    }

    [RelayCommand]
    private void Refresh()
    {
        UpdateSlotStates();
        ReloadEntries();
    }

    [RelayCommand(CanExecute = nameof(CanRestoreBackup))]
    private void RestoreBackup()
    {
        if (!EnsureEditable(out _))
        {
            return;
        }

        IsRestorePending = true;
        IsRenameOpen = false;
        IsDeletePending = false;
        IsNewFolderOpen = false;
        RestorePrompt = "Restore this card from the backup? Its current contents will be replaced.";
    }

    [RelayCommand]
    private void CommitRestoreBackup()
    {
        if (!IsRestorePending || !EnsureEditable(out string cardPath))
        {
            return;
        }

        try
        {
            MemoryCardWriter.Restore(cardPath);
            IsRestorePending = false;
            Report("Restored the memory card from its backup.", error: false);
            ReloadEntries();
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Report("The memory card could not be restored: " + exception.Message, error: true);
        }
    }

    [RelayCommand]
    private void CancelRestoreBackup()
    {
        IsRestorePending = false;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ImportAsync()
    {
        if (!EnsureEditable(out string cardPath))
        {
            return;
        }

        string? source = await Shell.Dialogs.PickFileAsync("Choose a file to import");
        if (source is null)
        {
            return;
        }

        try
        {
            MemoryCardWriter.Import(cardPath, _browserPath, source);
            Report("Imported " + Path.GetFileName(source) + ".", error: false);
            ReloadEntries();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Report("The save could not be imported: " + exception.Message, error: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void NewFolder()
    {
        if (!EnsureEditable(out _))
        {
            return;
        }

        IsNewFolderOpen = true;
        IsRenameOpen = false;
        IsDeletePending = false;
        IsRestorePending = false;
        NewFolderText = string.Empty;
    }

    [RelayCommand]
    private void CommitNewFolder()
    {
        if (!IsNewFolderOpen || !EnsureEditable(out string cardPath))
        {
            return;
        }

        try
        {
            MemoryCardWriter.CreateDirectory(cardPath, _browserPath, NewFolderText.Trim());
            IsNewFolderOpen = false;
            Report("Folder created.", error: false);
            ReloadEntries();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Report("The folder could not be created: " + exception.Message, error: true);
        }
    }

    [RelayCommand]
    private void CancelNewFolder()
    {
        IsNewFolderOpen = false;
    }

    private Task BeginRenameAsync(MemoryCardEntryItem entry)
    {
        if (!EnsureEditable(out _))
        {
            return Task.CompletedTask;
        }

        _renameEntry = entry;
        RenameText = entry.Name;
        RenamePrompt = $"Rename '{entry.Name}'";
        IsRenameOpen = true;
        IsDeletePending = false;
        IsNewFolderOpen = false;
        IsRestorePending = false;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void CommitRename()
    {
        if (_renameEntry is not { } entry || !EnsureEditable(out string cardPath))
        {
            return;
        }

        try
        {
            MemoryCardWriter.Rename(cardPath, _browserPath, entry.Name, RenameText.Trim());
            IsRenameOpen = false;
            _renameEntry = null;
            Report("Renamed to " + RenameText.Trim() + ".", error: false);
            ReloadEntries();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Report("The entry could not be renamed: " + exception.Message, error: true);
        }
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsRenameOpen = false;
        _renameEntry = null;
    }

    private Task BeginDeleteAsync(MemoryCardEntryItem entry)
    {
        if (!EnsureEditable(out _))
        {
            return Task.CompletedTask;
        }

        _deleteEntry = entry;
        DeletePrompt = entry.IsDirectory
            ? $"Delete '{entry.Name}' and everything inside it?"
            : $"Delete '{entry.Name}'?";
        IsDeletePending = true;
        IsRenameOpen = false;
        IsNewFolderOpen = false;
        IsRestorePending = false;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void CommitDelete()
    {
        if (_deleteEntry is not { } entry || !EnsureEditable(out string cardPath))
        {
            return;
        }

        try
        {
            MemoryCardWriter.Delete(cardPath, _browserPath, entry.Name, entry.IsDirectory);
            IsDeletePending = false;
            _deleteEntry = null;
            Report("Deleted " + entry.Name + ".", error: false);
            ReloadEntries();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Report("The entry could not be deleted: " + exception.Message, error: true);
        }
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeletePending = false;
        _deleteEntry = null;
    }

    private void CloseEditors()
    {
        IsRenameOpen = false;
        IsDeletePending = false;
        IsNewFolderOpen = false;
        IsRestorePending = false;
        _renameEntry = null;
        _deleteEntry = null;
    }

    private bool EnsureEditable(out string cardPath)
    {
        cardPath = string.Empty;
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null || IsBusy)
        {
            return false;
        }

        if (!Shell.SupportsMemoryUnits)
        {
            Report("Memory units are not supported by the selected core.", error: true);
            return false;
        }

        int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
        cardPath = index < Shell.Config.MemoryCards.Length
            ? Shell.Config.MemoryCards[index]
            : string.Empty;
        if (string.IsNullOrWhiteSpace(cardPath))
        {
            return false;
        }

        if (Shell.IsRunning && Shell.CoreMemoryCards?.IsAttached(slot.Player, slot.Slot) == true)
        {
            Report("Eject the memory card before changing its contents.", error: true);
            UpdateSlotStates();
            return false;
        }

        return true;
    }

    private void UseImage(MemoryCardSlotItem slot, string path)
    {
        if (!Shell.SupportsMemoryUnits)
        {
            Report("Memory units are not supported by the selected core.", error: true);
            return;
        }

        string? problem = ValidateImage(path);
        if (problem is not null)
        {
            Report(problem, error: true);
            return;
        }

        int thisIndex = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
        for (int i = 0; i < Shell.Config.MemoryCards.Length; i++)
        {
            if (i == thisIndex
                || string.IsNullOrWhiteSpace(Shell.Config.MemoryCards[i]))
            {
                continue;
            }

            if (!string.Equals(Shell.Config.MemoryCards[i], path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Report(
                $"That memory card is already used by Player {(i / 2) + 1} slot {(char)('A' + (i % 2))}.",
                error: true);
            return;
        }

        if (Shell.IsRunning && Shell.CoreMemoryCards is { } cards)
        {
            var runner = new MemoryCardChangeRunner(cards);
            if (!runner.TryAttach(slot.Player, slot.Slot, path, out string attachProblem))
            {
                Report(attachProblem, error: true);
                ReloadEntries();
                return;
            }

            _pendingSlot = slot;
            _pendingPath = path;
            BeginRequest(runner);
        }
        else
        {
            SaveSlotPath(slot, path);
            UpdateSlotStates();
            ReloadEntries();
        }
    }

    private void BeginRequest(MemoryCardChangeRunner runner)
    {
        _runner = runner;
        IsBusy = true;
        AttachCommand.NotifyCanExecuteChanged();
        EjectCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanEject));
        NotifyEditState();
        _timer.Start();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        MemoryCardChangeResult? result = _runner?.Poll();
        if (result is null)
        {
            return;
        }

        _timer.Stop();
        _runner = null;
        IsBusy = false;
        Report(result.Message, error: !result.Succeeded);
        if (result.Succeeded && result.Operation == MemoryCardOperation.Detach)
        {
            MemoryCardSlotItem? slot = Slots.FirstOrDefault(
                item => item.Player == result.Player && item.Slot == result.Slot);
            if (slot is not null)
            {
                SaveSlotPath(slot, string.Empty);
            }
        }
        else if (result.Succeeded && result.Operation == MemoryCardOperation.Attach &&
                 _pendingSlot is not null)
        {
            SaveSlotPath(_pendingSlot, _pendingPath);
        }

        _pendingSlot = null;
        _pendingPath = string.Empty;
        UpdateSlotStates();
        ReloadEntries();
    }

    private void UpdateSlotStates()
    {
        bool supported = Shell.SupportsMemoryUnits;
        ICoreMemoryCards? cards = supported && Shell.IsRunning ? Shell.CoreMemoryCards : null;
        foreach (MemoryCardSlotItem slot in Slots)
        {
            int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
            string path = index < Shell.Config.MemoryCards.Length
                ? Shell.Config.MemoryCards[index]
                : string.Empty;
            bool hasImage = !string.IsNullOrWhiteSpace(path);
            bool attached = supported && hasImage && cards?.IsAttached(slot.Player, slot.Slot) == true;
            slot.HasImage = hasImage;
            slot.IsAttached = attached;
            slot.DisplayPath = hasImage ? path : "Empty";
            slot.State = !supported
                ? "Not supported by this core"
                : !hasImage
                    ? "Empty"
                    : !Shell.IsRunning
                        ? "Ready at power-on"
                        : attached ? "Attached" : "Configured, not attached";
        }

        OnPropertyChanged(nameof(IsUnsupported));
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanEject));
        NotifyEditState();
        AttachCommand.NotifyCanExecuteChanged();
        EjectCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
    }

    private void NotifyEditState()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanRestoreBackup));
        ImportCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        RestoreBackupCommand.NotifyCanExecuteChanged();
    }

    private void ReloadEntries()
    {
        Entries.Clear();
        CurrentPath = _browserPath;
        CanGoUp = !string.Equals(_browserPath, "\\", StringComparison.Ordinal);
        HasEntries = false;
        HasBackup = false;

        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            BrowserStatus = "Select a slot to browse its saves.";
            return;
        }

        if (!Shell.SupportsMemoryUnits)
        {
            BrowserStatus = "Memory units are not supported by the selected core.";
            return;
        }

        int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
        string path = index < Shell.Config.MemoryCards.Length
            ? Shell.Config.MemoryCards[index]
            : string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            BrowserStatus = "This slot is empty.";
            return;
        }

        HasBackup = MemoryCardWriter.HasBackup(path);

        try
        {
            CoreMediaListing? listing = Shell.TryBrowseMedia(path, _browserIndices);
            if (listing is not null)
            {
                var rows = listing.Entries
                    .Select(static (entry, browseIndex) => (Entry: entry, Index: browseIndex))
                    .OrderByDescending(static row => row.Entry.Directory)
                    .ThenBy(static row => row.Entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach ((CoreMediaEntry entry, int browseIndex) in rows)
                {
                    string entryPath = string.Equals(_browserPath, "\\", StringComparison.Ordinal)
                        ? "\\" + entry.Name
                        : _browserPath + "\\" + entry.Name;
                    var indices = new List<int>(_browserIndices) { browseIndex };
                    Entries.Add(new MemoryCardEntryItem(
                        entry.Name,
                        entryPath,
                        entry.Directory,
                        (uint)entry.Size,
                        OpenDirectoryAsync,
                        ExportAsync,
                        BeginRenameAsync,
                        BeginDeleteAsync,
                        indices));
                }
            }
            else
            {
                using MemoryCardImage card = MemoryCardImage.Open(path);
                var rows = card.ListDirectory(_browserPath)
                    .OrderByDescending(static entry => entry.IsDirectory)
                    .ThenBy(static entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach (FatxFileSystem.Entry entry in rows)
                {
                    string entryPath = string.Equals(_browserPath, "\\", StringComparison.Ordinal)
                        ? "\\" + entry.Name
                        : _browserPath + "\\" + entry.Name;
                    Entries.Add(new MemoryCardEntryItem(
                        entry.Name,
                        entryPath,
                        entry.IsDirectory,
                        entry.Size,
                        OpenDirectoryAsync,
                        ExportAsync,
                        BeginRenameAsync,
                        BeginDeleteAsync));
                }
            }

            HasEntries = Entries.Count > 0;
            BrowserStatus = HasEntries
                ? $"{Entries.Count} item(s)"
                : "This folder is empty.";
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            BrowserStatus = "The card could not be read: " + exception.Message;
        }
    }

    private Task OpenDirectoryAsync(MemoryCardEntryItem entry)
    {
        _browserPath = entry.Path;
        _browserIndices.Clear();
        _browserIndices.AddRange(entry.Indices);
        ReloadEntries();
        return Task.CompletedTask;
    }

    private async Task ExportAsync(MemoryCardEntryItem entry)
    {
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            return;
        }

        int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
        string cardPath = index < Shell.Config.MemoryCards.Length
            ? Shell.Config.MemoryCards[index]
            : string.Empty;
        if (string.IsNullOrWhiteSpace(cardPath))
        {
            return;
        }

        string? destination = await Shell.Dialogs.PickSaveFileAsync(
            "Export save data",
            entry.Name);
        if (destination is null)
        {
            return;
        }

        try
        {
            using MemoryCardImage card = MemoryCardImage.Open(cardPath);
            File.WriteAllBytes(destination, card.ReadFile(entry.Path));
            Report("Exported " + entry.Name + ".", error: false);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Report("The save could not be exported: " + exception.Message, error: true);
        }
    }

    private void SaveSlotPath(MemoryCardSlotItem slot, string path)
    {
        EmulatorSettings next = Shell.Config.Clone();
        next.MemoryCards[EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot)] = path;
        if (!Shell.SaveSettings(next))
        {
            Report("The memory-card setting could not be saved.", error: true);
        }
    }

    private string? ValidateImage(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                return "The memory-card image is read-only.";
            }

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
            }

            if (Shell.TryBrowseMedia(path, []) is null)
            {
                using MemoryCardImage card = MemoryCardImage.Open(path);
                _ = card.ListDirectory();
            }

            return null;
        }
        catch (InvalidDataException)
        {
            return "That file is not a FATX memory unit.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "The memory-card image cannot be used: " + exception.Message;
        }
    }

    private void Report(string message, bool error)
    {
        Shell.AddLog(error ? LogLevel.Error : LogLevel.Info, message, category: LogCategory.MemoryCards);
        Shell.ShowToast(message);
    }
}
