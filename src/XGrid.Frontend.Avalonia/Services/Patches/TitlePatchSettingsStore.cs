using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>
/// Persists the per-patch enable toggles in <c>xemu/xgrid-patches.json</c>.
/// The patch JSON keeps its optional <c>enabled</c> default; this sidecar is a
/// keyed override so toggling never rewrites a user's patch file and a toggle
/// survives editing the patch body.
/// </summary>
internal sealed class TitlePatchSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private bool _readOnly;

    /// <summary>Creates the store under a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public TitlePatchSettingsStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "xemu", "xgrid-patches.json");
    }

    /// <summary>Gets the sidecar path.</summary>
    public string FilePath => _filePath;

    /// <summary>Gets the saved override for a patch file, or null when it has none.</summary>
    /// <param name="fileName">Bare patch file name.</param>
    public bool? IsEnabled(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        lock (_gate)
        {
            PatchSettings settings = LoadLocked();
            return settings.Enabled is not null
                   && settings.Enabled.TryGetValue(fileName, out bool enabled)
                ? enabled
                : null;
        }
    }

    /// <summary>Gets the effective enabled state for a patch.</summary>
    /// <param name="patch">Loaded patch.</param>
    public bool IsEnabled(TitlePatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return IsEnabled(patch.EffectiveSettingsKey) ?? patch.Enabled;
    }

    /// <summary>Saves an enable override for one patch file.</summary>
    /// <param name="fileName">Bare patch file name.</param>
    /// <param name="enabled">Effective enabled state.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the sidecar was replaced.</returns>
    public bool SetEnabled(string fileName, bool enabled, out string problem)
    {
        problem = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            problem = "The patch file name is empty.";
            return false;
        }

        lock (_gate)
        {
            PatchSettings settings = LoadLocked();
            settings.Enabled ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            settings.Enabled[fileName] = enabled;
            return SaveLocked(settings, out problem);
        }
    }

    /// <summary>Removes the override for a patch file.</summary>
    /// <param name="fileName">Bare patch file name.</param>
    /// <returns>True when an override was removed and the sidecar rewritten.</returns>
    public bool Clear(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        lock (_gate)
        {
            PatchSettings settings = LoadLocked();
            if (settings.Enabled is null || !settings.Enabled.Remove(fileName))
            {
                return false;
            }

            return SaveLocked(settings, out _);
        }
    }

    private PatchSettings LoadLocked()
    {
        _readOnly = false;
        if (!File.Exists(_filePath))
        {
            return new PatchSettings();
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            PatchSettings? parsed = JsonSerializer.Deserialize<PatchSettings>(json, JsonOptions);
            if (parsed is null)
            {
                return new PatchSettings();
            }

            if (parsed.SchemaVersion > PatchSettings.CurrentSchemaVersion)
            {
                _readOnly = true;
                return new PatchSettings();
            }

            var normalized = new PatchSettings();
            if (parsed.Enabled is not null)
            {
                foreach (KeyValuePair<string, bool> pair in parsed.Enabled)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Key))
                    {
                        normalized.Enabled![pair.Key] = pair.Value;
                    }
                }
            }

            return normalized;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException)
        {
            Log.Debug(exception, "Could not read the patch toggle sidecar");
            _readOnly = true;
            return new PatchSettings();
        }
        catch (Exception exception) when (exception is JsonException
                                              or NotSupportedException
                                              or InvalidOperationException)
        {
            // A malformed sidecar is ignored; the patch file's own enabled
            // default applies and the next toggle replaces the corrupt file.
            Log.Debug(exception, "Ignoring a corrupt patch toggle sidecar");
            return new PatchSettings();
        }
    }

    private bool SaveLocked(PatchSettings settings, out string problem)
    {
        problem = string.Empty;
        if (_readOnly)
        {
            problem = "The patch toggle sidecar is read-only after a load failure; the existing file was kept.";
            return false;
        }

        settings.SchemaVersion = PatchSettings.CurrentSchemaVersion;
        string? directory = Path.GetDirectoryName(_filePath);
        if (directory is null)
        {
            problem = "The patch toggle sidecar path has no directory.";
            return false;
        }

        string temporary = _filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            problem = "The patch toggle sidecar could not be written: " + exception.Message;
            Log.Debug(exception, "Could not write the patch toggle sidecar");
            TryDelete(temporary);
            return false;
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
            Log.Debug(exception, "Could not delete a temporary patch toggle sidecar");
        }
    }

    private sealed class PatchSettings
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        public Dictionary<string, bool>? Enabled { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }
}
