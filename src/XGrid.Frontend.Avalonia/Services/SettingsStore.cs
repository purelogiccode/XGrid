using System;
using System.IO;
using System.Text.Json;
using Serilog;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Loads and saves <see cref="EmulatorSettings"/> in the per-user app-data folder.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Initializes a store rooted at the platform application-data folder.</summary>
    public SettingsStore()
        : this(ResolveDirectory())
    {
    }

    /// <summary>Initializes a store rooted at an explicit folder (tests and tools).</summary>
    /// <param name="directoryPath">Folder that holds <c>settings.json</c>.</param>
    internal SettingsStore(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        DirectoryPath = directoryPath;
    }

    /// <summary>Resolves the per-user data folder (honors <c>XGRID_FRONTEND_DATA_DIR</c>).</summary>
    public static string ResolveDirectory()
    {
        string? overrideDirectory = Environment.GetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR");
        return string.IsNullOrWhiteSpace(overrideDirectory)
            ? DefaultDirectory()
            : overrideDirectory;
    }

    private static string DefaultDirectory()
    {
        if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "XGrid");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "XGrid");
    }

    /// <summary>Gets the settings folder.</summary>
    private string DirectoryPath { get; }

    /// <summary>Gets the settings file path.</summary>
    public string FilePath => Path.Combine(DirectoryPath, "settings.json");

    /// <summary>
    /// Gets a value indicating whether <c>settings.json</c> existed when
    /// <see cref="Load"/> ran. A missing file is a first run.
    /// </summary>
    public bool ExistedAtLoad { get; private set; }

    /// <summary>
    /// Gets the readable warning from the last <see cref="Load"/>, or null when
    /// the file was missing or loaded normally.
    /// </summary>
    public string? LastLoadProblem { get; private set; }

    /// <summary>Loads settings, returning defaults when the file is missing or unreadable.</summary>
    public EmulatorSettings Load()
    {
        LastLoadProblem = null;
        ExistedAtLoad = File.Exists(FilePath);
        if (!ExistedAtLoad)
        {
            return new EmulatorSettings();
        }

        try
        {
            string json = File.ReadAllText(FilePath);
            EmulatorSettings? settings = JsonSerializer.Deserialize<EmulatorSettings>(json, JsonOptions);
            if (settings is null)
            {
                return new EmulatorSettings();
            }

            int loadedVersion = settings.SchemaVersion <= 0 ? 1 : settings.SchemaVersion;
            if (loadedVersion > EmulatorSettings.CurrentSchemaVersion)
            {
                Log.Warning(
                    "The settings file uses schema {Version}, newer than {Current}; it was backed up: {Path}",
                    loadedVersion,
                    EmulatorSettings.CurrentSchemaVersion,
                    FilePath);
                BackupFile(".newer");
                LastLoadProblem =
                    $"The settings file uses a newer schema ({loadedVersion}). "
                    + "It was backed up as settings.json.newer; update XGrid to load it.";
                return new EmulatorSettings();
            }

            Migrate(settings, loadedVersion);
            settings.Normalize();
            return settings;
        }
        catch (JsonException exception)
        {
            Log.Warning(exception, "The settings file is not valid JSON; defaults are used: {Path}", FilePath);
            BackupFile(".bak");
            LastLoadProblem =
                "The settings file was not valid JSON; it was backed up as settings.json.bak and defaults are used.";
            return new EmulatorSettings();
        }
        catch (IOException exception)
        {
            Log.Warning(exception, "The settings file could not be read; defaults are used: {Path}", FilePath);
            LastLoadProblem = "The settings file could not be read; defaults are used.";
            return new EmulatorSettings();
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Warning(exception, "The settings file is not accessible; defaults are used: {Path}", FilePath);
            LastLoadProblem = "The settings file is not accessible; defaults are used.";
            return new EmulatorSettings();
        }
    }

    /// <summary>Writes settings to disk, creating the folder when needed.</summary>
    public void Save(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        Directory.CreateDirectory(DirectoryPath);
        string temporaryPath = FilePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));

        // Replace the live file only after the new body is on disk, so a crash
        // or a full disk cannot truncate the user's settings.
        File.Move(temporaryPath, FilePath, overwrite: true);
    }

    private static void Migrate(EmulatorSettings settings, int fromVersion)
    {
        // Schema 1 is the first explicit version. Files without a version are
        // treated as schema 1 and need no field changes; add one case per later
        // step here so an old file is never silently normalized as current.
        for (int version = fromVersion; version < EmulatorSettings.CurrentSchemaVersion; version++)
        {
            switch (version)
            {
                case 1:
                    // Add the version 1 to 2 migration when the schema changes.
                    break;
            }
        }

        settings.SchemaVersion = EmulatorSettings.CurrentSchemaVersion;
    }

    private void BackupFile(string suffix)
    {
        try
        {
            File.Move(FilePath, FilePath + suffix, overwrite: true);
        }
        catch (IOException exception)
        {
            Log.Debug(exception, "The unreadable settings file could not be backed up");
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Debug(exception, "The unreadable settings file could not be backed up");
        }
    }
}
