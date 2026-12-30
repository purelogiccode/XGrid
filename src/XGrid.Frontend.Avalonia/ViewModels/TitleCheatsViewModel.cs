using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Memory;
using XGrid.Frontend.Avalonia.Services.Trainers;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One saved cheat entry shown on the game information panel.</summary>
public sealed class TitleCheatEntryItem
{
    /// <summary>Creates a saved-cheat row.</summary>
    /// <param name="entry">Parsed cheat entry.</param>
    internal TitleCheatEntryItem(MemoryCheatEntry entry)
    {
        AddressText = "0x" + entry.Address.ToString("X8", CultureInfo.InvariantCulture);
        ValueText = MemoryValue.FormatValue(entry.Bytes);
        Label = entry.Label;
        IsFrozen = entry.Frozen;
    }

    /// <summary>Gets the formatted address.</summary>
    public string AddressText { get; }

    /// <summary>Gets the saved value.</summary>
    public string ValueText { get; }

    /// <summary>Gets the optional label, or an empty string.</summary>
    public string Label { get; }

    /// <summary>Gets a value indicating whether a label is present.</summary>
    public bool HasLabel => Label.Length > 0;

    /// <summary>Gets a value indicating whether the entry is saved as frozen.</summary>
    public bool IsFrozen { get; }

    /// <summary>Gets the display label, falling back to the address.</summary>
    public string DisplayLabel => HasLabel ? Label : AddressText;

    /// <summary>Gets the freeze state text.</summary>
    public string FreezeText => IsFrozen ? "Frozen" : "Watched";
}

/// <summary>
/// Title-page discovery section for per-title cheat files, mirroring the signed
/// patch-catalog card: it lists saved watch/freeze entries and opens the
/// memory workbench for the title.
/// </summary>
public sealed class TitleCheatsViewModel : ObservableObject
{
    private readonly GameEntry _game;
    private readonly string _titleName;
    private readonly MemoryCheatStore _store;
    private readonly TrainerCatalog _trainers;
    private string _statusText = string.Empty;
    private string _scriptsSummary = string.Empty;
    private string _trainersSummary = string.Empty;
    private string _warning = string.Empty;

    /// <summary>Creates the title-page cheat section.</summary>
    /// <param name="shell">Application shell.</param>
    /// <param name="game">Title whose cheat file is shown.</param>
    /// <param name="titleName">Display title.</param>
    internal TitleCheatsViewModel(MainWindowViewModel shell, GameEntry game, string titleName)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(game);
        _game = game;
        _titleName = titleName;
        _store = new MemoryCheatStore(shell.MemoryDataDirectory);
        _trainers = new TrainerCatalog(shell.MemoryDataDirectory);
        RefreshCommand = new RelayCommand(Refresh);
        OpenWorkbenchCommand = new RelayCommand(() => shell.ShowMemoryWorkbench(game));
        OpenFolderCommand = new RelayCommand(() => _ = shell.OpenMemoryCheatsFolderAsync());
        OpenTrainersFolderCommand = new RelayCommand(() => _ = shell.OpenMemoryTrainersFolderAsync());
        Refresh();
    }

    /// <summary>Gets the saved cheat entries.</summary>
    public ObservableCollection<TitleCheatEntryItem> Entries { get; } = [];

    /// <summary>Gets a value indicating whether no saved cheat entries or scripts exist.</summary>
    public bool IsEmpty => Entries.Count == 0 && ScriptsSummary.Length == 0;

    /// <summary>Gets the section status line.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            _statusText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Gets a summary of scripted cheats in the title's cheat file.</summary>
    public string ScriptsSummary
    {
        get => _scriptsSummary;
        private set
        {
            _scriptsSummary = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasScripts));
        }
    }

    /// <summary>Gets a value indicating whether the cheat file contains scripted cheats.</summary>
    public bool HasScripts => ScriptsSummary.Length > 0;

    /// <summary>Gets a summary of the title's Xbox console trainer files.</summary>
    public string TrainersSummary
    {
        get => _trainersSummary;
        private set
        {
            _trainersSummary = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasTrainers));
        }
    }

    /// <summary>Gets a value indicating whether any trainer files are available for the title.</summary>
    public bool HasTrainers => TrainersSummary.Length > 0;

    /// <summary>Gets a readable cheat-file warning, or an empty string.</summary>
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

    /// <summary>Gets a value indicating whether a warning is shown.</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Gets the command that re-reads this title's cheat file.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Gets the command that opens the memory workbench for this title.</summary>
    public IRelayCommand OpenWorkbenchCommand { get; }

    /// <summary>Gets the command that opens the per-title cheats folder.</summary>
    public IRelayCommand OpenFolderCommand { get; }

    /// <summary>Gets the command that opens the title's trainer folder.</summary>
    public IRelayCommand OpenTrainersFolderCommand { get; }

    /// <summary>Re-reads the title's cheat file.</summary>
    public void Refresh()
    {
        Entries.Clear();
        Warning = string.Empty;
        ScriptsSummary = string.Empty;
        TrainersSummary = string.Empty;
        if (_game.TitleId == 0)
        {
            StatusText = "This title has no resolved title id yet; its cheat file cannot be discovered.";
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }

        RefreshTrainerSummary();
        if (!_store.TryLoadTitle(_game.TitleId, out MemoryCheatDocument document, out string problem))
        {
            Warning = CombineWarning(problem, Warning);
            StatusText = "The per-title cheat file could not be read.";
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }

        int frozen = 0;
        foreach (MemoryCheatEntry entry in document.Entries)
        {
            Entries.Add(new TitleCheatEntryItem(entry));
            if (entry.Frozen)
            {
                frozen++;
            }
        }

        if (document.Scripts.Count > 0)
        {
            var names = new List<string>();
            int enabled = 0;
            for (int index = 0; index < document.Scripts.Count; index++)
            {
                MemoryCheatScript script = document.Scripts[index];
                if (script.Enabled)
                {
                    enabled++;
                }

                if (index < 4)
                {
                    names.Add(script.Name);
                }
            }

            string listed = string.Join(", ", names);
            if (document.Scripts.Count > names.Count)
            {
                listed += ", ...";
            }

            ScriptsSummary = document.Scripts.Count == 1
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"1 scripted cheat ({listed}) is available to the core when this title runs; {enabled} enabled.")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{document.Scripts.Count} scripted cheats ({listed}) are available to the core when this title runs; {enabled} enabled.");
        }

        if (Entries.Count == 0 && document.Scripts.Count == 0)
        {
            StatusText = string.Create(
                CultureInfo.InvariantCulture,
                $"No per-title cheats saved for {_titleName} (0x{_game.TitleId:X8}).");
        }
        else if (Entries.Count == 0)
        {
            StatusText = string.Create(
                CultureInfo.InvariantCulture,
                $"{document.Scripts.Count} scripted cheat(s) saved for 0x{_game.TitleId:X8}.");
        }
        else if (document.Scripts.Count == 0)
        {
            StatusText = string.Create(
                CultureInfo.InvariantCulture,
                $"{Entries.Count} saved cheat entr{(Entries.Count == 1 ? "y" : "ies")} for 0x{_game.TitleId:X8}; {frozen} saved as active freeze(s) re-apply when this title runs.");
        }
        else
        {
            StatusText = string.Create(
                CultureInfo.InvariantCulture,
                $"{Entries.Count} saved cheat entr{(Entries.Count == 1 ? "y" : "ies")} ({frozen} frozen) and {document.Scripts.Count} scripted cheat(s) for 0x{_game.TitleId:X8}; enabled cheats apply when this title runs.");
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    private void RefreshTrainerSummary()
    {
        TrainerScanResult trainerScan = _trainers.ScanTitle(_game.TitleId);
        if (trainerScan.Files.Count > 0)
        {
            int options = 0;
            int armedFiles = 0;
            foreach (TrainerFileEntry file in trainerScan.Files)
            {
                string states = trainerScan.States.TryGetValue(file.FileName, out string? saved)
                    ? saved
                    : string.Empty;
                int enabled = states.Count(static c => c == '1');
                options += enabled;
                if (enabled > 0)
                {
                    armedFiles++;
                }
            }

            TrainersSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"{trainerScan.Files.Count} trainer file(s) (.etm/.xbtf) for 0x{_game.TitleId:X8}; {options} option(s) enabled in {armedFiles} file(s). Trainer changes apply on the next launch.");
        }

        if (trainerScan.Problems.Count > 0)
        {
            Warning = CombineWarning(
                Warning,
                "Trainer files: " + string.Join(" ", trainerScan.Problems));
        }
    }

    private static string CombineWarning(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first))
        {
            return second;
        }

        if (string.IsNullOrWhiteSpace(second))
        {
            return first;
        }

        return first + " " + second;
    }
}
