using System;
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
    public MemoryCardEntryItem(
        string name,
        string path,
        bool isDirectory,
        uint size,
        Func<MemoryCardEntryItem, Task> open,
        Func<MemoryCardEntryItem, Task> export)
    {
        Name = name;
        Path = path;
        IsDirectory = isDirectory;
        SizeLabel = isDirectory ? string.Empty : FormatSize(size);
        OpenCommand = new AsyncRelayCommand(() => open(this), () => IsDirectory);
        ExportCommand = new AsyncRelayCommand(() => export(this), () => !IsDirectory);
    }

    /// <summary>Gets the entry name.</summary>
    public string Name { get; }

    /// <summary>Gets the FATX path.</summary>
    public string Path { get; }

    /// <summary>Gets a value indicating whether this is a directory.</summary>
    public bool IsDirectory { get; }

    /// <summary>Gets the formatted size, or an empty string for a directory.</summary>
    public string SizeLabel { get; }

    /// <summary>Gets the command that opens a directory.</summary>
    public IAsyncRelayCommand OpenCommand { get; }

    /// <summary>Gets the command that exports a file.</summary>
    public IAsyncRelayCommand ExportCommand { get; }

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

    /// <summary>Gets a value indicating whether a card can be attached right now.</summary>
    public bool CanAttach => SelectedSlot is not null && !IsBusy;

    /// <summary>Gets a value indicating whether the selected slot holds an image.</summary>
    public bool CanEject => SelectedSlot?.HasImage == true && !IsBusy;

    /// <summary>
    /// Gets a value indicating whether a file can be imported. The card must
    /// not be attached to a running core while its image is rewritten.
    /// </summary>
    public bool CanImport => SelectedSlot is { HasImage: true, IsAttached: false } && !IsBusy;

    /// <summary>Refreshes the slot states from the saved configuration and the core.</summary>
    public void OnNavigatedTo()
    {
        UpdateSlotStates();
        ReloadEntries();
    }

    partial void OnSelectedSlotChanged(MemoryCardSlotItem? value)
    {
        _browserPath = "\\";
        ReloadEntries();
        AttachCommand.NotifyCanExecuteChanged();
        EjectCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanEject));
        OnPropertyChanged(nameof(CanImport));
    }

    [RelayCommand(CanExecute = nameof(CanAttach))]
    private async Task AttachAsync()
    {
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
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
        ReloadEntries();
    }

    [RelayCommand]
    private void Refresh()
    {
        UpdateSlotStates();
        ReloadEntries();
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            return;
        }

        if (Shell.IsRunning && Shell.CoreMemoryCards?.IsAttached(slot.Player, slot.Slot) == true)
        {
            Report("Eject the memory card before importing.", error: true);
            UpdateSlotStates();
            return;
        }

        int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
        string cardPath = index < Shell.Config.MemoryCards.Length
            ? Shell.Config.MemoryCards[index] ?? string.Empty
            : string.Empty;
        if (string.IsNullOrWhiteSpace(cardPath))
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

    private void UseImage(MemoryCardSlotItem slot, string path)
    {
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
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanEject));
        OnPropertyChanged(nameof(CanImport));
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
        ICoreMemoryCards? cards = Shell.IsRunning ? Shell.CoreMemoryCards : null;
        foreach (MemoryCardSlotItem slot in Slots)
        {
            int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
            string path = index < Shell.Config.MemoryCards.Length
                ? Shell.Config.MemoryCards[index] ?? string.Empty
                : string.Empty;
            bool hasImage = !string.IsNullOrWhiteSpace(path);
            bool attached = hasImage && cards?.IsAttached(slot.Player, slot.Slot) == true;
            slot.HasImage = hasImage;
            slot.IsAttached = attached;
            slot.DisplayPath = hasImage ? path : "Empty";
            slot.State = !hasImage
                ? "Empty"
                : !Shell.IsRunning
                    ? "Ready at power-on"
                    : attached ? "Attached" : "Configured, not attached";
        }

        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanEject));
        OnPropertyChanged(nameof(CanImport));
        AttachCommand.NotifyCanExecuteChanged();
        EjectCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
    }

    private void ReloadEntries()
    {
        Entries.Clear();
        CurrentPath = _browserPath;
        CanGoUp = !string.Equals(_browserPath, "\\", StringComparison.Ordinal);
        HasEntries = false;

        MemoryCardSlotItem? slot = SelectedSlot;
        if (slot is null)
        {
            BrowserStatus = "Select a slot to browse its saves.";
            return;
        }

        int index = EmulatorSettings.MemoryCardIndex(slot.Player, slot.Slot);
        string path = index < Shell.Config.MemoryCards.Length
            ? Shell.Config.MemoryCards[index] ?? string.Empty
            : string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            BrowserStatus = "This slot is empty.";
            return;
        }

        try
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
                    ExportAsync));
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
            ? Shell.Config.MemoryCards[index] ?? string.Empty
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

    private static string? ValidateImage(string path)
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

            using MemoryCardImage card = MemoryCardImage.Open(path);
            _ = card.ListDirectory("\\");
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
        Shell.AddLog(error ? LogLevel.Error : LogLevel.Info, message);
        Shell.ShowToast(message);
    }
}
