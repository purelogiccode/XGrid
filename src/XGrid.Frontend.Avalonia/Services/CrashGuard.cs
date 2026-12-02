using System;
using System.IO;
using System.Text.Json;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Tracks consecutive unclean core exits. A marker is written before each
/// launch and cleared on a clean stop; the next shell start counts a marker as
/// one crash and offers safe mode after two.
/// </summary>
public sealed class CrashGuard
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;

    /// <summary>Creates the guard under the per-user data folder.</summary>
    public CrashGuard()
        : this(SettingsStore.ResolveDirectory())
    {
    }

    /// <summary>Creates the guard under an explicit data folder (tests and tools).</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    internal CrashGuard(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "xemu", "xgrid-crash.json");
    }

    /// <summary>Gets the highest consecutive-crash count seen by this instance.</summary>
    public int ConsecutiveCrashes { get; private set; }

    /// <summary>Gets the launch summary recorded before the last crash.</summary>
    public string LastLaunchSummary { get; private set; } = string.Empty;

    /// <summary>
    /// Gets when the failed launch began, so the shell can pick the report that
    /// crash wrote and ignore older ones.
    /// </summary>
    public DateTimeOffset? LastFailureAtUtc { get; private set; }

    /// <summary>
    /// Reads the marker left by the previous shell. A marker with an active
    /// launch means the shell or core did not cleanly stop; that exit is counted
    /// once here.
    /// </summary>
    /// <returns>The updated consecutive-crash count.</returns>
    public int LoadStartupState()
    {
        CrashFile? file = Read();
        if (file is null)
        {
            ConsecutiveCrashes = 0;
            LastLaunchSummary = string.Empty;
            return 0;
        }

        if (file.LaunchInProgress)
        {
            // The marker still carries the launch time; a crash report is
            // newer than that, so it can be told apart from an older one.
            LastFailureAtUtc = file.UpdatedAtUtc;
            file.ConsecutiveCrashes++;
            file.LaunchInProgress = false;
            file.UpdatedAtUtc = DateTimeOffset.UtcNow;
            Write(file);
        }

        ConsecutiveCrashes = Math.Max(0, file.ConsecutiveCrashes);
        LastLaunchSummary = file.LastLaunchSummary ?? string.Empty;
        return ConsecutiveCrashes;
    }

    /// <summary>Writes the marker before a core launch.</summary>
    /// <param name="summary">Short description of the launch for the next start.</param>
    public void BeginLaunch(string summary)
    {
        CrashFile file = Read() ?? new CrashFile();
        file.LaunchInProgress = true;
        file.LastLaunchSummary = summary ?? string.Empty;
        file.UpdatedAtUtc = DateTimeOffset.UtcNow;
        Write(file);
    }

    /// <summary>Clears the marker and the consecutive-crash count after a clean stop.</summary>
    public void CompleteCleanStop()
    {
        CrashFile file = Read() ?? new CrashFile();
        file.LaunchInProgress = false;
        file.ConsecutiveCrashes = 0;
        file.UpdatedAtUtc = DateTimeOffset.UtcNow;
        Write(file);
    }

    /// <summary>Records an unexpected core exit and keeps the marker for the next start.</summary>
    /// <param name="summary">Short description of the failed launch.</param>
    public void RecordCrash(string summary)
    {
        CrashFile file = Read() ?? new CrashFile();
        file.LaunchInProgress = false;
        file.ConsecutiveCrashes++;
        file.LastLaunchSummary = summary ?? string.Empty;
        file.UpdatedAtUtc = DateTimeOffset.UtcNow;
        Write(file);
    }

    /// <summary>Cancels a launch marker without counting it as a crash or a clean run.</summary>
    public void AbortLaunch()
    {
        CrashFile? file = Read();
        if (file is null)
        {
            return;
        }

        file.LaunchInProgress = false;
        file.UpdatedAtUtc = DateTimeOffset.UtcNow;
        Write(file);
    }

    /// <summary>Clears the marker and count after the user chooses a normal start.</summary>
    public void Reset()
    {
        ConsecutiveCrashes = 0;
        LastLaunchSummary = string.Empty;
        TryDelete(_filePath);
        TryDelete(_filePath + ".tmp");
    }

    private CrashFile? Read()
    {
        if (!File.Exists(_filePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<CrashFile>(json, JsonOptions);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the crash marker");
            return null;
        }
    }

    private void Write(CrashFile file)
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (directory is null)
        {
            return;
        }

        string temporary = _filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(file, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not write the crash marker");
            TryDelete(temporary);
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
            Log.Debug(exception, "Could not delete the crash marker");
        }
    }

    private sealed class CrashFile
    {
        public int ConsecutiveCrashes { get; set; }

        public bool LaunchInProgress { get; set; }

        public string LastLaunchSummary { get; set; } = string.Empty;

        public DateTimeOffset UpdatedAtUtc { get; set; }
    }
}
