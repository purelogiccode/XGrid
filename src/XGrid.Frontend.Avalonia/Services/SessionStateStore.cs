using System;
using System.IO;
using System.Text.Json;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Persists the compatibility sidecar for the automatic session snapshot. The
/// sidecar sits in the shell data folder because the snapshot itself lives in
/// the core's qcow2 store, which may be inside a hard-disk image.
/// </summary>
public sealed class SessionStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;

    /// <summary>Creates the store under the per-user data folder.</summary>
    public SessionStateStore()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates the store under an explicit data folder (tests and tools).</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    internal SessionStateStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "xemu", "xgrid-session.json");
    }

    /// <summary>Gets the sidecar path.</summary>
    public string FilePath => _filePath;

    /// <summary>Gets a value indicating whether a sidecar file exists.</summary>
    public bool Exists => File.Exists(_filePath);

    /// <summary>
    /// Writes metadata through a temporary file and rename. The rename is the
    /// commit point for a new session generation, so a failed write leaves the
    /// previous sidecar selecting the previous snapshot.
    /// </summary>
    /// <param name="metadata">Metadata to persist.</param>
    /// <returns>True when the sidecar was replaced.</returns>
    public bool Save(SessionStateMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        string? directory = Path.GetDirectoryName(_filePath);
        if (directory is null)
        {
            return false;
        }

        string temporary = _filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(metadata, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not save the session snapshot sidecar");
            TryDelete(temporary);
            return false;
        }
    }

    /// <summary>Reads the sidecar, returning false when it is absent or unreadable.</summary>
    /// <param name="metadata">Receives the metadata when it was read.</param>
    /// <returns>True when a compatible sidecar was read.</returns>
    public bool TryLoad(out SessionStateMetadata metadata)
    {
        metadata = null!;
        if (!File.Exists(_filePath))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            SessionStateMetadata? parsed = JsonSerializer.Deserialize<SessionStateMetadata>(json, JsonOptions);
            if (parsed is null || parsed.SchemaVersion > SessionStateMetadata.CurrentSchemaVersion)
            {
                return false;
            }

            metadata = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the session snapshot sidecar");
            return false;
        }
    }

    /// <summary>Deletes the sidecar when it exists.</summary>
    public void Delete()
    {
        TryDelete(_filePath);
        TryDelete(_filePath + ".tmp");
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
            Log.Debug(exception, "Could not delete the session snapshot sidecar");
        }
    }
}
