using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace XGrid.Diagnostics;

/// <summary>The result of one update check.</summary>
public enum UpdateCheckStatus
{
    /// <summary>Update checks are disabled.</summary>
    Disabled,

    /// <summary>The periodic check is not due yet.</summary>
    NotDue,

    /// <summary>The host has no network connection.</summary>
    Offline,

    /// <summary>The host reports a metered connection.</summary>
    Metered,

    /// <summary>The running version is current.</summary>
    UpToDate,

    /// <summary>A newer release is available.</summary>
    Available,

    /// <summary>The user skipped the available version.</summary>
    Skipped,

    /// <summary>The check failed for another reason.</summary>
    Failed,
}

/// <summary>The outcome of one update check.</summary>
public sealed record UpdateCheckResult
{
    /// <summary>Gets the check status.</summary>
    public UpdateCheckStatus Status { get; init; }

    /// <summary>Gets the GitHub release found by the check, when one was returned.</summary>
    public GitHubUpdateInfo? GitHubRelease { get; init; }

    /// <summary>Gets the persisted state after the check.</summary>
    public UpdateState State { get; init; } = new();

    /// <summary>Gets a readable status or failure message.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether a newer release is available.</summary>
    public bool UpdateAvailable => Status == UpdateCheckStatus.Available
                                   && GitHubRelease is not null;
}

/// <summary>
/// Checks the latest GitHub release for the selected channel, persists the
/// result and stages a checksum-verified package. It never installs anything:
/// installation is a separate, explicit action.
/// </summary>
public sealed class UpdateService
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(8),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
    };

    private readonly DiagnosticsOptions _options;
    private readonly UpdateStateStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly HttpClient _client;
    private readonly HttpClient? _downloadClient;
    private readonly Func<bool> _isOnline;
    private readonly Func<bool> _isMetered;

    /// <summary>Creates the updater with the product defaults.</summary>
    /// <param name="options">The diagnostics options that carry the repository and token.</param>
    /// <param name="store">The state store; the per-user store is used when omitted.</param>
    /// <param name="timeProvider">The clock; the system clock is used when omitted.</param>
    public UpdateService(
        DiagnosticsOptions options,
        UpdateStateStore? store = null,
        TimeProvider? timeProvider = null)
        : this(options, store ?? new UpdateStateStore(), timeProvider ?? TimeProvider.System, Client)
    {
    }

    internal UpdateService(
        DiagnosticsOptions options,
        UpdateStateStore store,
        TimeProvider timeProvider,
        HttpClient client,
        Func<bool>? isOnline = null,
        Func<bool>? isMetered = null,
        HttpClient? downloadClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(client);
        _options = options;
        _store = store;
        _timeProvider = timeProvider;
        _client = client;
        _downloadClient = downloadClient;
        _isOnline = isOnline ?? UpdateNetworkStatus.IsOnline;
        _isMetered = isMetered ?? UpdateNetworkStatus.IsMetered;
        State = store.Load();
    }

    /// <summary>Gets the persisted update state.</summary>
    public UpdateState State { get; private set; }

    /// <summary>Reloads the persisted update state.</summary>
    /// <returns>The state that is now current.</returns>
    public UpdateState ReloadState()
    {
        State = _store.Load();
        return State;
    }

    /// <summary>Returns whether an automatic startup check is due.</summary>
    /// <param name="now">The current UTC time.</param>
    /// <returns><see langword="true"/> when the check should run.</returns>
    public bool IsCheckDue(DateTimeOffset now)
    {
        return _options.UpdateChecksEnabled && State.IsCheckDue(now);
    }

    /// <summary>Applies a preference change and persists it.</summary>
    /// <param name="mutate">The change to apply.</param>
    /// <returns>The saved state.</returns>
    public UpdateState UpdatePreferences(Func<UpdateState, UpdateState> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        State = mutate(State).Normalize();
        _ = _store.Save(State);
        return State;
    }

    /// <summary>Skips the given version until another version is published.</summary>
    /// <param name="version">The version to skip.</param>
    public void SkipVersion(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        State = State with
        {
            SkippedVersion = version.TrimStart('v', 'V'),
            LastResult = UpdateCheckResults.Skipped,
        };
        _ = _store.Save(State);
    }

    /// <summary>Checks GitHub for a newer release on the configured channel.</summary>
    /// <param name="manual">Whether the user asked for the check.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The check result; inspect <see cref="UpdateCheckResult.Status"/>.</returns>
    public Task<UpdateCheckResult> CheckAsync(bool manual, CancellationToken cancellationToken = default)
    {
        return CheckAsync(manual, _client, cancellationToken);
    }

    internal async Task<UpdateCheckResult> CheckAsync(
        bool manual,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        State = _store.Load();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (!_options.UpdateChecksEnabled)
        {
            return Result(UpdateCheckStatus.Disabled, "Update checks are disabled.");
        }

        if (!manual && !State.IsCheckDue(now))
        {
            return Result(UpdateCheckStatus.NotDue, "The next automatic check is not due yet.");
        }

        if (!_isOnline())
        {
            return Result(UpdateCheckStatus.Offline, "The host is offline.");
        }

        if (!manual && _isMetered())
        {
            return Result(
                UpdateCheckStatus.Metered,
                "The connection is metered; the automatic check was skipped.");
        }

        UpdateChannel channel = UpdateChannels.TryParse(State.Channel, out UpdateChannel parsed)
            ? parsed
            : UpdateChannel.Stable;
        GitHubUpdateInfo? update = await GitHubUpdateChecker
            .CheckAsync(_options, channel, client, cancellationToken)
            .ConfigureAwait(false);
        if (update is null)
        {
            return Record(
                UpdateCheckStatus.Failed,
                "The GitHub release check did not complete.",
                null,
                now);
        }

        if (!update.UpdateAvailable)
        {
            return Record(
                UpdateCheckStatus.UpToDate,
                "XGrid " + _options.Version + " is current.",
                update,
                now);
        }

        string latestVersion = update.LatestVersion.TrimStart('v', 'V');
        if (string.Equals(State.SkippedVersion, latestVersion, StringComparison.OrdinalIgnoreCase))
        {
            return Record(
                UpdateCheckStatus.Skipped,
                "XGrid " + latestVersion + " is available but skipped.",
                update,
                now);
        }

        return Record(
            UpdateCheckStatus.Available,
            "XGrid " + latestVersion + " is available.",
            update,
            now);
    }

    /// <summary>Downloads and verifies one package from a release.</summary>
    /// <param name="update">The GitHub release returned by a check.</param>
    /// <param name="rid">The runtime identifier to download for.</param>
    /// <param name="progress">Optional byte progress.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The download result; a verified path is also recorded as staged.</returns>
    public async Task<UpdateDownloadResult> DownloadAsync(
        GitHubUpdateInfo update,
        string rid,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);
        string targetDirectory = GitHubUpdateDownloader.DefaultDownloadDirectory(update);
        UpdateDownloadResult result = _downloadClient is null
            ? await GitHubUpdateDownloader.DownloadAsync(
                    update,
                    rid,
                    targetDirectory,
                    _options,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false)
            : await GitHubUpdateDownloader.DownloadAsync(
                    update,
                    rid,
                    targetDirectory,
                    _options,
                    _downloadClient,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            State = State with
            {
                LastResult = UpdateCheckResults.Failed,
                LastError = result.Error,
            };
            _ = _store.Save(State);
            return result;
        }

        string version = update.LatestVersion.TrimStart('v', 'V');
        UpdatePackageKind kind = GitHubUpdateDownloader.GetPackageKind(
            Path.GetFileName(result.FilePath));
        State = State with
        {
            LastResult = UpdateCheckResults.Available,
            LastError = null,
            AvailableVersion = version,
            ReleaseNotesUrl = update.ReleaseUrl,
            StagedVersion = version,
            StagedPath = result.FilePath,
            StagedKind = UpdatePackageKinds.ToKey(kind),
            StagedSha256 = result.Sha256,
            StagedSize = result.Bytes,
            InstallOnExit = false,
        };
        _ = _store.Save(State);
        return result;
    }

    /// <summary>Clears the staged package after it was installed or rejected.</summary>
    public void ClearStagedPackage()
    {
        State = State with
        {
            StagedVersion = null,
            StagedPath = null,
            StagedKind = null,
            StagedSha256 = null,
            StagedSize = null,
            InstallOnExit = false,
        };
        _ = _store.Save(State);
    }

    private UpdateCheckResult Record(
        UpdateCheckStatus status,
        string message,
        GitHubUpdateInfo? update,
        DateTimeOffset now)
    {
        bool success = status is UpdateCheckStatus.Available
            or UpdateCheckStatus.UpToDate
            or UpdateCheckStatus.Skipped;
        bool hasVersion = status is UpdateCheckStatus.Available
            or UpdateCheckStatus.Skipped;
        string? version = hasVersion && update is not null
            ? update.LatestVersion.TrimStart('v', 'V')
            : null;
        State = State with
        {
            LastCheckUtc = now,
            LastResult = ToKey(status),
            LastError = success ? null : message,
            AvailableVersion = version,
            ReleaseNotesUrl = hasVersion ? update?.ReleaseUrl : null,
        };
        _ = _store.Save(State);
        return new UpdateCheckResult
        {
            Status = status,
            GitHubRelease = update,
            State = State,
            Message = message,
        };
    }

    private UpdateCheckResult Result(UpdateCheckStatus status, string message)
    {
        return new UpdateCheckResult
        {
            Status = status,
            State = State,
            Message = message,
        };
    }

    private static string ToKey(UpdateCheckStatus status)
    {
        return status switch
        {
            UpdateCheckStatus.Disabled => UpdateCheckResults.Disabled,
            UpdateCheckStatus.NotDue => UpdateCheckResults.NotDue,
            UpdateCheckStatus.Offline => UpdateCheckResults.Offline,
            UpdateCheckStatus.Metered => UpdateCheckResults.Metered,
            UpdateCheckStatus.UpToDate => UpdateCheckResults.UpToDate,
            UpdateCheckStatus.Available => UpdateCheckResults.Available,
            UpdateCheckStatus.Skipped => UpdateCheckResults.Skipped,
            _ => UpdateCheckResults.Failed,
        };
    }
}
