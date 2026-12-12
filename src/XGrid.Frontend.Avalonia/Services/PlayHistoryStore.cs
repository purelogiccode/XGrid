using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Serilog;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Persists completed play sessions in the shell data folder. The current
/// session stays in memory until it completes, so the page only lists finished
/// sessions and a crash cannot leave a half-written row in the list.
/// </summary>
public sealed class PlayHistoryStore
{
    /// <summary>The current on-disk schema version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The maximum number of completed sessions kept on disk.</summary>
    public const int MaxEntries = 500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly List<PlayHistoryEntry> _entries = [];
    private ActiveSession? _active;

    /// <summary>Creates a store under the per-user shell data folder.</summary>
    public PlayHistoryStore()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates a store under an explicit data folder (tests and tools).</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    internal PlayHistoryStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "play-history.json");
        Load();
    }

    /// <summary>Gets the history file path.</summary>
    public string FilePath => _filePath;

    /// <summary>Gets the completed sessions, newest first.</summary>
    public IReadOnlyList<PlayHistoryEntry> Entries => _entries;

    /// <summary>Gets a value indicating whether a session is being timed.</summary>
    public bool HasActiveSession => _active is not null;

    /// <summary>Gets the title of the session being timed, or an empty string.</summary>
    public string ActiveTitle => _active?.Title ?? string.Empty;

    /// <summary>Gets the readable warning from the last load, or null.</summary>
    public string? LastLoadProblem { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the loaded history is read-only because
    /// the existing file could not be read. Saving is suppressed so a transient
    /// lock cannot replace an intact history with an empty one.
    /// </summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>Gets the readable warning from the last save, or null.</summary>
    public string? LastSaveProblem { get; private set; }

    /// <summary>Starts timing a launched game.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="title">Display title.</param>
    /// <param name="startedUtc">UTC start time.</param>
    public void Begin(string path, string title, DateTime startedUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_active is not null)
        {
            // A new launch without a stop is treated as the end of the
            // previous session so a missing callback cannot merge two games.
            Complete(startedUtc, faulted: false);
        }

        string resolvedTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(path)
            : title.Trim();
        _active = new ActiveSession(path, resolvedTitle, startedUtc);
    }

    /// <summary>Completes the active session and appends it to the history.</summary>
    /// <param name="endedUtc">UTC end time.</param>
    /// <param name="faulted">True when the core stopped because it faulted.</param>
    /// <returns>The completed entry, or null when no session was active.</returns>
    public PlayHistoryEntry? Complete(DateTime endedUtc, bool faulted)
    {
        ActiveSession? active = _active;
        if (active is null)
        {
            return null;
        }

        _active = null;
        if (endedUtc < active.StartedUtc)
        {
            endedUtc = active.StartedUtc;
        }

        long seconds = (long)Math.Floor((endedUtc - active.StartedUtc).TotalSeconds);
        var entry = new PlayHistoryEntry
        {
            Path = active.Path,
            Title = active.Title,
            StartedUtc = active.StartedUtc,
            EndedUtc = endedUtc,
            Seconds = Math.Max(0, seconds),
            Faulted = faulted,
        };

        _entries.Insert(0, entry);
        Trim();
        Save();
        return entry;
    }

    /// <summary>Removes every completed session and persists the empty history.</summary>
    public void Clear()
    {
        List<PlayHistoryEntry> previous = [.. _entries];
        _entries.Clear();
        Save();
        if (!string.IsNullOrWhiteSpace(LastSaveProblem))
        {
            _entries.Clear();
            _entries.AddRange(previous);
        }
    }

    /// <summary>Re-reads the history file, keeping any active session in memory.</summary>
    public void Reload()
    {
        List<PlayHistoryEntry> previous = [.. _entries];
        _entries.Clear();
        LastSaveProblem = null;
        Load();
        if (LastLoadProblem is not null || IsReadOnly)
        {
            _entries.Clear();
            _entries.AddRange(previous);
        }
    }

    private void Load()
    {
        LastLoadProblem = null;
        IsReadOnly = false;
        if (!File.Exists(_filePath))
        {
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            PlayHistoryDocument? document = JsonSerializer.Deserialize<PlayHistoryDocument>(json, JsonOptions);
            if (document is null)
            {
                BackupFile(".bak");
                LastLoadProblem =
                    "The play history was empty or invalid; it was backed up as play-history.json.bak.";
                return;
            }

            if (document.SchemaVersion > CurrentSchemaVersion)
            {
                BackupFile(".newer");
                LastLoadProblem =
                    $"The play history uses a newer schema ({document.SchemaVersion}); "
                    + "it was backed up as play-history.json.newer.";
                return;
            }

            foreach (PlayHistoryEntry? entry in document.Entries ?? [])
            {
                if (entry is null)
                {
                    continue;
                }

                Normalize(entry);
                _entries.Add(entry);
            }

            _entries.Sort(static (left, right) =>
            {
                int order = right.StartedUtc.CompareTo(left.StartedUtc);
                return order != 0 ? order : right.EndedUtc.CompareTo(left.EndedUtc);
            });
            Trim();
        }
        catch (JsonException exception)
        {
            Log.Warning(exception, "The play history is not valid JSON; it was backed up: {Path}", _filePath);
            BackupFile(".bak");
            LastLoadProblem =
                "The play history was not valid JSON; it was backed up as play-history.json.bak.";
            _entries.Clear();
        }
        catch (IOException exception)
        {
            Log.Warning(exception, "The play history could not be read; saving is disabled: {Path}", _filePath);
            IsReadOnly = true;
            LastLoadProblem =
                "The play history could not be read; changes are not saved this run to protect the existing file.";
            _entries.Clear();
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Warning(exception, "The play history is not accessible: {Path}", _filePath);
            IsReadOnly = true;
            LastLoadProblem =
                "The play history is not accessible; changes are not saved this run to protect the existing file.";
            _entries.Clear();
        }
    }

    private void Save()
    {
        if (IsReadOnly)
        {
            LastSaveProblem = LastLoadProblem
                ?? "The play history could not be read; saving is disabled for this run.";
            Log.Warning("The play history is read-only after a load failure; saving was skipped: {Path}", _filePath);
            return;
        }

        string temporaryPath = _filePath + ".tmp";
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var document = new PlayHistoryDocument
            {
                SchemaVersion = CurrentSchemaVersion,
                Entries = [.. _entries],
            };
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(document, JsonOptions));
            File.Move(temporaryPath, _filePath, overwrite: true);
            LastSaveProblem = null;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            LastSaveProblem = exception.Message;
            Log.Warning(exception, "The play history could not be saved: {Path}", _filePath);
            TryDelete(temporaryPath);
        }
    }

    private static void Normalize(PlayHistoryEntry entry)
    {
        entry.Path = string.IsNullOrWhiteSpace(entry.Path) ? string.Empty : entry.Path.Trim();
        entry.Title = string.IsNullOrWhiteSpace(entry.Title) ? string.Empty : entry.Title.Trim();
        if (entry.Title.Length == 0)
        {
            entry.Title = entry.Path.Length == 0
                ? "Unknown title"
                : Path.GetFileNameWithoutExtension(entry.Path);
        }

        if (entry.EndedUtc < entry.StartedUtc)
        {
            entry.EndedUtc = entry.StartedUtc;
        }

        entry.Seconds = Math.Max(
            0,
            (long)Math.Floor((entry.EndedUtc - entry.StartedUtc).TotalSeconds));
    }

    private void Trim()
    {
        if (_entries.Count > MaxEntries)
        {
            _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
        }
    }

    private void BackupFile(string suffix)
    {
        try
        {
            File.Move(_filePath, _filePath + suffix, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not back up the unreadable play history");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not remove the temporary play-history file");
        }
    }

    private sealed class ActiveSession(string path, string title, DateTime startedUtc)
    {
        public string Path { get; } = path;

        public string Title { get; } = title;

        public DateTime StartedUtc { get; } = startedUtc;
    }

    private sealed class PlayHistoryDocument
    {
        public int SchemaVersion { get; set; }

        public List<PlayHistoryEntry?>? Entries { get; set; } = [];
    }
}
