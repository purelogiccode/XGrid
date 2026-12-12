using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using Serilog;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Loads and saves <c>library-state.json</c>. The file is separate from
/// <c>settings.json</c> so collections, notes and custom covers can grow without
/// rewriting every setting, and so a corrupt curation file never resets the
/// emulator configuration. A newer schema or unreadable JSON is backed up and
/// replaced with an empty state.
/// </summary>
public sealed class LibraryStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly Lock _gate = new();

    /// <summary>Creates the store under the per-user shell data folder.</summary>
    public LibraryStateStore()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates the store under an explicit data folder (tests and tools).</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    internal LibraryStateStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "library-state.json");
        State = Load();
    }

    /// <summary>Gets the library-state file path.</summary>
    public string FilePath => _filePath;

    /// <summary>Gets the loaded state. Mutations are written by <see cref="Save()"/>.</summary>
    public LibraryState State { get; private set; }

    /// <summary>
    /// Gets a value indicating whether <c>library-state.json</c> existed when
    /// the store loaded. A missing file is a first run, not an error.
    /// </summary>
    public bool ExistedAtLoad { get; private set; }

    /// <summary>Gets the readable warning from the last load, or null.</summary>
    public string? LastLoadProblem { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the loaded state is read-only because
    /// the existing file could not be read. Saving is suppressed in that case
    /// so a transient lock cannot replace an intact file with an empty state.
    /// </summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>Gets the readable warning from the last save, or null.</summary>
    public string? LastSaveProblem { get; private set; }

    /// <summary>Re-reads the file and replaces <see cref="State"/>.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            State = Load();
        }
    }

    /// <summary>Saves <see cref="State"/> atomically.</summary>
    public void Save()
    {
        Save(State);
    }

    /// <summary>Saves a state atomically and adopts it as the live state.</summary>
    /// <param name="state">State to save.</param>
    public void Save(LibraryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsReadOnly)
        {
            LastSaveProblem = LastLoadProblem
                ?? "The library state could not be read; saving is disabled for this run.";
            Log.Warning("The library state is read-only after a load failure; saving was skipped: {Path}", _filePath);
            return;
        }

        state.Normalize();
        string temporaryPath = _filePath + ".tmp";
        lock (_gate)
        {
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state, JsonOptions));
                File.Move(temporaryPath, _filePath, overwrite: true);
                State = state;
                LastSaveProblem = null;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException
                                                  or ArgumentException)
            {
                LastSaveProblem = exception.Message;
                Log.Warning(exception, "The library state could not be saved: {Path}", _filePath);
                TryDelete(temporaryPath);
            }
        }
    }

    private LibraryState Load()
    {
        LastLoadProblem = null;
        IsReadOnly = false;
        ExistedAtLoad = File.Exists(_filePath);
        if (!ExistedAtLoad)
        {
            return new LibraryState();
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            LibraryState? state = JsonSerializer.Deserialize<LibraryState>(json, JsonOptions);
            if (state is null)
            {
                BackupFile(".bak");
                LastLoadProblem =
                    "The library state was empty or invalid; it was backed up as library-state.json.bak.";
                return new LibraryState();
            }

            int loadedVersion = state.SchemaVersion <= 0 ? 0 : state.SchemaVersion;
            if (loadedVersion > LibraryState.CurrentSchemaVersion)
            {
                BackupFile(".newer");
                LastLoadProblem =
                    $"The library state uses a newer schema ({loadedVersion}). "
                    + "It was backed up as library-state.json.newer; update XGrid to load it.";
                return new LibraryState();
            }

            state = Migrate(state, loadedVersion);
            state.Normalize();
            return state;
        }
        catch (Exception exception) when (exception is JsonException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            Log.Warning(exception, "The library state is not valid JSON; it was backed up: {Path}", _filePath);
            BackupFile(".bak");
            LastLoadProblem =
                "The library state was not valid JSON; it was backed up as library-state.json.bak "
                + "and an empty state is used.";
            return new LibraryState();
        }
        catch (IOException exception)
        {
            Log.Warning(exception, "The library state could not be read; saving is disabled: {Path}", _filePath);
            IsReadOnly = true;
            LastLoadProblem =
                "The library state could not be read; changes are not saved this run to protect the existing file.";
            return new LibraryState();
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Warning(exception, "The library state is not accessible: {Path}", _filePath);
            IsReadOnly = true;
            LastLoadProblem =
                "The library state is not accessible; changes are not saved this run to protect the existing file.";
            return new LibraryState();
        }
    }

    private static LibraryState Migrate(LibraryState state, int fromVersion)
    {
        // Version 0 is the implicit first schema: fields that are missing keep
        // their defaults and Normalize repairs them. Add explicit steps here
        // when a later schema changes a field's meaning.
        if (fromVersion < 1)
        {
            state.SchemaVersion = 1;
        }

        state.SchemaVersion = LibraryState.CurrentSchemaVersion;
        return state;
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
            Log.Debug(exception, "Could not back up the unreadable library state");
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
            Log.Debug(exception, "Could not remove the temporary library-state file");
        }
    }
}
