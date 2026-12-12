using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Persists the versioned <c>xemu/xgrid-slots.json</c> sidecar beside the
/// shell's generated core configuration. The sidecar is the commit record for a
/// managed save state; the snapshot itself stays in the core's store.
/// </summary>
public sealed class SaveStateMetadataStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private bool _readOnly;

    /// <summary>Creates the store under the per-user data folder.</summary>
    public SaveStateMetadataStore()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates the store under an explicit data folder (tests and tools).</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    internal SaveStateMetadataStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "xemu", "xgrid-slots.json");
    }

    /// <summary>Gets the sidecar path.</summary>
    public string FilePath => _filePath;

    /// <summary>Gets a value indicating whether a sidecar file exists.</summary>
    public bool Exists => File.Exists(_filePath);

    /// <summary>
    /// Reads the sidecar. A missing file is an empty catalog. A corrupt or
    /// future file is reported and treated as empty; the corrupt file is kept
    /// beside the sidecar for recovery.
    /// </summary>
    /// <param name="catalog">Receives the entries when the sidecar is readable.</param>
    /// <param name="problem">Receives a readable warning, or an empty string.</param>
    /// <returns>True when the sidecar was absent or readable.</returns>
    public bool TryLoad(out SaveStateCatalog catalog, out string problem)
    {
        lock (_gate)
        {
            return TryLoadLocked(out catalog, out problem);
        }
    }

    /// <summary>Reads the sidecar, returning a catalog that is always usable.</summary>
    /// <param name="problem">Receives a readable warning, or an empty string.</param>
    /// <returns>The stored catalog, or an empty one.</returns>
    public SaveStateCatalog LoadOrEmpty(out string problem)
    {
        _ = TryLoad(out SaveStateCatalog catalog, out problem);
        return catalog;
    }

    /// <summary>Writes the catalog through a temporary file and rename.</summary>
    /// <param name="catalog">Catalog to persist.</param>
    /// <returns>True when the sidecar was replaced.</returns>
    public bool Save(SaveStateCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        lock (_gate)
        {
            return SaveLocked(catalog);
        }
    }

    /// <summary>Adds or replaces one entry by snapshot name.</summary>
    /// <param name="entry">Entry to persist.</param>
    /// <returns>True when the sidecar was replaced.</returns>
    public bool Upsert(SaveStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.SnapshotName))
        {
            return false;
        }

        lock (_gate)
        {
            SaveStateCatalog catalog = LoadLocked(out _);
            catalog.Items.RemoveAll(candidate =>
                string.Equals(candidate.SnapshotName, entry.SnapshotName, StringComparison.Ordinal));
            catalog.Items.Add(entry);
            return SaveLocked(catalog);
        }
    }

    /// <summary>Removes the entry with a snapshot name.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <returns>True when the sidecar was rewritten.</returns>
    public bool Remove(string snapshotName)
    {
        if (string.IsNullOrWhiteSpace(snapshotName))
        {
            return false;
        }

        lock (_gate)
        {
            SaveStateCatalog catalog = LoadLocked(out _);
            int removed = catalog.Items.RemoveAll(candidate =>
                string.Equals(candidate.SnapshotName, snapshotName, StringComparison.Ordinal));
            return removed == 0 || SaveLocked(catalog);
        }
    }

    /// <summary>Updates the user label of one entry.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="label">New label.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the entry was found and saved.</returns>
    public bool TryRename(string snapshotName, string label, out string problem)
    {
        lock (_gate)
        {
            SaveStateCatalog catalog = LoadLocked(out problem);
            SaveStateEntry? entry = catalog.Find(snapshotName);
            if (entry is null)
            {
                problem = "The state is not in xgrid-slots.json.";
                return false;
            }

            entry.Label = label.Trim();
            return SaveLocked(catalog, out problem);
        }
    }

    /// <summary>Records the preview file for one entry.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="previewPath">Preview PNG path, or an empty string to clear it.</param>
    /// <returns>True when the entry was found and saved.</returns>
    public bool UpdatePreview(string snapshotName, string previewPath)
    {
        lock (_gate)
        {
            SaveStateCatalog catalog = LoadLocked(out _);
            SaveStateEntry? entry = catalog.Find(snapshotName);
            if (entry is null)
            {
                return false;
            }

            entry.PreviewPath = previewPath;
            return SaveLocked(catalog);
        }
    }

    /// <summary>Records the VM-state size reported by the core.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="bytes">Size in bytes, or 0 when unknown.</param>
    /// <returns>True when the entry was found and saved.</returns>
    public bool UpdateSize(string snapshotName, long bytes)
    {
        lock (_gate)
        {
            SaveStateCatalog catalog = LoadLocked(out _);
            SaveStateEntry? entry = catalog.Find(snapshotName);
            if (entry is null || entry.SnapshotBytes == bytes)
            {
                return false;
            }

            entry.SnapshotBytes = bytes;
            return SaveLocked(catalog);
        }
    }

    private bool TryLoadLocked(out SaveStateCatalog catalog, out string problem)
    {
        catalog = new SaveStateCatalog();
        problem = string.Empty;
        _readOnly = false;
        if (!File.Exists(_filePath))
        {
            return true;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            SaveStateCatalog? parsed = JsonSerializer.Deserialize<SaveStateCatalog>(json, JsonOptions);
            if (parsed is null)
            {
                problem = "The save-state sidecar is empty.";
                return false;
            }

            if (parsed.SchemaVersion > SaveStateCatalog.CurrentSchemaVersion)
            {
                _readOnly = true;
                problem = "The save-state sidecar was written by a newer XGrid.";
                return false;
            }

            catalog = Normalize(parsed);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException)
        {
            _readOnly = true;
            problem = "The save-state sidecar could not be read: " + exception.Message;
            return false;
        }
        catch (Exception exception) when (exception is JsonException
                                              or NotSupportedException
                                              or InvalidOperationException)
        {
            problem = "The save-state sidecar could not be read: " + exception.Message;
            PreserveCorruptFile(exception);
            return false;
        }
    }

    private SaveStateCatalog LoadLocked(out string problem)
    {
        _ = TryLoadLocked(out SaveStateCatalog catalog, out problem);
        return catalog;
    }

    private bool SaveLocked(SaveStateCatalog catalog)
    {
        return SaveLocked(catalog, out _);
    }

    private bool SaveLocked(SaveStateCatalog catalog, out string problem)
    {
        problem = string.Empty;
        if (_readOnly)
        {
            problem = "The save-state sidecar is read-only after a load failure; the existing file was kept.";
            return false;
        }

        catalog.SchemaVersion = SaveStateCatalog.CurrentSchemaVersion;
        string? directory = Path.GetDirectoryName(_filePath);
        if (directory is null)
        {
            problem = "The save-state sidecar path has no directory.";
            return false;
        }

        string temporary = _filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(catalog, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            problem = "The save-state sidecar could not be written: " + exception.Message;
            Log.Debug(exception, "Could not save the save-state sidecar");
            TryDelete(temporary);
            return false;
        }
    }

    private static SaveStateCatalog Normalize(SaveStateCatalog source)
    {
        var catalog = new SaveStateCatalog
        {
            SchemaVersion = source.SchemaVersion,
        };

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract -- JSON may contain a null list.
        if (source.Items is null)
        {
            return catalog;
        }

        foreach (SaveStateEntry entry in source.Items
                     .Where(static entry =>
                         // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract -- JSON may contain a null entry.
                         entry is not null && !string.IsNullOrWhiteSpace(entry.SnapshotName))
                     .OrderByDescending(static entry => entry.SavedAtUtc))
        {
            if (catalog.Find(entry.SnapshotName) is null)
            {
                catalog.Items.Add(entry);
            }
        }

        return catalog;
    }

    private void PreserveCorruptFile(Exception exception)
    {
        string backup = Path.Combine(
            Path.GetDirectoryName(_filePath) ?? string.Empty,
            "xgrid-slots.corrupt.json");
        try
        {
            File.Copy(_filePath, backup, overwrite: true);
        }
        catch (Exception copyException) when (copyException is IOException
                                                   or UnauthorizedAccessException
                                                   or NotSupportedException)
        {
            Log.Debug(copyException, "Could not preserve the corrupt save-state sidecar");
        }

        Log.Debug(exception, "Could not read the save-state sidecar");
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
            Log.Debug(exception, "Could not delete a temporary save-state sidecar");
        }
    }
}
