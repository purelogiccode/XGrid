using System;
using System.IO;
using System.Text.Json;
using Serilog;

namespace XGrid.Diagnostics;

/// <summary>
/// Persisted update preferences and the result of the last check. The shell and
/// the CLI share this file so both follow the same channel and skip choice.
/// </summary>
public sealed record UpdateState
{
    /// <summary>The schema version written by this build.</summary>
    public const int CurrentSchema = 1;

    /// <summary>The default interval between automatic checks.</summary>
    public const int DefaultCheckIntervalHours = 24;

    /// <summary>The shortest accepted check interval.</summary>
    public const int MinCheckIntervalHours = 1;

    /// <summary>The longest accepted check interval.</summary>
    public const int MaxCheckIntervalHours = 168;

    /// <summary>Gets the state schema version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchema;

    /// <summary>Gets the selected release channel key.</summary>
    public string Channel { get; init; } = UpdateChannels.Stable;

    /// <summary>Gets a value indicating whether the shell checks automatically at startup.</summary>
    public bool CheckOnStartup { get; init; } = true;

    /// <summary>Gets a value indicating whether a verified package downloads without asking.</summary>
    public bool DownloadAutomatically { get; init; } = true;

    /// <summary>Gets a value indicating whether a staged package installs without asking.</summary>
    public bool InstallAutomatically { get; init; }

    /// <summary>Gets the minimum hours between automatic checks.</summary>
    public int CheckIntervalHours { get; init; } = DefaultCheckIntervalHours;

    /// <summary>Gets the version the user asked to skip, when one is set.</summary>
    public string? SkippedVersion { get; init; }

    /// <summary>Gets when the last successful check completed.</summary>
    public DateTimeOffset? LastCheckUtc { get; init; }

    /// <summary>Gets the last check result key.</summary>
    public string? LastResult { get; init; }

    /// <summary>Gets the last check failure, when the result was a failure.</summary>
    public string? LastError { get; init; }

    /// <summary>Gets the version the last check found, when one was available.</summary>
    public string? AvailableVersion { get; init; }

    /// <summary>Gets the release-notes page for the available version.</summary>
    public Uri? ReleaseNotesUrl { get; init; }

    /// <summary>Gets the version of the verified package waiting to install.</summary>
    public string? StagedVersion { get; init; }

    /// <summary>Gets the verified package path waiting to install.</summary>
    public string? StagedPath { get; init; }

    /// <summary>Gets the staged package kind key.</summary>
    public string? StagedKind { get; init; }

    /// <summary>
    /// Gets the SHA-256 of a manifest that failed signature verification. The
    /// updater refuses the same bytes again instead of retrying an untrusted
    /// document.
    /// </summary>
    public string? RejectedManifestSha256 { get; init; }

    /// <summary>
    /// Gets the SHA-256 of the embedded public key that rejected the manifest.
    /// A cached rejection is ignored after the update key is rotated.
    /// </summary>
    public string? RejectedManifestKeySha256 { get; init; }

    /// <summary>Returns a state with every value inside its accepted range.</summary>
    /// <returns>The normalized state.</returns>
    public UpdateState Normalize()
    {
        string channel = UpdateChannels.TryParse(Channel, out UpdateChannel parsed)
            ? UpdateChannels.ToKey(parsed)
            : UpdateChannels.Stable;
        string? stagedVersion = Clean(StagedVersion);
        string? stagedPath = Clean(StagedPath);
        string? stagedKind = Clean(StagedKind);
        if (stagedVersion is null || stagedPath is null || stagedKind is null)
        {
            stagedVersion = null;
            stagedPath = null;
            stagedKind = null;
        }

        return this with
        {
            SchemaVersion = CurrentSchema,
            Channel = channel,
            CheckIntervalHours = Math.Clamp(
                CheckIntervalHours,
                MinCheckIntervalHours,
                MaxCheckIntervalHours),
            SkippedVersion = Clean(SkippedVersion),
            LastResult = Clean(LastResult),
            LastError = Clean(LastError),
            AvailableVersion = Clean(AvailableVersion),
            StagedVersion = stagedVersion,
            StagedPath = stagedPath,
            StagedKind = stagedKind,
            RejectedManifestSha256 = Clean(RejectedManifestSha256)?.ToLowerInvariant(),
            RejectedManifestKeySha256 = Clean(RejectedManifestKeySha256)?.ToLowerInvariant(),
        };
    }

    /// <summary>Returns whether an automatic startup check is due.</summary>
    /// <param name="now">The current UTC time.</param>
    /// <returns><see langword="true"/> when the check should run.</returns>
    public bool IsCheckDue(DateTimeOffset now)
    {
        if (!CheckOnStartup)
        {
            return false;
        }

        if (LastCheckUtc is null)
        {
            return true;
        }

        int hours = Math.Clamp(CheckIntervalHours, MinCheckIntervalHours, MaxCheckIntervalHours);
        return now - LastCheckUtc.Value >= TimeSpan.FromHours(hours);
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

/// <summary>Reads and atomically writes <see cref="UpdateState"/>.</summary>
public sealed class UpdateStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Creates a store at the per-user update folder.</summary>
    public UpdateStateStore()
        : this(DefaultFilePath)
    {
    }

    /// <summary>Creates a store at an explicit path (tests and tools).</summary>
    /// <param name="filePath">The state file path.</param>
    public UpdateStateStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
    }

    /// <summary>Gets the default state file under the per-user local application data folder.</summary>
    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "XGrid",
        "updates",
        "update-state.json");

    /// <summary>Gets the state file path.</summary>
    public string FilePath { get; }

    /// <summary>
    /// Gets a value indicating whether the store is read-only after a
    /// transient read failure. Saving is suppressed so an empty state cannot
    /// replace an intact file.
    /// </summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>Loads the state, returning defaults when the file is missing or unreadable.</summary>
    /// <returns>The normalized state.</returns>
    public UpdateState Load()
    {
        IsReadOnly = false;
        if (!File.Exists(FilePath))
        {
            return new UpdateState();
        }

        try
        {
            string json = File.ReadAllText(FilePath);
            UpdateState? state = JsonSerializer.Deserialize<UpdateState>(json, JsonOptions);
            if (state is null)
            {
                Log.Warning("The update state was empty; backing it up and using defaults");
                TryBackup();
                return new UpdateState();
            }

            return state.Normalize();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException)
        {
            IsReadOnly = true;
            Log.Warning(
                exception,
                "The update state could not be read; saving is disabled for this run to protect it");
            return new UpdateState();
        }
        catch (Exception exception) when (exception is JsonException
                                              or NotSupportedException
                                              or InvalidOperationException)
        {
            Log.Warning(exception, "The update state could not be read; using defaults");
            TryBackup();
            return new UpdateState();
        }
    }

    /// <summary>Writes the state through a temporary file and an atomic rename.</summary>
    /// <param name="state">The state to persist.</param>
    /// <returns><see langword="true"/> when the state was written.</returns>
    public bool Save(UpdateState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsReadOnly)
        {
            Log.Warning(
                "The update state is read-only after a load failure; saving was skipped: {Path}",
                FilePath);
            return false;
        }

        string temporary = FilePath + ".tmp";
        try
        {
            string? directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                _ = Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temporary, JsonSerializer.Serialize(state.Normalize(), JsonOptions));
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Warning(exception, "The update state could not be saved to {Path}", FilePath);
            TryDelete(temporary);
            return false;
        }
    }

    private void TryBackup()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                File.Move(FilePath, FilePath + ".bad", overwrite: true);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not back up the unreadable update state");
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
            Log.Debug(exception, "Could not remove the temporary update state");
        }
    }
}

/// <summary>Maps check result keys to stable persisted strings.</summary>
public static class UpdateCheckResults
{
    /// <summary>Checks are disabled by the environment.</summary>
    public const string Disabled = "disabled";

    /// <summary>The periodic check is not due yet.</summary>
    public const string NotDue = "not-due";

    /// <summary>The host is offline.</summary>
    public const string Offline = "offline";

    /// <summary>The host reports a metered connection.</summary>
    public const string Metered = "metered";

    /// <summary>The running version is current.</summary>
    public const string UpToDate = "up-to-date";

    /// <summary>A newer, verified release is available.</summary>
    public const string Available = "available";

    /// <summary>The user skipped the available version.</summary>
    public const string Skipped = "skipped";

    /// <summary>The manifest signature was invalid.</summary>
    public const string Untrusted = "untrusted";

    /// <summary>No update manifest is published for the channel.</summary>
    public const string NoManifest = "no-manifest";

    /// <summary>The check failed for another reason.</summary>
    public const string Failed = "failed";
}
