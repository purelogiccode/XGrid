using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Views;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Library page: scans folders, matches cover art, curates the list and launches games.</summary>
public sealed partial class LibraryViewModel(MainWindowViewModel shell) : PageViewModel(shell), IDisposable
{
    /// <summary>How many cards or rows to add to the visible list at a time.</summary>
    private const int LibraryPageSize = 80;

    /// <summary>Sentinel id for the uncategorized collection filter.</summary>
    private const string UncategorizedId = "__uncategorized";

    private readonly List<GameListItem> _all = [];
    private readonly List<GameListItem> _visible = [];
    private readonly CoverArtCache _covers = new();
    private readonly LibraryCache _cache = new();
    private readonly LibraryStateStore _libraryState = new();
    private readonly List<GameListItem> _selected = [];
    private int _loadedCount;
    private bool _loadingView;
    private bool _stateProblemLogged;
    private bool _hostedCatalogRefreshTried;
    private bool _libraryStateDirty;
    private bool _syncingCouchLayout;
    private RenderTestCatalog _renderTests = RenderTestCatalog.Empty;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _iconSaveCts;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _coverCts;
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
    private int _collectionFilterIndex;

    [ObservableProperty]
    private int _formatFilterIndex;

    [ObservableProperty]
    private int _regionFilterIndex;

    [ObservableProperty]
    private bool _showHidden;

    [ObservableProperty]
    private GameSet? _batchCollection;

    [ObservableProperty]
    private double _iconSize = Math.Clamp(shell.Config.LibraryIconSize, 128, 384);

    [ObservableProperty]
    private bool _isGridView = shell.Config.LibraryGridView;

    [ObservableProperty]
    private bool _isCouchLayout = shell.Config.CouchLayout;

    [ObservableProperty]
    private bool _isActionMenuOpen;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private string _scanProgressText = string.Empty;

    [ObservableProperty]
    private bool _isResolvingCovers;

    [ObservableProperty]
    private string _statusText = shell.Config.LibraryFolders.Count == 0
        ? "No folders configured yet."
        : "Loading game list…";

    [ObservableProperty]
    private string _coverStatusText = string.Empty;

    [ObservableProperty]
    private GameListItem? _selectedGame;

    /// <summary>Gets the currently visible games.</summary>
    public ObservableCollection<GameListItem> Games { get; } = [];

    /// <summary>Gets the games selected for batch actions.</summary>
    public ObservableCollection<GameListItem> SelectedGames { get; } = [];

    /// <summary>Gets the collection filter choices: all, uncategorized and user collections.</summary>
    public ObservableCollection<LibraryCollectionChoice> CollectionChoices { get; } = [];

    /// <summary>Gets the user collections in display order.</summary>
    public ObservableCollection<GameSet> Collections { get; } = [];

    /// <summary>Gets a value indicating whether at least one user collection exists.</summary>
    public bool HasCollections => Collections.Count > 0;

    /// <summary>Gets a value indicating whether a library play-time session is being timed.</summary>
    internal bool HasActivePlaySession => _playSessionKey.Length > 0;

    /// <summary>Gets a value indicating whether a single game is selected.</summary>
    public bool HasSelectedGame => SelectedGame is not null;

    /// <summary>Gets a value indicating whether more than one game is selected.</summary>
    public bool HasMultiSelection => SelectedGames.Count > 1;

    /// <summary>Gets a value indicating whether the current filter is a user collection.</summary>
    public bool HasCurrentCollection => CurrentCollection is not null;

    /// <summary>Gets the collection selected in the filter, or null for all/uncategorized.</summary>
    public GameSet? CurrentCollection =>
        CollectionFilterIndex >= 2 && CollectionFilterIndex < CollectionChoices.Count
            ? _libraryState.State.FindCollection(CollectionChoices[CollectionFilterIndex].Id)
            : null;

    /// <summary>Gets the batch selection label.</summary>
    public string SelectionText => SelectedGames.Count switch
    {
        0 => string.Empty,
        1 => "1 selected",
        _ => SelectedGames.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " selected",
    };

    /// <summary>Gets a value indicating whether the batch action bar should be visible.</summary>
    public bool ShowBatchActions => SelectedGames.Count > 1;

    /// <summary>Gets or sets a value indicating whether card hover previews are enabled.</summary>
    public bool HoverPreviews
    {
        get => Shell.Config.LibraryHoverPreviews;
        set
        {
            if (Shell.Config.LibraryHoverPreviews == value)
            {
                return;
            }

            Shell.Config.LibraryHoverPreviews = value;
            foreach (GameListItem item in _all)
            {
                item.SetHoverPreviews(value);
            }

            Shell.Settings.LibraryHoverPreviews = value;
            Shell.SaveLibraryState();
            OnPropertyChanged();
        }
    }

    /// <summary>Gets a value indicating whether the detailed row list is shown.</summary>
    public bool IsListView => !IsGridView;

    /// <summary>Gets a value indicating whether the short action menu is shown.</summary>
    public bool ShowActionMenu => IsCouchLayout || IsActionMenuOpen;

    /// <summary>Gets the selected game title or the action menu placeholder.</summary>
    public string ActionMenuTitle => SelectedGame?.Title ?? Localizer.Translate("ui.select_a_game");

    /// <summary>Gets a value indicating whether the thumbnail tiles are on screen.</summary>
    public bool ShowGameTiles => (IsGridView || IsCouchLayout) && !ShowEmptyState;

    /// <summary>Gets a value indicating whether the detailed rows are on screen.</summary>
    public bool ShowGameRows => IsListView && !IsCouchLayout && !ShowEmptyState;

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

    /// <summary>Gets the translated scan progress text.</summary>
    public string ScanProgressTextLocalized => Localizer.TranslateText(ScanProgressText);

    /// <summary>Gets the translated cover status.</summary>
    public string CoverStatusTextLocalized => Localizer.TranslateText(CoverStatusText);

    /// <summary>Refreshes computed text after a locale change.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDetail));
        OnPropertyChanged(nameof(StatusTextLocalized));
        OnPropertyChanged(nameof(ScanProgressTextLocalized));
        OnPropertyChanged(nameof(CoverStatusTextLocalized));
        OnPropertyChanged(nameof(ActionMenuTitle));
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
        _coverCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        CancellationToken cancellationToken = cts.Token;
        int generation = ++_scanGeneration;
        ScanProgressText = string.Empty;

        try
        {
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
                ScanProgressText = string.Empty;
                StatusText = Localizer.Translate("ui.no_folders_configured_yet");
                CoverStatusText = string.Empty;
                NotifyViewState();
                return;
            }

            LogStateProblem();
            LoadSavedView();
            await EnsureRenderCatalogAsync(cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested || generation != _scanGeneration)
            {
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
                            cancellationToken)
                        .ConfigureAwait(true);
                    if (cancellationToken.IsCancellationRequested || generation != _scanGeneration)
                    {
                        IsScanning = false;
                        ScanProgressText = string.Empty;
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
                    ScanProgressText = string.Empty;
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
            var scanProgress = new Progress<LibraryScanUpdate>(update =>
                OnScanProgress(update, generation, showEntries: cachedEntries is null, cancellationToken));
            try
            {
                List<GameEntry> scanned = await Task.Run(
                        () => GameLibraryService.Scan(
                            folders,
                            coverDirectory,
                            resolveTitleIds: false,
                            coverOptions: matchOptions,
                            chihiroCoversDirectory: chihiroCoverDirectory,
                            progress: scanProgress,
                            cancellationToken: cancellationToken),
                        cancellationToken)
                    .ConfigureAwait(true);
                if (cancellationToken.IsCancellationRequested || generation != _scanGeneration)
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
                Shell.AddLog(LogLevel.Info, "Library scan: " + StatusText, category: LogCategory.Library);
                _cache.Save(folders, coverDirectory, chihiroCoverDirectory, matchOptions, scanned);
                _ = ResolveOnlineCoversAsync(scanned, generation);
            }
            catch (OperationCanceledException exception)
            {
                Log.Debug(exception, "The library scan was cancelled");
                if (generation == _scanGeneration)
                {
                    StatusText = Localizer.Format("ui.scan_cancelled", _all.Count);
                    Shell.AddLog(
                        LogLevel.Info,
                        "Library scan cancelled; showing " + _all.Count + " games found so far.",
                        category: LogCategory.Library);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException
                                                  or UnauthorizedAccessException or ArgumentException
                                                  or NotSupportedException)
            {
                StatusText = Localizer.Format("ui.scan_failed", exception.Message);
                Shell.AddLog(LogLevel.Error, StatusText, category: LogCategory.Library);
            }
            finally
            {
                if (generation == _scanGeneration)
                {
                    IsScanning = false;
                    ScanProgressText = string.Empty;
                    NotifyViewState();
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts))
            {
                _scanCts = null;
            }

            cts.Dispose();
        }
    }

    private void OnScanProgress(
        LibraryScanUpdate update,
        int generation,
        bool showEntries,
        CancellationToken cancellationToken)
    {
        if (generation != _scanGeneration
            || !IsScanning
            || update.Completed
            || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        string progress = Localizer.Format(
            "ui.scan_progress",
            update.FilesScanned,
            update.Games.Count,
            update.FoldersCompleted,
            update.FolderCount);
        if (!string.Equals(ScanProgressText, progress, StringComparison.Ordinal))
        {
            ScanProgressText = progress;
        }

        if (!showEntries || update.Games.Count == 0)
        {
            return;
        }

        ReplaceItems(update.Games, persistState: false);
        ApplyView();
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
                || !string.Equals(a.CoverPath, b.CoverPath, pathComparison))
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

    /// <summary>Public command: stops the running library scan and keeps matches found so far.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelScan))]
    private void CancelScan()
    {
        _scanCts?.Cancel();
    }

    private bool CanCancelScan()
    {
        return IsScanning;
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

    /// <summary>Public command: shows the full information panel for the selected game.</summary>
    [RelayCommand]
    private async Task ShowGameInfoAsync()
    {
        GameListItem? item = SelectedGame;
        Window? owner = Shell.Dialogs.Window;
        if (item is null || owner is null)
        {
            return;
        }

        item.EnsureHoverPreviewLoaded();
        ResolveLibraryIdentity(item);
        var window = new GameInfoWindow(item, Shell);
        await window.ShowDialog(owner).ConfigureAwait(true);
    }

    /// <summary>Public command: returns to the running game or focuses its window.</summary>
    [RelayCommand]
    private void ShowGame()
    {
        Shell.ShowRunningGameCommand.Execute(null);
    }

    /// <summary>Records a successful launch and starts a play-time session.</summary>
    /// <param name="game">Launched game.</param>
    public void RecordLaunch(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        CompletePlaySession();

        GameListItem? item = FindItem(game.Path);
        if (item is not null)
        {
            ResolveLibraryIdentity(item);
        }
        else
        {
            ResolveLibraryIdentity(game);
        }

        string key = game.LibraryKey;
        LibraryPlayRecord record = GetOrCreatePlayRecord(key);
        record.LaunchCount++;
        record.LastPlayedUtc = DateTime.UtcNow;
        _playSessionKey = key;
        _playSessionStartedUtc = DateTime.UtcNow;

        if (item is not null && game.HasDistinctTitleId)
        {
            item.Game.SetTitleId(game.TitleId);
        }

        LibraryGameState curation = _libraryState.State.EnsureGame(key, DateTime.UtcNow);
        if (item is not null)
        {
            item.ApplyLibraryState(curation);
            ApplyCollectionsToItem(item);
        }

        SaveLibraryStateFile();
        item?.NotifyIdentityResolved();
        item?.SetFavorite(IsFavorite(key));
        item?.SetPlayState(record);
        Shell.SaveLibraryState();
        ApplyView();
    }

    /// <summary>
    /// Resolves a library item's title id and moves every path-keyed record to
    /// the title key. The title-id map is updated so a rescan keeps the key.
    /// </summary>
    /// <param name="item">Library item whose identity should be resolved.</param>
    public void ResolveLibraryIdentity(GameListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        GameListItem? current = FindItem(item.Path);
        ResolveLibraryIdentity(item.Game);
        if (current is not null)
        {
            LibraryGameState curation = EnsureState(current);
            current.ApplyLibraryState(curation);
            ApplyCollectionsToItem(current);
            current.NotifyIdentityResolved();
            current.SetFavorite(IsFavorite(current.LibraryKey));
        }
    }

    /// <summary>
    /// Resolves a game entry's title id and migrates path-keyed curation,
    /// favorites and play records without requiring a visible library item.
    /// </summary>
    /// <param name="game">Game entry to resolve.</param>
    public void ResolveLibraryIdentity(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        string previousKey = game.LibraryKey;
        game.ResolveTitleId(Shell.TryProbeGameIdentity);
        string key = game.LibraryKey;
        string pathKey = EmulatorSettings.NormalizeTitleKey(game.Path);
        if (game.HasDistinctTitleId)
        {
            Shell.Config.LibraryTitleIds[pathKey] = game.TitleId;
        }

        MigrateState(pathKey, key);
        if (!string.Equals(previousKey, pathKey, StringComparison.OrdinalIgnoreCase))
        {
            _libraryState.State.MigrateGameKey(previousKey, key);
        }

        _libraryState.State.MigrateGameKey(pathKey, key);
        SaveLibraryStateFile();
        Shell.SaveLibraryState();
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
        foreach (GameListItem candidate in _all)
        {
            if (string.Equals(candidate.LibraryKey, key, StringComparison.OrdinalIgnoreCase))
            {
                candidate.SetPlayState(record);
            }
        }
        Shell.SaveLibraryState();
        ApplyViewIfNeeded();
    }

    /// <summary>Releases the scan, cover service and decoded bitmaps.</summary>
    public void Dispose()
    {
        _scanGeneration++;
        // Each operation owns and disposes its source in its own continuation.
        // Disposing here would make an in-flight scan or cover refresh observe
        // a disposed token and report a spurious failure.
        _scanCts?.Cancel();
        _scanCts = null;
        _coverCts?.Cancel();
        _coverCts = null;
        _iconSaveCts?.Cancel();
        _iconSaveCts = null;
        _searchCts?.Cancel();
        _searchCts = null;
        _coverService?.Dispose();
        _coverService = null;
        _covers.Dispose();
        ClearItems();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSearchTextChanged(string value)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = ApplySearchAsync(cts);
    }

    private async Task ApplySearchAsync(CancellationTokenSource cts)
    {
        try
        {
            CancellationToken cancellationToken = cts.Token;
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
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                _searchCts = null;
            }

            cts.Dispose();
        }
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnFilterIndexChanged(int value)
    {
        if (_loadingView)
        {
            return;
        }

        if (value is < 0 or > 6)
        {
            FilterIndex = 0;
            return;
        }

        PersistViewState();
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
        if (_loadingView)
        {
            return;
        }

        if (value is < 0 or > 8)
        {
            SortIndex = 0;
            return;
        }

        PersistViewState();
        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCollectionFilterIndexChanged(int value)
    {
        if (_loadingView)
        {
            return;
        }

        if (value < 0 || value >= CollectionChoices.Count)
        {
            CollectionFilterIndex = 0;
            return;
        }

        PersistViewState();
        OnPropertyChanged(nameof(HasCurrentCollection));
        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnFormatFilterIndexChanged(int value)
    {
        if (_loadingView)
        {
            return;
        }

        if (value is < 0 or > 7)
        {
            FormatFilterIndex = 0;
            return;
        }

        PersistViewState();
        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnRegionFilterIndexChanged(int value)
    {
        if (_loadingView)
        {
            return;
        }

        if (value is < 0 or > 4)
        {
            RegionFilterIndex = 0;
            return;
        }

        PersistViewState();
        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnShowHiddenChanged(bool value)
    {
        if (_loadingView)
        {
            return;
        }

        PersistViewState();
        ApplyView();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedGameChanged(GameListItem? value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasSelectedGame));
        OnPropertyChanged(nameof(ActionMenuTitle));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsCouchLayoutChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowActionMenu));
        NotifyViewState();
        if (!_syncingCouchLayout)
        {
            Shell.SetCouchLayout(value);
        }
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsActionMenuOpenChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ShowActionMenu));
    }

    /// <summary>Applies a persisted couch-layout value without writing it back.</summary>
    /// <param name="value">Couch layout flag.</param>
    public void ApplyCouchLayout(bool value)
    {
        if (IsCouchLayout == value)
        {
            return;
        }

        _syncingCouchLayout = true;
        try
        {
            IsCouchLayout = value;
        }
        finally
        {
            _syncingCouchLayout = false;
        }
    }

    /// <summary>Public command: toggles the big-picture couch layout.</summary>
    [RelayCommand]
    private void ToggleCouchLayout()
    {
        IsCouchLayout = !IsCouchLayout;
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnBatchCollectionChanged(GameSet? value)
    {
        _ = value;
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
        var cts = new CancellationTokenSource();
        _iconSaveCts = cts;
        _ = PersistIconSizeAsync(clamped, cts);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsGridViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsListView));
        NotifyViewState();
        Shell.SetLibraryView(value);
        SelectedGame = null;
        SetSelection([]);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsScanningChanged(bool value)
    {
        NotifyViewState();
        OnPropertyChanged(nameof(ShowStatus));
        CancelScanCommand.NotifyCanExecuteChanged();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnScanProgressTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(ScanProgressTextLocalized));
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

    private async Task PersistIconSizeAsync(double value, CancellationTokenSource cts)
    {
        try
        {
            CancellationToken cancellationToken = cts.Token;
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
        finally
        {
            if (ReferenceEquals(_iconSaveCts, cts))
            {
                _iconSaveCts = null;
            }

            cts.Dispose();
        }
    }

    private async Task ResolveOnlineCoversAsync(
        IReadOnlyList<GameEntry> entries,
        int generation)
    {
        if (!Shell.Config.Covers.UseOnline)
        {
            return;
        }

        _coverCts?.Cancel();
        var cts = new CancellationTokenSource();
        _coverCts = cts;
        CancellationToken cancellationToken = cts.Token;
        CoverService? coverService = null;
        IsResolvingCovers = true;
        CoverStatusText = Localizer.Translate("ui.refreshing_cover_catalog");
        try
        {
            coverService = new CoverService(CreateCoverOptions());
            _coverService = coverService;
            CoverCatalogRefreshResult refresh = await coverService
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
            IReadOnlyList<CoverResolution> resolutions = await coverService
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
            CoverDownloadResult download = await coverService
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
            Shell.AddLog(
                LogLevel.Warning,
                "Cover resolution failed; local covers remain available: " + exception.Message,
                reportBug: false,
                category: LogCategory.Library);
            CoverStatusText = Localizer.Translate("ui.online_covers_unavailable");
        }
        finally
        {
            if (generation == _scanGeneration)
            {
                IsResolvingCovers = false;
            }

            if (ReferenceEquals(_coverCts, cts))
            {
                _coverCts = null;
            }

            if (coverService is not null)
            {
                if (ReferenceEquals(_coverService, coverService))
                {
                    _coverService = null;
                }

                coverService.Dispose();
            }

            cts.Dispose();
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

    private void ReplaceItems(IReadOnlyList<GameEntry> entries, bool persistState = true)
    {
        StringComparer pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var existing = new Dictionary<string, GameListItem>(pathComparer);
        foreach (GameListItem item in _all)
        {
            existing[item.Path] = item;
        }

        _all.Clear();
        _visible.Clear();
        _loadedCount = 0;
        Games.Clear();
        var favorites = new HashSet<string>(
            Shell.Config.LibraryFavorites,
            StringComparer.OrdinalIgnoreCase);
        int previousStateCount = _libraryState.State.Games.Count;
        foreach (GameEntry entry in entries)
        {
            if (existing.TryGetValue(entry.Path, out GameListItem? reused)
                && ReferenceEquals(reused.Game, entry))
            {
                _all.Add(reused);
                continue;
            }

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

            LibraryGameState curation = _libraryState.State.EnsureGame(item.LibraryKey, DateTime.UtcNow);
            item.ApplyLibraryState(curation);
            ApplyCollectionsToItem(item);
            item.SetRenderTest(
                _renderTests.Find(entry.TitleId, entry.Path, item.BaseTitle),
                Shell.Config.LibraryHoverPreviews);
            _all.Add(item);
        }

        if (_libraryState.State.Games.Count != previousStateCount)
        {
            _libraryStateDirty = true;
        }

        if (persistState && _libraryStateDirty)
        {
            SaveLibraryStateFile();
            _libraryStateDirty = false;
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
        foreach (GameListItem candidate in _all)
        {
            if (string.Equals(candidate.LibraryKey, key, StringComparison.OrdinalIgnoreCase))
            {
                candidate.SetFavorite(!wasFavorite);
            }
        }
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

        if (string.Equals(_playSessionKey, fromKey, StringComparison.OrdinalIgnoreCase))
        {
            // Keep the live session attached after its key moves, so stopping
            // the game still credits the elapsed time.
            _playSessionKey = toKey;
        }

        if (Shell.Config.LibraryFavorites.RemoveAll(candidate =>
                string.Equals(candidate, fromKey, StringComparison.OrdinalIgnoreCase)) > 0
            && !IsFavorite(toKey))
        {
            Shell.Config.LibraryFavorites.Add(toKey);
        }

        if (Shell.Config.LibraryPlayState.TryGetValue(fromKey, out LibraryPlayRecord? record))
        {
            if (Shell.Config.LibraryPlayState.TryGetValue(toKey, out LibraryPlayRecord? target))
            {
                target.Seconds += record.Seconds;
                target.LaunchCount += record.LaunchCount;
                if (record.LastPlayedUtc is { } played
                    && (target.LastPlayedUtc is null || played > target.LastPlayedUtc))
                {
                    target.LastPlayedUtc = played;
                }

                Shell.Config.LibraryPlayState.Remove(fromKey);
            }
            else
            {
                Shell.Config.LibraryPlayState.Remove(fromKey);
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
        _selected.Clear();
        SelectedGames.Clear();
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(ShowBatchActions));
        _visible.Clear();
        var options = new LibraryQueryOptions
        {
            ShowHidden = ShowHidden,
            CollectionId = CurrentCollection?.Id,
            UncategorizedOnly = CollectionFilterIndex == 1,
            Format = FormatFilterIndex switch
            {
                1 => GameFormat.Iso,
                2 => GameFormat.Chd,
                3 => GameFormat.Cci,
                4 => GameFormat.Zar,
                5 => GameFormat.Bin,
                6 => GameFormat.M3u,
                7 => GameFormat.Xbe,
                8 => GameFormat.Folder,
                _ => null,
            },
            Region = RegionFilterIndex switch
            {
                1 => "USA",
                2 => "Europe",
                3 => "Japan",
                4 => "Other",
                _ => string.Empty,
            },
        };
        _visible.AddRange(LibraryQuery.Apply(
            _all,
            SearchText,
            (LibraryFilter)FilterIndex,
            (LibrarySort)SortIndex,
            (LibraryPlatform)PlatformFilterIndex,
            options));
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
        // Play time, collections and sort keys can all change the visible order
        // or membership, so every caller needs a fresh query.
        ApplyView();
    }

    /// <summary>Replaces the batch selection from the list control.</summary>
    /// <param name="items">Items currently selected in the grid or list.</param>
    public void SetSelection(IEnumerable<GameListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _selected.Clear();
        SelectedGames.Clear();
        foreach (GameListItem item in items)
        {
            _selected.Add(item);
            SelectedGames.Add(item);
        }

        if (SelectedGame is null && _selected.Count > 0)
        {
            SelectedGame = _selected[0];
        }

        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(ShowBatchActions));
    }

    /// <summary>Selects the card that opened a context menu.</summary>
    /// <param name="item">Clicked card.</param>
    public void SelectForContext(GameListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_selected.Contains(item))
        {
            _selected.Clear();
            SelectedGames.Clear();
            _selected.Add(item);
            SelectedGames.Add(item);
        }

        SelectedGame = item;
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(ShowBatchActions));
    }

    /// <summary>Saves the running game to a quick slot.</summary>
    /// <param name="slot">Slot number, 1 to 4.</param>
    public void SaveGameStateToSlot(int slot)
    {
        Shell.SaveStateToSlot(slot);
    }

    /// <summary>Loads a quick slot into the running game.</summary>
    /// <param name="slot">Slot number, 1 to 4.</param>
    public void LoadGameStateFromSlot(int slot)
    {
        Shell.LoadStateFromSlot(slot);
    }

    /// <summary>Deletes a quick slot.</summary>
    /// <param name="slot">Slot number, 1 to 4.</param>
    public void DeleteGameStateInSlot(int slot)
    {
        Shell.DeleteStateInSlot(slot);
    }

    /// <summary>Opens the patch manager for the selected title.</summary>
    public void ManagePatchesForSelected()
    {
        GameListItem? item = SelectedGame;
        if (item is not null)
        {
            ResolveLibraryIdentity(item);
        }

        Shell.ShowPatches(item?.Game);
    }

    /// <summary>Opens the memory and cheat workbench for the selected title.</summary>
    public void ManageMemoryForSelected()
    {
        GameListItem? item = SelectedGame;
        if (item is not null)
        {
            ResolveLibraryIdentity(item);
        }

        Shell.ShowMemoryWorkbench(item?.Game);
    }

    /// <summary>Finds the library title a managed save state belongs to.</summary>
    /// <param name="entry">State metadata.</param>
    /// <returns>The matching title, or null when it is not in the library.</returns>
    public GameEntry? FindGameForSaveState(SaveStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!string.IsNullOrWhiteSpace(entry.DiscPath))
        {
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            foreach (GameListItem item in _all)
            {
                if (string.Equals(item.Game.LaunchPath, entry.DiscPath, comparison))
                {
                    return item.Game;
                }
            }
        }

        return FindGameByTitleId(entry.TitleId);
    }

    /// <summary>Finds a library title by its XBE certificate title id.</summary>
    /// <param name="titleId">XBE title id.</param>
    /// <returns>The matching title, or null when it is not in the library.</returns>
    public GameEntry? FindGameByTitleId(uint titleId)
    {
        if (titleId == 0)
        {
            return null;
        }

        foreach (GameListItem item in _all)
        {
            if (item.Game.TitleId == titleId)
            {
                return item.Game;
            }
        }

        foreach (GameListItem item in _all)
        {
            if (item.Game.TitleId == 0)
            {
                ResolveLibraryIdentity(item);
                if (item.Game.TitleId == titleId)
                {
                    return item.Game;
                }
            }
        }

        return null;
    }

    /// <summary>Public command: imports a custom cover for the selected game.</summary>
    [RelayCommand]
    private async Task SetCoverAsync()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        string? source = await Shell.Dialogs.PickFileAsync(
            "Choose a cover image",
            FileDialogService.CoverImageTypes).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        try
        {
            ResolveLibraryIdentity(item);
            uint coverTitleId = item.Game.HasDistinctTitleId ? item.Game.TitleId : 0;
            string target = CustomCoverStore.Import(
                source,
                ResolveCoverDirectory(),
                coverTitleId,
                item.LibraryKey);
            LibraryGameState state = EnsureState(item);
            state.CustomCoverPath = target;
            item.SetCustomCoverPath(target);
            SaveLibraryStateFile();
            Shell.ShowToast("Custom cover imported. The game image was not modified.");
            Shell.AddLog(LogLevel.Info, "Custom cover imported for " + item.Title + ": " + target, category: LogCategory.Library);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException
                                              or InvalidDataException)
        {
            Shell.AddLog(LogLevel.Warning, "Could not import the cover: " + exception.Message, category: LogCategory.Library);
            Shell.ShowToast(exception.Message);
        }
    }

    /// <summary>Public command: removes the imported cover and restores the matched cover.</summary>
    [RelayCommand]
    private void RemoveCustomCover()
    {
        GameListItem? item = SelectedGame;
        if (item is null || !item.HasCustomCover)
        {
            return;
        }

        string? path = item.CustomCoverPath;
        _ = CustomCoverStore.Remove(path, ResolveCoverDirectory());
        LibraryGameState state = EnsureState(item);
        state.CustomCoverPath = string.Empty;
        item.SetCustomCoverPath(null);
        SaveLibraryStateFile();
        Shell.ShowToast("Custom cover removed.");
    }

    /// <summary>Public command: renames the selected game for display.</summary>
    [RelayCommand]
    private async Task RenameGameAsync()
    {
        GameListItem? item = SelectedGame;
        Window? owner = Shell.Dialogs.Window;
        if (item is null || owner is null)
        {
            return;
        }

        string? title = await TextPromptWindow.ShowAsync(
            owner,
            "Rename game",
            "Display title",
            item.HasCustomTitle ? item.CustomTitle : item.BaseTitle,
            multiline: false,
            hint: "Leave empty to restore the scanned title. The image file is not renamed.").ConfigureAwait(true);
        if (title is null)
        {
            return;
        }

        string value = title.Trim();
        LibraryGameState state = EnsureState(item);
        state.CustomTitle = value;
        item.SetCustomTitle(value);
        SaveLibraryStateFile();
        ApplyView();
    }

    /// <summary>Public command: edits the selected game's notes.</summary>
    [RelayCommand]
    private async Task EditNotesAsync()
    {
        GameListItem? item = SelectedGame;
        Window? owner = Shell.Dialogs.Window;
        if (item is null || owner is null)
        {
            return;
        }

        string? notes = await TextPromptWindow.ShowAsync(
            owner,
            "Notes",
            "Notes for " + item.Title,
            item.Notes,
            multiline: true,
            hint: "Notes are stored in library-state.json and never written to the game image.").ConfigureAwait(true);
        if (notes is null)
        {
            return;
        }

        LibraryGameState state = EnsureState(item);
        state.Notes = notes.Trim();
        item.SetNotes(state.Notes);
        SaveLibraryStateFile();
        ApplyView();
    }

    /// <summary>Public command: restores the scanned display title.</summary>
    [RelayCommand]
    private void ResetCustomTitle()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        LibraryGameState state = EnsureState(item);
        state.CustomTitle = string.Empty;
        item.SetCustomTitle(null);
        SaveLibraryStateFile();
        ApplyView();
    }

    /// <summary>Public command: clears the selected game's notes.</summary>
    [RelayCommand]
    private void ClearNotes()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        LibraryGameState state = EnsureState(item);
        state.Notes = string.Empty;
        item.SetNotes(null);
        SaveLibraryStateFile();
        ApplyView();
    }

    /// <summary>Public command: toggles the selected game's hidden flag.</summary>
    [RelayCommand]
    private void ToggleHidden()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        SetHidden(item, !item.IsHidden);
        ApplyView();
    }

    /// <summary>Public command: toggles the selected game's completed flag.</summary>
    [RelayCommand]
    private void ToggleCompleted()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        LibraryGameState state = EnsureState(item);
        state.Completed = !item.IsCompleted;
        item.SetCompleted(state.Completed);
        SaveLibraryStateFile();
        ApplyView();
    }

    /// <summary>Public command: toggles the selected game's broken flag.</summary>
    [RelayCommand]
    private void ToggleBroken()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        LibraryGameState state = EnsureState(item);
        state.Broken = !item.IsBroken;
        item.SetBroken(state.Broken);
        SaveLibraryStateFile();
        ApplyView();
    }

    /// <summary>Public command: opens the selected game's folder.</summary>
    [RelayCommand]
    private void OpenSelectedFolder()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        try
        {
            FolderLauncher.Open(item.Folder);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Shell.ShowToast("Could not open the game folder.");
            Shell.AddLog(LogLevel.Warning, "Could not open the game folder: " + exception.Message, category: LogCategory.Library);
        }
    }

    /// <summary>Public command: copies the selected title id.</summary>
    [RelayCommand]
    private async Task CopyTitleIdAsync()
    {
        GameListItem? item = SelectedGame;
        if (item is null || !item.HasDistinctTitleId)
        {
            Shell.ShowToast("This game has no resolved title id yet.");
            return;
        }

        await Shell.Dialogs.CopyTextAsync(item.ShortTitleIdText).ConfigureAwait(true);
        Shell.ShowToast("Title id copied.");
    }

    /// <summary>Public command: copies the selected image path.</summary>
    [RelayCommand]
    private async Task CopyPathAsync()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        await Shell.Dialogs.CopyTextAsync(item.Path).ConfigureAwait(true);
        Shell.ShowToast("Path copied.");
    }

    /// <summary>Public command: clears the selected game's recorded play time.</summary>
    [RelayCommand]
    private void ResetSelectedPlayTime()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        ResetPlayTime(item);
        Shell.ShowToast("Play time reset.");
    }

    /// <summary>Public command: opens the Settings page with an override for this title.</summary>
    [RelayCommand]
    private void OpenTitleSettings()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        ResolveLibraryIdentity(item);
        Shell.Settings.OpenTitleSettings(item.Game);
        Shell.NavigateTo(PageKind.Settings);
    }

    /// <summary>Public command: opens the direct per-game settings dialog.</summary>
    [RelayCommand]
    private async Task OpenGameSettingsAsync()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        ResolveLibraryIdentity(item);
        await Shell.OpenPerGameSettingsAsync(item.Game).ConfigureAwait(true);
    }

    /// <summary>
    /// Public command: sets or clears the selected game's core override:
    /// <c>xgrid</c>, <c>xbased</c>, or an empty string to inherit.
    /// </summary>
    /// <param name="core">Core id or empty to inherit.</param>
    [RelayCommand]
    private void SetGameCoreOverride(string? core)
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        ResolveLibraryIdentity(item);
        Shell.SetPerGameCoreOverride(item.Game, core);
    }

    /// <summary>Returns the selected game's per-title core override, or null when it inherits.</summary>
    public string? GetSelectedCoreOverride()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return null;
        }

        ResolveLibraryIdentity(item);
        return Shell.GetPerGameCoreOverride(item.Game);
    }

    /// <summary>Public command: clears the selected game's shader cache.</summary>
    [RelayCommand]
    private void ClearSelectedShaderCache()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        ClearShaderCache(item);
    }

    /// <summary>Public command: creates a desktop shortcut for the selected game.</summary>
    [RelayCommand]
    private void CreateDesktopShortcut()
    {
        CreateShortcut(startMenu: false);
    }

    /// <summary>Public command: creates a Start-menu shortcut for the selected game.</summary>
    [RelayCommand]
    private void CreateStartMenuShortcut()
    {
        CreateShortcut(startMenu: true);
    }

    /// <summary>Public command: writes a non-Steam shortcut into Steam's shortcuts file.</summary>
    [RelayCommand]
    private async Task CreateSteamShortcutAsync()
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        if (!item.IsLaunchable)
        {
            Shell.ShowToast("A loose XBE cannot be started directly; use a game folder with default.xbe or wrap it in a disc image first.");
            return;
        }

        bool steamRunning = SteamShortcutService.IsSteamRunning();
        string manualCommand = SteamShortcutService.BuildManualLaunchCommand(item.Path, fullscreen: true);
        string? shortcutsPath = SteamShortcutService.FindShortcutsFile();
        if (steamRunning || shortcutsPath is null)
        {
            string reason = steamRunning
                ? "Steam is running; close it before writing shortcuts.vdf."
                : "Steam's userdata shortcuts.vdf was not found.";
            Shell.AddLog(LogLevel.Warning, reason, reportBug: false, category: LogCategory.Library);
            await ShowSteamFallbackAsync(reason, manualCommand).ConfigureAwait(true);
            return;
        }

        SteamShortcutWriteResult result = SteamShortcutWriter.Write(
            shortcutsPath,
            SteamShortcutService.BuildEntry(item.Title, item.Path, fullscreen: true),
            steamRunning: false);
        if (result.Success)
        {
            Shell.ShowToast("Steam shortcut created.");
            Shell.AddLog(
                LogLevel.Info,
                "Created Steam shortcut in " + result.ShortcutsPath
                + (result.BackupPath.Length > 0 ? " (backup: " + result.BackupPath + ")" : string.Empty),
                category: LogCategory.Library);
            return;
        }

        Shell.AddLog(LogLevel.Warning, result.Message, reportBug: false, category: LogCategory.Library);
        await ShowSteamFallbackAsync(result.Message, manualCommand).ConfigureAwait(true);
    }

    private async Task ShowSteamFallbackAsync(string reason, string command)
    {
        Window? owner = Shell.Dialogs.Window;
        if (owner is null)
        {
            await Shell.Dialogs.CopyTextAsync(command).ConfigureAwait(true);
            Shell.ShowToast("Steam shortcut not written; launch command copied.");
            return;
        }

        await LaunchCommandWindow.ShowAsync(
            owner,
            "Steam shortcut was not written: " + reason,
            "Run this command from a terminal or paste it into Steam's launch options for a manually added non-Steam game.",
            command).ConfigureAwait(true);
    }

    /// <summary>Public command: creates a user collection.</summary>
    [RelayCommand]
    private async Task NewCollectionAsync()
    {
        Window? owner = Shell.Dialogs.Window;
        if (owner is null)
        {
            return;
        }

        string? name = await TextPromptWindow.ShowAsync(
            owner,
            "New collection",
            "Collection name",
            string.Empty,
            multiline: false,
            hint: "Collections are stored in library-state.json; games stay where they are.").ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        GameSet? collection = _libraryState.State.CreateCollection(name);
        if (collection is null)
        {
            Shell.ShowToast("That collection name is empty or already used.");
            return;
        }

        SaveLibraryStateFile();
        RebuildCollectionChoices(CurrentCollection?.Id);
        ApplyView();
        Shell.ShowToast("Collection created.");
    }

    /// <summary>Public command: renames the selected collection.</summary>
    [RelayCommand]
    private async Task RenameCollectionAsync()
    {
        GameSet? collection = CurrentCollection;
        Window? owner = Shell.Dialogs.Window;
        if (collection is null || owner is null)
        {
            return;
        }

        string? name = await TextPromptWindow.ShowAsync(
            owner,
            "Rename collection",
            "Collection name",
            collection.Name,
            multiline: false,
            hint: "Use a name that is not already used by another collection.").ConfigureAwait(true);
        if (name is null)
        {
            return;
        }

        if (!_libraryState.State.RenameCollection(collection.Id, name))
        {
            Shell.ShowToast("The name is empty or already used.");
            return;
        }

        SaveLibraryStateFile();
        RebuildCollectionChoices(collection.Id);
        ApplyView();
    }

    /// <summary>Public command: deletes the selected collection.</summary>
    [RelayCommand]
    private async Task DeleteCollectionAsync()
    {
        GameSet? collection = CurrentCollection;
        Window? owner = Shell.Dialogs.Window;
        if (collection is null || owner is null)
        {
            return;
        }

        bool confirmed = await ConfirmWindow.ShowAsync(
            owner,
            "Delete collection",
            "Delete the collection \"" + collection.Name + "\"? Games, notes and play time are kept.",
            "Delete collection").ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        string id = collection.Id;
        _ = _libraryState.State.DeleteCollection(id);
        SaveLibraryStateFile();
        foreach (GameListItem item in _all)
        {
            ApplyCollectionsToItem(item);
        }

        RebuildCollectionChoices();
        ApplyView();
    }

    /// <summary>Public command: moves the selected collection up.</summary>
    [RelayCommand]
    private void MoveCollectionUp()
    {
        MoveCurrentCollection(-1);
    }

    /// <summary>Public command: moves the selected collection down.</summary>
    [RelayCommand]
    private void MoveCollectionDown()
    {
        MoveCurrentCollection(1);
    }

    /// <summary>Public command: adds the selection to one collection.</summary>
    /// <param name="collection">Target collection.</param>
    [RelayCommand]
    private void AddSelectedToCollection(GameSet? collection)
    {
        if (collection is null)
        {
            return;
        }

        List<GameListItem> targets = GetTargetItems();
        if (targets.Count == 0)
        {
            return;
        }

        int added = 0;
        foreach (GameListItem item in targets)
        {
            if (_libraryState.State.AddToCollection(collection.Id, item.LibraryKey))
            {
                added++;
            }

            ApplyCollectionsToItem(item);
        }

        SaveLibraryStateFile();
        Shell.ShowToast(added == 0
            ? "Already in the collection."
            : "Added " + added.ToString(System.Globalization.CultureInfo.InvariantCulture)
              + (added == 1 ? " game to " : " games to ") + collection.Name + ".");
        ApplyViewIfNeeded();
    }

    /// <summary>Public command: removes the selection from a collection.</summary>
    /// <param name="collection">Collection to remove the games from.</param>
    [RelayCommand]
    private void RemoveSelectedFromCollection(GameSet? collection)
    {
        RemoveFromCollection(collection);
    }

    /// <summary>Public command: removes the selection from the current collection.</summary>
    [RelayCommand]
    private void RemoveSelectedFromCurrentCollection()
    {
        RemoveFromCollection(CurrentCollection);
    }

    private void RemoveFromCollection(GameSet? collection)
    {
        if (collection is null)
        {
            return;
        }

        List<GameListItem> targets = GetTargetItems();
        int removed = 0;
        foreach (GameListItem item in targets)
        {
            if (_libraryState.State.RemoveFromCollection(collection.Id, item.LibraryKey))
            {
                removed++;
            }

            ApplyCollectionsToItem(item);
        }

        if (removed > 0)
        {
            SaveLibraryStateFile();
            Shell.ShowToast("Removed from " + collection.Name + ".");
            ApplyView();
        }
    }

    /// <summary>Public command: used by the batch bar to add to the chosen collection.</summary>
    [RelayCommand]
    private void AddSelectionToBatchCollection()
    {
        AddSelectedToCollection(BatchCollection);
    }

    /// <summary>Public command: hides every game in the batch selection.</summary>
    [RelayCommand]
    private void HideSelection()
    {
        SetHiddenForTargets(true);
    }

    /// <summary>Public command: clears play time for every game in the batch selection.</summary>
    [RelayCommand]
    private void ResetSelectionPlayTime()
    {
        List<GameListItem> targets = GetTargetItems();
        foreach (GameListItem item in targets)
        {
            ResetPlayTimeRecord(item);
        }

        Shell.SaveLibraryState();
        ApplyViewIfNeeded();
        Shell.ShowToast(targets.Count == 1 ? "Play time reset." : "Play time reset for " + targets.Count + " games.");
    }

    /// <summary>Public command: clears the shader cache for every game in the batch selection.</summary>
    [RelayCommand]
    private void ClearSelectionShaderCache()
    {
        List<GameListItem> targets = GetTargetItems();
        foreach (GameListItem item in targets)
        {
            ClearShaderCache(item, showToast: false);
        }

        Shell.ShowToast("Shader cache cleared for " + targets.Count + " games.");
    }

    /// <summary>Public command: copies the resolved title ids of the batch selection.</summary>
    [RelayCommand]
    private async Task CopySelectionTitleIdsAsync()
    {
        List<string> ids = GetTargetItems()
            .Where(item => item.HasDistinctTitleId)
            .Select(item => item.ShortTitleIdText)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0)
        {
            Shell.ShowToast("No selected game has a resolved title id yet.");
            return;
        }

        await Shell.Dialogs.CopyTextAsync(string.Join(Environment.NewLine, ids)).ConfigureAwait(true);
        Shell.ShowToast(ids.Count == 1 ? "Title id copied." : ids.Count + " title ids copied.");
    }

    private List<GameListItem> GetTargetItems()
    {
        if (SelectedGames.Count > 0)
        {
            return [.. SelectedGames];
        }

        return SelectedGame is { } game ? [game] : [];
    }

    private LibraryGameState EnsureState(GameListItem item)
    {
        return _libraryState.State.EnsureGame(item.LibraryKey, DateTime.UtcNow);
    }

    private void SetHidden(GameListItem item, bool hidden)
    {
        LibraryGameState state = EnsureState(item);
        state.Hidden = hidden;
        item.SetHidden(hidden);
        SaveLibraryStateFile();
    }

    private void SetHiddenForTargets(bool hidden)
    {
        List<GameListItem> targets = GetTargetItems();
        foreach (GameListItem item in targets)
        {
            LibraryGameState state = EnsureState(item);
            state.Hidden = hidden;
            item.SetHidden(hidden);
        }

        SaveLibraryStateFile();
        Shell.ShowToast(hidden ? "Hidden from the library." : "Shown in the library.");
        ApplyView();
    }

    private void ResetPlayTime(GameListItem item)
    {
        ResetPlayTimeRecord(item);
        Shell.SaveLibraryState();
        ApplyViewIfNeeded();
    }

    private void ResetPlayTimeRecord(GameListItem item)
    {
        var keys = new[]
        {
            item.LibraryKey,
            EmulatorSettings.NormalizeTitleKey(item.Path),
        };
        for (int index = 0; index < keys.Length; index++)
        {
            _ = Shell.Config.LibraryPlayState.Remove(keys[index]);
        }

        item.SetPlayState(null);
    }

    private void ClearShaderCache(GameListItem item, bool showToast = true)
    {
        if (Shell.IsRunning && ReferenceEquals(item.Game, Shell.CurrentGame))
        {
            Shell.ShowToast("Power off the console before clearing the running game's shader cache.");
            return;
        }

        var cache = new ShaderCacheMaintenance(
            Path.Combine(SettingsStore.ResolveDirectory(), "xemu"));
        long freed = cache.ClearTitle(item.Game.TitleId, item.Path);
        if (showToast)
        {
            Shell.ShowToast(freed > 0
                ? "Shader cache cleared for this title."
                : "This title has no shader cache.");
        }

        if (freed > 0)
        {
            Shell.AddLog(LogLevel.Info, "Cleared " + freed + " bytes of shader cache for " + item.Title, category: LogCategory.Display);
        }
    }

    private void CreateShortcut(bool startMenu)
    {
        GameListItem? item = SelectedGame;
        if (item is null)
        {
            return;
        }

        if (!item.IsLaunchable)
        {
            Shell.ShowToast("A loose XBE cannot be started directly; use a game folder with default.xbe or wrap it in a disc image first.");
            return;
        }

        try
        {
            string path = startMenu
                ? ShortcutService.CreateStartMenuShortcut(item.Title, item.Path, fullscreen: true)
                : ShortcutService.CreateDesktopShortcut(item.Title, item.Path, fullscreen: true);
            Shell.ShowToast("Shortcut created: " + path);
            Shell.AddLog(LogLevel.Info, "Created shortcut: " + path, category: LogCategory.Library);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or PlatformNotSupportedException
                                              or System.ComponentModel.Win32Exception
                                              or System.Reflection.TargetInvocationException
                                              or System.Runtime.InteropServices.COMException)
        {
            Shell.AddLog(LogLevel.Warning, "Could not create the shortcut: " + exception.Message, category: LogCategory.Library);
            Shell.ShowToast(exception.Message);
        }
    }

    private void MoveCurrentCollection(int delta)
    {
        GameSet? collection = CurrentCollection;
        if (collection is null || !_libraryState.State.MoveCollection(collection.Id, delta))
        {
            return;
        }

        SaveLibraryStateFile();
        RebuildCollectionChoices(collection.Id);
        ApplyView();
    }

    private void LoadSavedView()
    {
        if (_loadingView)
        {
            return;
        }

        _loadingView = true;
        try
        {
            LibraryViewState view = _libraryState.State.View;
            ShowHidden = view.ShowHidden;
            FilterIndex = Math.Clamp(view.FilterIndex, 0, 6);
            SortIndex = Math.Clamp(view.SortIndex, 0, 8);
            FormatFilterIndex = MapFormatFilterIndex(view.Format);
            RegionFilterIndex = MapRegionFilterIndex(view.Region);
            RebuildCollectionChoices(view.CollectionId);
        }
        finally
        {
            _loadingView = false;
        }
    }

    private void PersistViewState()
    {
        if (_loadingView)
        {
            return;
        }

        LibraryViewState view = _libraryState.State.View;
        view.ShowHidden = ShowHidden;
        view.FilterIndex = FilterIndex;
        view.SortIndex = SortIndex;
        view.CollectionId = CollectionFilterIndex == 1
            ? UncategorizedId
            : CurrentCollection?.Id ?? string.Empty;
        view.Format = FormatFilterIndex switch
        {
            1 => "ISO",
            2 => "CHD",
            3 => "CCI",
            4 => "ZAR",
            5 => "BIN",
            6 => "M3U",
            7 => "XBE",
            8 => "FOLDER",
            _ => string.Empty,
        };
        view.Region = RegionFilterIndex switch
        {
            1 => "USA",
            2 => "Europe",
            3 => "Japan",
            4 => "Other",
            _ => string.Empty,
        };
        SaveLibraryStateFile();
    }

    private void SaveLibraryStateFile()
    {
        _libraryState.Save();
        if (_libraryState.LastSaveProblem is { } problem)
        {
            Shell.AddLog(LogLevel.Warning, "Could not save the library state: " + problem, category: LogCategory.Library);
        }
    }

    private void LogStateProblem()
    {
        if (_stateProblemLogged || string.IsNullOrWhiteSpace(_libraryState.LastLoadProblem))
        {
            return;
        }

        _stateProblemLogged = true;
        Shell.AddLog(LogLevel.Warning, _libraryState.LastLoadProblem, reportBug: false, category: LogCategory.Library);
    }

    private void RebuildCollectionChoices(string? selectId = null)
    {
        bool wasLoading = _loadingView;
        _loadingView = true;
        try
        {
            string? keep = selectId ?? CurrentCollection?.Id;
            Collections.Clear();
            foreach (GameSet collection in _libraryState.State.Collections)
            {
                Collections.Add(collection);
            }

            CollectionChoices.Clear();
            CollectionChoices.Add(new LibraryCollectionChoice(string.Empty, "All collections"));
            CollectionChoices.Add(new LibraryCollectionChoice(UncategorizedId, "Uncategorized"));
            int selectedIndex = 0;
            if (string.Equals(keep, UncategorizedId, StringComparison.Ordinal))
            {
                selectedIndex = 1;
            }

            for (int index = 0; index < Collections.Count; index++)
            {
                GameSet collection = Collections[index];
                CollectionChoices.Add(new LibraryCollectionChoice(collection.Id, collection.Name));
                if (!string.IsNullOrWhiteSpace(keep)
                    && string.Equals(collection.Id, keep, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = index + 2;
                }
            }

            CollectionFilterIndex = Math.Clamp(selectedIndex, 0, CollectionChoices.Count - 1);
            if (BatchCollection is null || !Collections.Contains(BatchCollection))
            {
                BatchCollection = Collections.FirstOrDefault();
            }
        }
        finally
        {
            _loadingView = wasLoading;
        }

        OnPropertyChanged(nameof(HasCollections));
        OnPropertyChanged(nameof(HasCurrentCollection));
    }

    private void ApplyCollectionsToItem(GameListItem item)
    {
        item.SetCollections(
            _libraryState.State.CollectionsFor(item.LibraryKey).Select(collection => collection.Id));
    }

    private async Task EnsureRenderCatalogAsync(CancellationToken cancellationToken)
    {
        if (_renderTests.Count > 0)
        {
            return;
        }

        try
        {
            _renderTests = await Task.Run(
                    () => RenderTestCatalog.LoadDefault(SettingsStore.ResolveDirectory()),
                    cancellationToken)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException exception)
        {
            Log.Debug(exception, "The render-test catalog load was cancelled");
            return;
        }

        if (_renderTests.Count == 0 && !_hostedCatalogRefreshTried)
        {
            _hostedCatalogRefreshTried = true;
            _ = RefreshHostedRenderCatalogAsync();
        }
    }

    private async Task RefreshHostedRenderCatalogAsync()
    {
        try
        {
            string directory = SettingsStore.ResolveDirectory();
            if (!await RenderTestCatalog.RefreshCachedAsync(directory, CancellationToken.None).ConfigureAwait(true))
            {
                return;
            }

            RenderTestCatalog catalog = await Task.Run(() => RenderTestCatalog.LoadDefault(directory))
                .ConfigureAwait(true);
            if (catalog.Count == 0)
            {
                return;
            }

            _renderTests = catalog;
            ApplyRenderTestsToItems();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or HttpRequestException)
        {
            Log.Debug(exception, "The hosted render-test catalog could not be loaded");
        }
    }

    private void ApplyRenderTestsToItems()
    {
        foreach (GameListItem item in _all)
        {
            RenderTestResult? result = _renderTests.Find(item.Game.TitleId, item.Path, item.BaseTitle);
            if (result is not null)
            {
                item.SetRenderTest(result, Shell.Config.LibraryHoverPreviews);
            }
        }
    }

    private static int MapFormatFilterIndex(string? format)
    {
        return format?.ToUpperInvariant() switch
        {
            "ISO" => 1,
            "CHD" => 2,
            "CCI" => 3,
            "ZAR" => 4,
            "BIN" => 5,
            "M3U" => 6,
            "XBE" => 7,
            "FOLDER" => 8,
            _ => 0,
        };
    }

    private static int MapRegionFilterIndex(string? region)
    {
        return region switch
        {
            "USA" => 1,
            "Europe" => 2,
            "Japan" => 3,
            "Other" => 4,
            _ => 0,
        };
    }

    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(IsListView));
        OnPropertyChanged(nameof(ShowActionMenu));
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
        SelectedGames.Clear();
        _selected.Clear();
        _visible.Clear();
        _loadedCount = 0;
        _all.Clear();
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(ShowBatchActions));
        NotifyViewState();
    }
}
