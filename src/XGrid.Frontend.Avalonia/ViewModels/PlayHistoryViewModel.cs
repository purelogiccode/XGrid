using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Play-history page: completed sessions with duration and result.</summary>
public sealed partial class PlayHistoryViewModel : PageViewModel
{
    private readonly PlayHistoryStore _store;

    [ObservableProperty]
    private bool _hasHistory;

    /// <summary>Creates the history page.</summary>
    /// <param name="shell">Application shell.</param>
    public PlayHistoryViewModel(MainWindowViewModel shell)
        : base(shell)
    {
        _store = new PlayHistoryStore();
        if (!string.IsNullOrWhiteSpace(_store.LastLoadProblem))
        {
            Shell.AddLog(LogLevel.Warning, _store.LastLoadProblem, reportBug: false);
        }

        Refresh();
    }

    /// <summary>Gets the completed sessions, newest first.</summary>
    public ObservableCollection<PlayHistoryItem> Sessions { get; } = [];

    /// <summary>Gets a value indicating whether the empty state should be shown.</summary>
    public bool IsEmpty => !HasHistory;

    /// <summary>Gets a value indicating whether a session is currently being timed.</summary>
    public bool HasActiveSession => _store.HasActiveSession;

    /// <summary>Gets the title of the session currently being timed.</summary>
    public string ActiveSessionTitle => _store.ActiveTitle;

    /// <summary>Gets the session count label.</summary>
    public string SummaryText => Sessions.Count switch
    {
        0 => string.Empty,
        1 => Localizer.Translate("ui.play_history_one_session"),
        _ => Localizer.Format("ui.play_history_many_sessions", Sessions.Count),
    };

    /// <summary>Gets the total play time for the recorded sessions.</summary>
    public string TotalTimeText => Sessions.Count == 0
        ? string.Empty
        : PlayHistoryEntry.FormatDuration(Sessions.Sum(static item => item.EntrySeconds));

    /// <summary>Starts timing a launched game.</summary>
    /// <param name="game">Launched game.</param>
    public void BeginSession(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        _store.Begin(game.Path, game.Title, DateTime.UtcNow);
        OnPropertyChanged(nameof(HasActiveSession));
        OnPropertyChanged(nameof(ActiveSessionTitle));
        ReportSaveProblem();
    }

    /// <summary>Completes the active game session and refreshes the list.</summary>
    /// <param name="faulted">True when the core stopped because it faulted.</param>
    /// <returns>The recorded entry, or null when no session was active.</returns>
    public PlayHistoryEntry? CompleteSession(bool faulted)
    {
        PlayHistoryEntry? entry = _store.Complete(DateTime.UtcNow, faulted);
        if (entry is not null)
        {
            Refresh();
            ReportSaveProblem();
        }

        OnPropertyChanged(nameof(HasActiveSession));
        OnPropertyChanged(nameof(ActiveSessionTitle));
        return entry;
    }

    /// <summary>Rebuilds the visible list from the persisted store.</summary>
    public void Refresh()
    {
        Sessions.Clear();
        foreach (PlayHistoryEntry entry in _store.Entries)
        {
            Sessions.Add(new PlayHistoryItem(entry));
        }

        HasHistory = Sessions.Count > 0;
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(TotalTimeText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Refreshes the page when navigation selects it.</summary>
    public void OnNavigatedTo()
    {
        Refresh();
    }

    /// <summary>Refreshes computed labels after a locale change.</summary>
    public void RefreshLocalizedText()
    {
        Refresh();
    }

    /// <summary>Public command: reloads the persisted history.</summary>
    [RelayCommand]
    private void RefreshHistory()
    {
        _store.Reload();
        Refresh();
        if (!string.IsNullOrWhiteSpace(_store.LastLoadProblem))
        {
            Shell.AddLog(LogLevel.Warning, _store.LastLoadProblem, reportBug: false);
        }
    }

    /// <summary>Public command: deletes every completed session.</summary>
    [RelayCommand]
    private void ClearHistory()
    {
        _store.Clear();
        Refresh();
        if (!string.IsNullOrWhiteSpace(_store.LastSaveProblem))
        {
            ReportSaveProblem();
            Shell.ShowToast("Could not clear the play history.");
            return;
        }

        Shell.AddLog(LogLevel.Info, "Play history cleared.", reportBug: false);
        Shell.ShowToast("Play history cleared");
    }

    private void ReportSaveProblem()
    {
        if (string.IsNullOrWhiteSpace(_store.LastSaveProblem))
        {
            return;
        }

        Shell.AddLog(
            LogLevel.Warning,
            "Could not save the play history: " + _store.LastSaveProblem,
            reportBug: false);
    }
}
