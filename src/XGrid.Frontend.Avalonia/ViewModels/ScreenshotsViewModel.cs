using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Screenshots page: browses the PNG captures written by the shell and core.</summary>
public sealed partial class ScreenshotsViewModel(MainWindowViewModel shell) : PageViewModel(shell), IDisposable
{
    private readonly Dictionary<string, ScreenshotItem> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _hasScreenshots;

    /// <summary>Gets the captures, newest first.</summary>
    public ObservableCollection<ScreenshotItem> Screenshots { get; } = [];

    /// <summary>Gets a value indicating whether the empty state should be shown.</summary>
    public bool IsEmpty => !HasScreenshots;

    /// <summary>Public command: re-reads the screenshots folder.</summary>
    [RelayCommand]
    public void RefreshScreenshots()
    {
        string directory = ScreenshotNaming.Directory(SettingsStore.ResolveDirectory());
        IReadOnlyList<ScreenshotFile> files;
        try
        {
            files = ScreenshotLibrary.List(directory, ScreenshotLibrary.PageLimit);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Shell.AddLog(LogLevel.Warning, "Could not read the screenshots folder: " + exception.Message, category: LogCategory.Media);
            return;
        }

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new List<ScreenshotItem>(files.Count);
        foreach (ScreenshotFile file in files)
        {
            keep.Add(file.Path);
            if (_cache.TryGetValue(file.Path, out ScreenshotItem? existing)
                && existing.CapturedAt == file.CapturedAt)
            {
                next.Add(existing);
                continue;
            }

            existing?.Dispose();
            var item = new ScreenshotItem(file, Shell);
            _cache[file.Path] = item;
            next.Add(item);
        }

        foreach (KeyValuePair<string, ScreenshotItem> pair in _cache.ToList())
        {
            if (!keep.Contains(pair.Key))
            {
                pair.Value.Dispose();
                _cache.Remove(pair.Key);
            }
        }

        if (!next.SequenceEqual(Screenshots))
        {
            Screenshots.Clear();
            foreach (ScreenshotItem item in next)
            {
                Screenshots.Add(item);
            }
        }

        HasScreenshots = next.Count > 0;
    }

    /// <summary>Public command: opens the screenshots folder.</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        Shell.OpenScreenshotsFolderCommand.Execute(null);
    }

    /// <summary>Refreshes the page when navigation selects it.</summary>
    public void OnNavigatedTo()
    {
        RefreshScreenshots();
    }

    /// <summary>Releases the decoded thumbnails.</summary>
    public void Dispose()
    {
        foreach (ScreenshotItem item in _cache.Values)
        {
            item.Dispose();
        }

        _cache.Clear();
        Screenshots.Clear();
        HasScreenshots = false;
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnHasScreenshotsChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEmpty));
    }
}
