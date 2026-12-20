using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>A selectable activity-log severity filter.</summary>
/// <remarks>Creates a filter option.</remarks>
public sealed class LogFilterOption(string label, LogLevel? level)
{

    /// <summary>Gets the display label.</summary>
    public string Label { get; } = label;

    /// <summary>Gets the level to keep, or null for all levels.</summary>
    public LogLevel? Level { get; } = level;
}

/// <summary>A selectable activity-log category filter.</summary>
/// <remarks>Creates a filter option.</remarks>
public sealed class LogCategoryOption(string label, LogCategory? category)
{
    /// <summary>Gets the display label.</summary>
    public string Label { get; } = label;

    /// <summary>Gets the category to keep, or null for all categories.</summary>
    public LogCategory? Category { get; } = category;
}

/// <summary>Activity page: filtered emulator log with copy and clear actions.</summary>
public sealed partial class LogsViewModel : PageViewModel
{
    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private LogFilterOption? _selectedFilter;

    [ObservableProperty]
    private LogCategoryOption? _selectedCategory;

    [ObservableProperty]
    private string _logText = string.Empty;

    /// <summary>Creates the activity page.</summary>
    public LogsViewModel(MainWindowViewModel shell)
        : base(shell)
    {
        Filters =
        [
            new LogFilterOption("All levels", null),
            new LogFilterOption("Info", LogLevel.Info),
            new LogFilterOption("Warnings", LogLevel.Warning),
            new LogFilterOption("Errors", LogLevel.Error),
            new LogFilterOption("Debug", LogLevel.Debug),
        ];
        Categories =
        [
            new LogCategoryOption("All categories", null),
            new LogCategoryOption("Core", LogCategory.Core),
            new LogCategoryOption("Display", LogCategory.Display),
            new LogCategoryOption("Audio", LogCategory.Audio),
            new LogCategoryOption("Input", LogCategory.Input),
            new LogCategoryOption("Media", LogCategory.Media),
            new LogCategoryOption("Network", LogCategory.Network),
            new LogCategoryOption("Library", LogCategory.Library),
            new LogCategoryOption("Save states", LogCategory.SaveStates),
            new LogCategoryOption("Patches", LogCategory.Patches),
            new LogCategoryOption("Settings", LogCategory.Settings),
            new LogCategoryOption("Memory cards", LogCategory.MemoryCards),
            new LogCategoryOption("Hard drive", LogCategory.HardDrive),
            new LogCategoryOption("Memory", LogCategory.Memory),
            new LogCategoryOption("Diagnostics", LogCategory.Diagnostics),
            new LogCategoryOption("General", LogCategory.General),
        ];
        _selectedFilter = Filters[0];
        _selectedCategory = Categories[0];
        shell.LogEntries.CollectionChanged += OnEntriesChanged;
        Rebuild();
    }

    /// <summary>Gets the severity filters.</summary>
    public ObservableCollection<LogFilterOption> Filters { get; }

    /// <summary>Gets the category filters.</summary>
    public ObservableCollection<LogCategoryOption> Categories { get; }

    /// <summary>Gets the filtered entries.</summary>
    public ObservableCollection<LogEntry> Entries { get; } = [];

    /// <summary>Gets a value indicating whether the log is empty.</summary>
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>Appends a newly produced entry when it matches the current filter.</summary>
    public void NotifyEntryAdded(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Matches(entry))
        {
            Entries.Add(entry);
            while (Entries.Count > 2000)
            {
                Entries.RemoveAt(0);
            }

            LogText = LogTextFormatter.Format(Entries);
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>Public command: copies the visible log to the clipboard.</summary>
    [RelayCommand]
    private async Task CopyLogAsync()
    {
        await Shell.Dialogs.CopyTextAsync(LogText);
        Shell.ShowToast("Activity log copied");
    }

    /// <summary>Public command: opens the rolling log folder.</summary>
    [RelayCommand]
    private async Task OpenLogFolderAsync()
    {
        string directory;
        try
        {
            directory = AppDiagnostics.LogDirectory;
        }
        catch (InvalidOperationException)
        {
            directory = DiagnosticsOptions.DefaultLogDirectory;
        }

        try
        {
            _ = Directory.CreateDirectory(directory);
            await Shell.Dialogs.OpenFolderAsync(directory);
            Shell.AddLog(LogLevel.Info, "Opened the log folder: " + directory,
                category: LogCategory.Diagnostics);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Shell.AddLog(LogLevel.Error,
                "Could not open the log folder: " + exception.Message,
                category: LogCategory.Diagnostics);
        }
    }

    /// <summary>Public command: writes a diagnostics bundle the user can share.</summary>
    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        string suggestedName = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"xgrid-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        string? path = await Shell.Dialogs.PickSaveFileAsync(
            "Export diagnostics",
            suggestedName,
            FileDialogService.DiagnosticsTextTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, Shell.BuildDiagnosticsExport());
            Shell.AddLog(LogLevel.Info, "Diagnostics exported to " + path,
                category: LogCategory.Diagnostics);
            Shell.ShowToast("Diagnostics exported");
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Shell.AddLog(LogLevel.Error,
                "Could not export diagnostics: " + exception.Message,
                category: LogCategory.Diagnostics);
        }
    }

    /// <summary>Public command: clears the activity log.</summary>
    [RelayCommand]
    private void Clear()
    {
        Shell.LogEntries.Clear();
        Entries.Clear();
        LogText = string.Empty;
        OnPropertyChanged(nameof(IsEmpty));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedFilterChanged(LogFilterOption? value)
    {
        Rebuild();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedCategoryChanged(LogCategoryOption? value)
    {
        Rebuild();
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            Entries.Clear();
            LogText = string.Empty;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    private void Rebuild()
    {
        Entries.Clear();
        var matching = new List<LogEntry>();
        foreach (LogEntry entry in Shell.LogEntries)
        {
            if (Matches(entry))
            {
                matching.Add(entry);
            }
        }

        int start = Math.Max(0, matching.Count - 2000);
        for (int index = start; index < matching.Count; index++)
        {
            Entries.Add(matching[index]);
        }

        LogText = LogTextFormatter.Format(Entries);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool Matches(LogEntry entry)
    {
        return ActivityFilter.Matches(
            entry,
            SelectedFilter?.Level,
            SelectedCategory?.Category);
    }
}
