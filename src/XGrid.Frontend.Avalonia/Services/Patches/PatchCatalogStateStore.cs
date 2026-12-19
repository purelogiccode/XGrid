using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>
/// Persists enabled patch-catalog entries and the previous per-title override
/// needed to undo each activation.
/// </summary>
internal sealed class PatchCatalogStateStore
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private bool _readOnly;

    /// <summary>Creates the state store under a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public PatchCatalogStateStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "xemu", "xgrid-patch-catalog.json");
    }

    /// <summary>Gets the sidecar path.</summary>
    public string FilePath => _filePath;

    /// <summary>Loads enabled catalog entries; a missing file is empty.</summary>
    /// <param name="problem">Receives a readable warning, or an empty string.</param>
    /// <returns>The loaded state, never null.</returns>
    [SuppressMessage("ReSharper", "ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract", Justification = "A hand-edited sidecar can contain null collections despite the model contract.")]
    public PatchCatalogState Load(out string problem)
    {
        problem = string.Empty;
        lock (_gate)
        {
            _readOnly = false;
            if (!File.Exists(_filePath))
            {
                return new PatchCatalogState();
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                PatchCatalogState? parsed = JsonSerializer.Deserialize<PatchCatalogState>(json, JsonOptions);
                if (parsed is null)
                {
                    return new PatchCatalogState();
                }

                if (parsed.SchemaVersion > CurrentSchemaVersion)
                {
                    _readOnly = true;
                    problem = "The patch catalog state uses a newer schema; changes are disabled.";
                    return new PatchCatalogState();
                }

                var normalized = new PatchCatalogState();
                if (parsed.Entries is not null)
                {
                    foreach (KeyValuePair<string, PatchCatalogAppliedEntry> pair in parsed.Entries)
                    {
                        if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
                        {
                            continue;
                        }

                        PatchCatalogAppliedEntry record = pair.Value;
                        record.EntryKey = pair.Key;
                        normalized.Entries[pair.Key] = record;
                    }
                }

                return normalized;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _readOnly = true;
                problem = "The patch catalog state could not be read; enabled catalog entries were not applied.";
                Log.Debug(exception, "Could not read the patch catalog state");
                return new PatchCatalogState();
            }
            catch (Exception exception) when (exception is JsonException
                                                  or NotSupportedException
                                                  or InvalidOperationException)
            {
                problem = "The patch catalog state is malformed and was ignored.";
                Log.Debug(exception, "Ignoring a corrupt patch catalog state sidecar");
                return new PatchCatalogState();
            }
        }
    }

    /// <summary>Saves the state atomically, creating its folder when needed.</summary>
    /// <param name="state">State to persist.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the sidecar was replaced.</returns>
    public bool TrySave(PatchCatalogState state, out string problem)
    {
        ArgumentNullException.ThrowIfNull(state);
        problem = string.Empty;
        lock (_gate)
        {
            if (_readOnly)
            {
                problem = "The patch catalog state is read-only after a load failure; the existing file was kept.";
                return false;
            }

            state.SchemaVersion = CurrentSchemaVersion;
            string? directory = Path.GetDirectoryName(_filePath);
            if (directory is null)
            {
                problem = "The patch catalog state path has no directory.";
                return false;
            }

            string temporary = _filePath + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonOptions));
                File.Move(temporary, _filePath, overwrite: true);
                return true;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                problem = "The patch catalog state could not be written: " + exception.Message;
                Log.Debug(exception, "Could not write the patch catalog state");
                TryDelete(temporary);
                return false;
            }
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
            Log.Debug(exception, "Could not delete a temporary patch catalog state file");
        }
    }

}
