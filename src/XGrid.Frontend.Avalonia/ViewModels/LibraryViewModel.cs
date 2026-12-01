using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Library page: scans folders, matches cover art, and launches games.</summary>
public sealed partial class LibraryViewModel(MainWindowViewModel shell) : PageViewModel(shell), IDisposable
{
    /// <summary>How many cards or rows to add to the visible list at a time.</summary>
    private const int LibraryPageSize = 80;

    private readonly List<GameListItem> _all = [];
    private readonly List<GameListItem> _visible = [];
    private readonly CoverArtCache _covers = new();
    private readonly LibraryCache _cache = new();
    private readonly Dictionary<string, ScreenshotItem> _screenshotCache =
        new(StringComparer.OrdinalIgnoreCase);
    private int _loadedCount;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _iconSaveCts;
    private CancellationTokenSource? _searchCts;
    private CoverService? _coverService;
    private int _scanGeneration;
    private string _playSessionKey = string.Empty;
    private DateTime _playSessionStartedUtc;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _filterIndex;

    [ObservableProperty]
    private int _platformFilterIndex = Math.Clamp(shell.Config.LibraryPlatformFilter, 0, 2);

    [ObservableProperty]
    private int _sortIndex;

    [ObservableProperty]
    private double _iconSize = Math.Clamp(shell.Config.LibraryIconSize, 128, 384);

    [ObservableProperty]
    private bool _isGridView = shell.Config.LibraryGridView;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isResolvingCovers;

    [ObservableProperty]
    private string _statusText = shell.Config.LibraryFolders.Count == 0
        ? "No folders configured yet."
        : "Loading game list…";

    [ObservableProperty]
    private string _coverStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasScreenshots;

    [ObservableProperty]
    private GameListItem? _selectedGame;

    /// <summary>Gets the currently visible games.</summary>
    public ObservableCollection<GameListItem> Games { get; } = [];

    /// <summary>Gets the recent captures shown under the game list.</summary>
    public ObservableCollection<ScreenshotItem> Screenshots { get; } = [];

    /// <summary>Gets a value indicating whether the detailed row list is shown.</summary>
    public bool IsListView => !IsGridView;

    /// <summary>Gets a value indicating whether the thumbnail tiles are on screen.</summary>
    public bool ShowGameTiles => IsGridView && !ShowEmptyState;

    /// <summary>Gets a value indicating whether the detailed rows are on screen.</summary>
    public bool ShowGameRows => IsListView && !ShowEmptyState;

    /// <summary>Gets a value indicating whether the empty state should be shown.</summary>
    public bool ShowEmptyState => !IsScanning && Games.Count == 0;

    /// <summary>Gets a value indicating whether the library's configured folders are empty.</summary>
    public bool HasNoFolders => Shell.Config.LibraryFolders.Count == 0;

    /// <summary>Gets the empty-state headline.</summary>
    public string EmptyTitle => Localizer.Translate(
        _all.Count == 0 ? "ui.no_games_found" : "ui.no_matches");

    /// <summary>Gets the empty-state supporting text.</summary>
    public string EmptyDetail => Localizer.Translate(
        _all.Count == 0
            ? "ui.add_a_folder_for_the_library"
            : "ui.try_another_search_or_filter");

    /// <summary>Gets the total library count label.</summary>
    public string CountText => _all.Count == 1
        ? Localizer.Translate("ui.one_game")
        : Localizer.Format("ui.many_games", _all.Count);

    /// <summary>Gets the translated scan status.</summary>
    public string StatusTextLocalized => Localizer.TranslateText(StatusText);

    /// <summary>Gets the translated cover status.</summary>
    public string CoverStatusTextLocalized => Localizer.TranslateText(CoverStatusText);

    /// <summary>Refreshes computed text after a locale change.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDetail));
        OnPropertyChanged(nameof(StatusTextLocalized));
        OnPropertyChanged(nameof(CoverStatusTextLocalized));
    }

    /// <summary>Gets the tile width used by the grid.</summary>
    public double CardWidth => IconSize;

    /// <summary>Gets the cover-frame height used by the grid.</summary>
    public double CardImageHeight => Math.Round(IconSize * 1.36);

    /// <summary>Gets a value indicating whether the status strip should be shown.</summary>
    public bool ShowStatus => IsScanning || IsResolvingCovers || CoverStatusText.Length > 0;

    /// <summary>Rescans every configured folder and refreshes cover art.</summary>
    /// <param name="useCache">
    /// True on startup to show the last completed scan while the folders are
    /// re-enumerated. Manual rescans pass false so the cache never hides a
    /// change.
    /// </param>
    public async Task RefreshAsync(bool useCache = false)
    {
        string[] folders = [.. Shell.Config.LibraryFolders];
        OnPropertyChanged(nameof(HasNoFolders));

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        int generation = ++_scanGeneration;

        _coverService?.Dispose();
        _coverService = null;
        IsResolvingCovers = false;
        CoverStatusText = string.Empty;
        string coverDirectory = ResolveCoverDirectory();
        string chihiroCoverDirectory = ResolveChihiroCoverDirectory();
        CoverMatchOptions matchOptions = CreateMatchOptions();

        if (folders.Length == 0)
        {
            ClearItems();
            IsScanning = false;
            StatusText = Localizer.Translate("ui.no_folders_configured_yet");
            CoverStatusText = string.Empty;
            NotifyViewState();
            return;
        }

        IsScanning = true;
        StatusText = Localizer.Translate(
            useCache ? "ui.loading_game_list" : "ui.scanning_game_list");
        NotifyViewState();

        List<GameEntry>? cachedEntries = null;
        if (useCache)
        {
            try
            {
                (bool found, List<GameEntry> entries) = await Task.Run(
                        () =>
                        {
                            bool loaded = _cache.TryLoad(
                                folders,
                                coverDirectory,
                                chihiroCoverDirectory,
                                matchOptions,
                                out List<GameEntry> cached);
                            return (loaded, cached);
                        },
                        cts.Token)
                    .ConfigureAwait(true);
                if (cts.IsCancellationRequested || generation != _scanGeneration)
                {
                    IsScanning = false;
                    return;
                }

                if (found)
                {
                    cachedEntries = entries;
                    ReplaceItems(entries);
                    ApplyView();
                }
            }
            catch (OperationCanceledException exception)
            {
                Log.Debug(exception, "The cached library scan was cancelled");
                IsScanning = false;
                return;
            }
        }

        if (cachedEntries is null)
        {
            ClearItems();
        }

        StatusText = folders.Length == 1
            ? Localizer.Translate(cachedEntries is null
                ? "ui.scanning_one_folder"
                : "ui.refreshing_one_folder")
            : Localizer.Format(
                cachedEntries is null ? "ui.scanning_folders" : "ui.refreshing_folders",
                folders.Length);
        NotifyViewState();
        try
        {
            List<GameEntry> scanned = await Task.Run(
                    () => GameLibraryService.Scan(
                        folders,
                        coverDirectory,
                        resolveTitleIds: false,
                        matchOptions,
                        chihiroCoverDirectory),
                    cts.Token)
                .ConfigureAwait(true);
            if (cts.IsCancellationRequested || generation != _scanGeneration)
            {
                return;
            }

            bool unchanged = cachedEntries is not null && SameEntries(cachedEntries, scanned);
            if (!unchanged)
            {
                ReplaceItems(scanned);
                ApplyView();
            }

            if (scanned.Count == 0)
            {
                StatusText = Localizer.Translate("ui.no_games_found_add_folder");
            }
            else
            {
                string key = scanned.Count == 1
                    ? folders.Length == 1 ? "ui.one_game_in_one_folder" : "ui.one_game_in_folders"
                    : folders.Length == 1 ? "ui.many_games_in_one_folder" : "ui.many_games_in_folders";
                StatusText = folders.Length == 1
                    ? Localizer.Format(key, scanned.Count)
                    : Localizer.Format(key, scanned.Count, folders.Length);
            }
            Shell.AddLog(LogLevel.Info, "Library scan: " + StatusText);
            _cache.Save(folders, coverDirectory, chihiroCoverDirectory, matchOptions, scanned);
            _ = ResolveOnlineCoversAsync(scanned, generation, cts.Token);
        }
        catch (OperationCanceledException exception)
        {
            Log.Debug(exception, "The library scan was cancelled");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException
                                              or UnauthorizedAccessException or ArgumentException
                                              or NotSupportedException)
        {
            StatusText = Localizer.Format("ui.scan_failed", exception.Message);
            Shell.AddLog(LogLevel.Error, StatusText);
        }
        finally
        {
            if (generation == _scanGeneration)
            {
                IsScanning = false;
                NotifyViewState();
            }
        }
    }

    private CoverMatchOptions CreateMatchOptions()
    {
        return new CoverMatchOptions
        {
            Fuzzy = Shell.Config.Covers.FuzzyMatching,
            StripAnnotations = Shell.Config.Covers.StripAnnotations,
            Threshold = Shell.Config.Covers.FuzzyThreshold,
        };
    }

    private static bool SameEntries(List<GameEntry> left, List<GameEntry> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        for (int index = 0; index < left.Count; index++)
        {
            GameEntry a = left[index];
            GameEntry b = right[index];
            if (!string.Equals(a.Path, b.Path, pathComparison)
                || !string.Equals(a.Title, b.Title, StringComparison.Ordinal)
                || a.Format != b.Format
                || a.SizeBytesValue != b.SizeBytesValue
                || !string.Equals(a.CoverPath, b.CoverPath, pathComparison)
                || a.TitleId != b.TitleId)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Public command: rescans the library.</summary>
    [RelayCommand]
    private Task RescanAsync()
    {
        return RefreshAsync();
    }

    /// <summary>Public command: re-reads the screenshots folder.</summary>
    [RelayCommand]
    public void RefreshScreenshots()
    {
        string directory = ScreenshotNaming.Directory(SettingsStore.ResolveDirectory());
        IReadOnlyList<ScreenshotFile> files;
        try
        {
            files = ScreenshotLibrary.List(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Shell.AddLog(LogLevel.Warning, "Could not read the screenshots folder: " + exception.Message);
            return;
        }

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new List<ScreenshotItem>(files.Count);
        foreach (ScreenshotFile file in files)
        {
            keep.Add(file.Path);
            if (_screenshotCache.TryGetValue(file.Path, out ScreenshotItem? existing)
                && existing.CapturedAt == file.CapturedAt)
            {
                next.Add(existing);
                continue;
            }

            existing?.Dispose();
            var item = new ScreenshotItem(file, Shell);
            _screenshotCache[file.Path] = item;
            next.Add(item);
        }

        foreach (KeyValuePair<string, ScreenshotItem> pair in _screenshotCache.ToList())
        {
            if (!keep.Contains(pair.Key))
            {
                pair.Value.Dispose();
                _screenshotCache.Remove(pair.Key);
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

    /// <summary>Public command: adds a folder and rescans.</summary>
    [RelayCommand]
    private async Task AddFolderAsync()
    {
        string? folder = await Shell.Dialogs.PickFolderAsync("Choose a folder containing Xbox games");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        Shell.AddLibraryFolder(folder);
        await RefreshAsync();
    }

    /// <summary>Public command: opens the configured covers folder.</summary>
    [RelayCommand]
    private void OpenCoversFolder()
    {
        Shell.OpenCoversFolderCommand.Execute(null);
    }

    /// <summary>Public command: shows the library as thumbnail tiles.</summary>
    [RelayCommand]
    private void ShowGrid()
    {
        IsGridView = true;
    }

    /// <summary>Public command: shows the detailed row list.</summary>
    [RelayCommand]
    private void ShowList()
    {
        IsGridView = false;
    }

    /// <summary>Public command: launches the selected game.</summary>
    [RelayCommand]
    private void LaunchSelected()
    {
        SelectedGame?.LaunchCommand.Execute(null);
    }

    /// <summary>Public command: returns to the running game view.</summary>
    [RelayCommand]
    private void ShowGame()
    {
        Shell.NavigateTo(PageKind.Game);
    }

    /// <summary>Records a successful launch and starts a play-time session.</summary>
    /// <param name="game">Launched game.</param>
    public void RecordLaunch(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        CompletePlaySession();

        game.ResolveTitleId();
        string key = game.LibraryKey;
        string pathKey = EmulatorSettings.NormalizeTitleKey(game.Path);
        if (game.HasDistinctTitleId)
        {
            Shell.Config.LibraryTitleIds[pathKey] = game.TitleId;
        }

        MigrateState(pathKey, key);

        LibraryPlayRecord record = GetOrCreatePlayRecord(key);
        record.LaunchCount++;
        record.LastPlayedUtc = DateTime.UtcNow;
        _playSessionKey = key;
        _playSessionStartedUtc = DateTime.UtcNow;

        GameListItem? item = FindItem(game.Path);
        if (item is not null && game.HasDistinctTitleId)
        {
            item.Game.SetTitleId(game.TitleId);
        }

        item?.NotifyIdentityResolved();
        item?.SetFavorite(IsFavorite(key));
        item?.SetPlayState(record);
        Shell.SaveLibraryState();
        ApplyViewIfNeeded();
    }

    /// <summary>Adds the elapsed session time to the current title's play time.</summary>
    public void CompletePlaySession()
    {
        if (_playSessionKey.Length == 0)
        {
            return;
        }

        string key = _playSessionKey;
        _playSessionKey = string.Empty;
        if (!Shell.Config.LibraryPlayState.TryGetValue(key, out LibraryPlayRecord? record))
        {
            return;
        }

        long seconds = (long)Math.Max(0, (DateTime.UtcNow - _playSessionStartedUtc).TotalSeconds);
        record.Seconds += seconds;
        GameListItem? item = _all.FirstOrDefault(candidate =>
            string.Equals(candidate.LibraryKey, key, StringComparison.OrdinalIgnoreCase));
        item?.SetPlayState(record);
        Shell.SaveLibraryState();
        ApplyViewIfNeeded();
    }

    /// <summary>Releases the scan, cover service and decoded bitmaps.</summary>
    public void Dispose()
    {
        _scanGeneration++;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
        _iconSaveCts?.Cancel();
        _iconSaveCts?.Dispose();
        _iconSaveCts = null;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _coverService?.Dispose();
        _coverService = null;
        _covers.Dispose();
        foreach (ScreenshotItem item in _screenshotCache.Values)
        {
            item.Dispose();
        }

        _screenshotCache.Clear();
        Screenshots.Clear();
        HasScreenshots = false;
        ClearItems();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSearchTextChanged(string value)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = ApplySearchAsync(cts.Token);
    }

    private async Task ApplySearchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(150, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException exception)
        {
            Log.Debug(exception, "The pending library search was superseded");
            return;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            ApplyView();
        }
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnFilterIndexChanged(int value)
    {
        if (value is < 0 or > 3)
        {
            FilterIndex = 0;
            return;
        }

        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnPlatformFilterIndexChanged(int value)
    {
        if (value is < 0 or > 2)
        {
            PlatformFilterIndex = 0;
            return;
        }

        Shell.Config.LibraryPlatformFilter = value;
        Shell.SaveLibraryState();
        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSortIndexChanged(int value)
    {
        if (value is < 0 or > 4)
        {
            SortIndex = 0;
            return;
        }

        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIconSizeChanged(double value)
    {
        double clamped = Math.Clamp(value, 128, 384);
        if (Math.Abs(clamped - value) > 0.01)
        {
            IconSize = clamped;
            return;
        }

        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CardImageHeight));
        _iconSaveCts?.Cancel();
        _iconSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _iconSaveCts = cts;
        _ = PersistIconSizeAsync(clamped, cts.Token);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsGridViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsListView));
        NotifyViewState();
        Shell.SetLibraryView(value);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsScanningChanged(bool value)
    {
        NotifyViewState();
        OnPropertyChanged(nameof(ShowStatus));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsResolvingCoversChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowStatus));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCoverStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(ShowStatus));
        OnPropertyChanged(nameof(CoverStatusTextLocalized));
    }

    partial void OnStatusTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(StatusTextLocalized));
    }

    private async Task PersistIconSizeAsync(double value, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(300, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException exception)
        {
            Log.Debug(exception, "The pending icon-size write was superseded");
            return;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            // The delay keeps a slider drag from writing settings.json on every tick.
            Shell.Config.LibraryIconSize = value;
            Shell.SaveLibraryState();
        }
    }

    private async Task ResolveOnlineCoversAsync(
        IReadOnlyList<GameEntry> entries,
        int generation,
        CancellationToken cancellationToken)
    {
        if (!Shell.Config.Covers.UseOnline)
        {
            return;
        }

        IsResolvingCovers = true;
        CoverStatusText = Localizer.Translate("ui.refreshing_cover_catalog");
        try
        {
            _coverService = new CoverService(CreateCoverOptions());
            CoverCatalogRefreshResult refresh = await _coverService
                .RefreshCatalogAsync(force: false, cancellationToken)
                .ConfigureAwait(true);
            if (generation != _scanGeneration)
            {
                return;
            }

            if (!refresh.Success)
            {
                CoverStatusText = Localizer.Translate("ui.online_covers_unavailable");
                return;
            }

            CoverStatusText = Localizer.Format(
                "ui.cover_catalog_status",
                refresh.PackVersion,
                refresh.CoverCount);
            IReadOnlyList<CoverResolution> resolutions = await _coverService
                .ResolveAllAsync(entries, cancellationToken)
                .ConfigureAwait(true);
            if (generation != _scanGeneration)
            {
                return;
            }

            ApplyResolutions(resolutions);
            List<CoverResolution> missing = resolutions
                .Where(resolution => resolution.NeedsDownload)
                .ToList();
            if (missing.Count == 0 || !Shell.Config.Covers.AutoDownload)
            {
                CoverStatusText = Localizer.Translate("ui.covers_ready");
                return;
            }

            var progress = new Progress<CoverDownloadProgress>(value =>
            {
                if (generation == _scanGeneration)
                {
                    CoverStatusText = Localizer.Format(
                        "ui.downloading_covers",
                        value.Completed,
                        value.Total);
                }
            });
            CoverDownloadResult download = await _coverService
                .DownloadMissingAsync(missing, progress, cancellationToken)
                .ConfigureAwait(true);
            if (generation != _scanGeneration)
            {
                return;
            }

            ApplyDownloadedPaths(download.CoverPaths);
            CoverStatusText = download.Failed == 0
                ? Localizer.Format(
                    "ui.covers_downloaded_cached",
                    download.Downloaded,
                    download.Skipped)
                : Localizer.Format(
                    "ui.covers_downloaded_failed",
                    download.Downloaded,
                    download.Failed);
            if (download.Failures.Count > 0)
            {
                Shell.AddLog(
                    LogLevel.Warning,
                    "Cover download failed for " + download.Failures[0].CoverId + ": "
                    + download.Failures[0].Message);
            }
        }
        catch (OperationCanceledException exception)
        {
            Log.Debug(exception, "Online cover resolution was cancelled");
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or ArgumentException
                                              or NotSupportedException
                                              or ObjectDisposedException)
        {
            Shell.AddLog(LogLevel.Warning, "Cover resolution failed; local covers remain available: " + exception.Message);
            CoverStatusText = Localizer.Translate("ui.online_covers_unavailable");
        }
        finally
        {
            if (generation == _scanGeneration)
            {
                IsResolvingCovers = false;
            }
        }
    }

    private CoverServiceOptions CreateCoverOptions()
    {
        return new CoverServiceOptions
        {
            CatalogUri = new Uri(CoverDefaults.NormalizeCatalogUrl(Shell.Config.Covers.CatalogUrl)),
            UseOnlineCovers = Shell.Config.Covers.UseOnline,
            AutoDownloadCovers = Shell.Config.Covers.AutoDownload,
            FuzzyMatching = Shell.Config.Covers.FuzzyMatching,
            AnnotationStripping = Shell.Config.Covers.StripAnnotations,
            FuzzyThreshold = Shell.Config.Covers.FuzzyThreshold,
            CoverDirectory = ResolveCoverDirectory(),
            ChihiroCoverDirectory = ResolveChihiroCoverDirectory(),
            CacheDirectory = CoverDefaults.CacheDirectory,
        };
    }

    private string ResolveCoverDirectory()
    {
        return string.IsNullOrWhiteSpace(Shell.Config.Covers.Directory)
            ? CoverDefaults.LocalDirectory
            : Shell.Config.Covers.Directory;
    }

    private string ResolveChihiroCoverDirectory()
    {
        string directory = Shell.Config.Covers.ResolveChihiroDirectory();
        return string.IsNullOrWhiteSpace(directory)
            ? CoverDefaults.LocalDirectory
            : directory;
    }

    private void ReplaceItems(IReadOnlyList<GameEntry> entries)
    {
        _all.Clear();
        _visible.Clear();
        _loadedCount = 0;
        Games.Clear();
        var favorites = new HashSet<string>(
            Shell.Config.LibraryFavorites,
            StringComparer.OrdinalIgnoreCase);
        foreach (GameEntry entry in entries)
        {
            if (entry.TitleId == 0
                && Shell.Config.LibraryTitleIds.TryGetValue(
                    EmulatorSettings.NormalizeTitleKey(entry.Path),
                    out uint knownTitleId))
            {
                entry.SetTitleId(knownTitleId);
            }

            var item = new GameListItem(entry, LaunchGame, ToggleFavorite, _covers);
            item.SetFavorite(favorites.Contains(item.LibraryKey));
            if (Shell.Config.LibraryPlayState.TryGetValue(item.LibraryKey, out LibraryPlayRecord? record))
            {
                item.SetPlayState(record);
            }

            _all.Add(item);
        }

        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDetail));
        NotifyViewState();
    }

    private void ApplyResolutions(IReadOnlyList<CoverResolution> resolutions)
    {
        var byPath = new Dictionary<string, CoverResolution>(StringComparer.OrdinalIgnoreCase);
        foreach (CoverResolution resolution in resolutions)
        {
            byPath[resolution.EntryPath] = resolution;
        }

        foreach (GameListItem item in _all)
        {
            if (byPath.TryGetValue(item.Path, out CoverResolution? resolution))
            {
                item.ApplyCoverResolution(resolution);
            }
        }
    }

    private void ApplyDownloadedPaths(IReadOnlyDictionary<string, string> paths)
    {
        foreach (GameListItem item in _all)
        {
            if (paths.TryGetValue(item.Path, out string? path))
            {
                item.SetCoverPath(path);
            }
        }
    }

    private void LaunchGame(GameEntry game)
    {
        Shell.StartGameCommand.Execute(game);
    }

    private void ToggleFavorite(GameListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string key = item.LibraryKey;
        bool wasFavorite = IsFavorite(key);
        if (wasFavorite)
        {
            Shell.Config.LibraryFavorites.RemoveAll(candidate =>
                string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            Shell.Config.LibraryFavorites.Add(key);
        }

        item.SetFavorite(!wasFavorite);
        Shell.SaveLibraryState();
        if (FilterIndex == (int)LibraryFilter.Favorites)
        {
            ApplyView();
        }
    }

    private bool IsFavorite(string key)
    {
        return Shell.Config.LibraryFavorites.Any(candidate =>
            string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
    }

    private LibraryPlayRecord GetOrCreatePlayRecord(string key)
    {
        if (!Shell.Config.LibraryPlayState.TryGetValue(key, out LibraryPlayRecord? record))
        {
            record = new LibraryPlayRecord();
            Shell.Config.LibraryPlayState[key] = record;
        }

        return record;
    }

    private void MigrateState(string fromKey, string toKey)
    {
        if (string.IsNullOrWhiteSpace(fromKey)
            || string.Equals(fromKey, toKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Shell.Config.LibraryFavorites.RemoveAll(candidate =>
                string.Equals(candidate, fromKey, StringComparison.OrdinalIgnoreCase)) > 0
            && !IsFavorite(toKey))
        {
            Shell.Config.LibraryFavorites.Add(toKey);
        }

        if (Shell.Config.LibraryPlayState.TryGetValue(fromKey, out LibraryPlayRecord? record))
        {
            Shell.Config.LibraryPlayState.Remove(fromKey);
            if (!Shell.Config.LibraryPlayState.ContainsKey(toKey))
            {
                Shell.Config.LibraryPlayState[toKey] = record;
            }
        }
    }

    private GameListItem? FindItem(string path)
    {
        return _all.FirstOrDefault(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Adds the next page of filtered games to the visible collection. The
    /// view calls this when the user approaches the end of the list.
    /// </summary>
    /// <param name="verticalOffset">Current scroll offset.</param>
    /// <param name="viewportHeight">Visible scroll height.</param>
    /// <param name="extentHeight">Total scroll extent.</param>
    public void EnsureMoreItems(double verticalOffset, double viewportHeight, double extentHeight)
    {
        if (_loadedCount >= _visible.Count || extentHeight <= 0 || viewportHeight <= 0)
        {
            return;
        }

        // Keep one viewport of cards ready before the scrollbar reaches them.
        if (verticalOffset + viewportHeight >= extentHeight - viewportHeight)
        {
            LoadNextPage();
        }
    }

    private void LoadNextPage()
    {
        int end = Math.Min(_visible.Count, _loadedCount + LibraryPageSize);
        while (_loadedCount < end)
        {
            GameListItem item = _visible[_loadedCount++];
            item.EnsureCoverLoaded();
            Games.Add(item);
        }
    }

    private void ApplyView()
    {
        GameListItem? selected = SelectedGame;
        _visible.Clear();
        _visible.AddRange(LibraryQuery.Apply(
            _all,
            SearchText,
            (LibraryFilter)FilterIndex,
            (LibrarySort)SortIndex,
            (LibraryPlatform)PlatformFilterIndex));
        Games.Clear();
        _loadedCount = 0;
        LoadNextPage();

        if (selected is not null && !_visible.Contains(selected))
        {
            SelectedGame = null;
        }

        NotifyViewState();
    }

    private void ApplyViewIfNeeded()
    {
        if (FilterIndex is (int)LibraryFilter.Favorites
                or (int)LibraryFilter.Played
                or (int)LibraryFilter.Unplayed
            || SortIndex is (int)LibrarySort.RecentlyPlayed or (int)LibrarySort.MostPlayed)
        {
            ApplyView();
        }
    }

    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(IsListView));
        OnPropertyChanged(nameof(ShowGameTiles));
        OnPropertyChanged(nameof(ShowGameRows));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDetail));
        OnPropertyChanged(nameof(CountText));
    }

    private void ClearItems()
    {
        SelectedGame = null;
        Games.Clear();
        _visible.Clear();
        _loadedCount = 0;
        _all.Clear();
        OnPropertyChanged(nameof(CountText));
        NotifyViewState();
    }
}
