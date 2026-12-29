using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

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

    /// <summary>A newer verified release is available.</summary>
    Available,

    /// <summary>The user skipped the available version.</summary>
    Skipped,

    /// <summary>The manifest signature was invalid.</summary>
    Untrusted,

    /// <summary>The channel has no published manifest yet.</summary>
    NoManifest,

    /// <summary>The check failed for another reason.</summary>
    Failed,
}

/// <summary>The outcome of one update check.</summary>
public sealed record UpdateCheckResult
{
    /// <summary>Gets the check status.</summary>
    public UpdateCheckStatus Status { get; init; }

    /// <summary>Gets the verified manifest when one was fetched.</summary>
    public UpdateManifest? Manifest { get; init; }

    /// <summary>
    /// Gets the GitHub release result when the fallback ran because the
    /// channel has no signed manifest yet.
    /// </summary>
    public GitHubUpdateInfo? GitHubRelease { get; init; }

    /// <summary>Gets the persisted state after the check.</summary>
    public UpdateState State { get; init; } = new();

    /// <summary>Gets a readable status or failure message.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether a newer release is available.</summary>
    public bool UpdateAvailable => Status == UpdateCheckStatus.Available
                                   && (Manifest is not null || GitHubRelease is not null);
}

/// <summary>
/// Checks the signed release manifest, persists the last result and stages a
/// verified package. It never installs anything: installation is a separate,
/// explicit action.
/// </summary>
public sealed class UpdateService
{
    private const int MaxManifestBytes = UpdateManifestCodec.MaxManifestBytes;
    private const int MaxSignatureBytes = 16 * 1024;

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly DiagnosticsOptions _options;
    private readonly UpdateStateStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly HttpClient _client;
    private readonly HttpClient? _downloadClient;
    private readonly IReadOnlyList<string> _publicKeyPems;
    private readonly string _publicKeyFingerprint;
    private readonly Func<bool> _isOnline;
    private readonly Func<bool> _isMetered;

    static UpdateService()
    {
        Client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(
            GitHubUpdateChecker.Sanitize("XGrid"),
            GitHubUpdateChecker.Sanitize("update")));
    }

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
        string? publicKeyPem = null,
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
        _publicKeyPems = string.IsNullOrWhiteSpace(publicKeyPem)
            ? UpdateSigningKeys.PublicKeyPems
            : [publicKeyPem];
        _publicKeyFingerprint = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", _publicKeyPems))));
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

    /// <summary>Fetches and verifies the manifest for the configured channel.</summary>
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
            return Result(UpdateCheckStatus.Disabled, "Update checks are disabled.", null);
        }

        if (!manual && !State.IsCheckDue(now))
        {
            return Result(UpdateCheckStatus.NotDue, "The next automatic check is not due yet.", null);
        }

        if (!_isOnline())
        {
            return Result(UpdateCheckStatus.Offline, "The host is offline.", null);
        }

        if (!manual && _isMetered())
        {
            return Result(
                UpdateCheckStatus.Metered,
                "The connection is metered; the automatic check was skipped.",
                null);
        }

        UpdateChannel channel = UpdateChannels.TryParse(State.Channel, out UpdateChannel parsed)
            ? parsed
            : UpdateChannel.Stable;
        Uri manifestUrl = channel == UpdateChannel.Beta
            ? _options.BetaUpdateManifestUrl
            : _options.UpdateManifestUrl;
        Uri signatureUrl = _options.UpdateManifestSignatureUrl(channel);
        byte[] manifestBytes;
        try
        {
            (byte[]? body, bool found) = await DownloadLimitedAsync(
                    manifestUrl,
                    MaxManifestBytes,
                    client,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!found || body is null)
            {
                return await CheckGitHubFallbackAsync(
                        channel,
                        now,
                        client,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            manifestBytes = body;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                                          && IsExpected(exception))
        {
            Log.Debug(exception, "The update manifest download did not complete");
            return Record(
                UpdateCheckStatus.Failed,
                "The update manifest could not be downloaded: " + exception.Message,
                null,
                now);
        }

        string manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));
        if (string.Equals(State.RejectedManifestSha256, manifestSha256, StringComparison.Ordinal)
            && string.Equals(State.RejectedManifestKeySha256, _publicKeyFingerprint, StringComparison.Ordinal))
        {
            return Result(
                UpdateCheckStatus.Untrusted,
                "This manifest failed signature verification before and will not be retried.",
                null);
        }

        string signatureText;
        try
        {
            (byte[]? body, bool found) = await DownloadLimitedAsync(
                    signatureUrl,
                    MaxSignatureBytes,
                    client,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!found || body is null)
            {
                return Record(
                    UpdateCheckStatus.Failed,
                    "The update manifest has no detached signature.",
                    null,
                    now);
            }

            signatureText = Encoding.UTF8.GetString(body).Trim();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                                          && IsExpected(exception))
        {
            Log.Debug(exception, "The update manifest signature download did not complete");
            return Record(
                UpdateCheckStatus.Failed,
                "The update manifest signature could not be downloaded: " + exception.Message,
                null,
                now);
        }

        if (!UpdateManifestCodec.TryRead(
                manifestBytes,
                signatureText,
                _publicKeyPems,
                out UpdateManifest? manifest,
                out string error))
        {
            State = State with
            {
                RejectedManifestSha256 = manifestSha256,
                RejectedManifestKeySha256 = _publicKeyFingerprint,
                LastCheckUtc = now,
                LastResult = UpdateCheckResults.Untrusted,
                LastError = error,
            };
            _ = _store.Save(State);
            Log.Warning("The update manifest was rejected: {Error}", error);
            return Result(UpdateCheckStatus.Untrusted, error, null);
        }

        if (manifest!.Schema != UpdateManifest.CurrentSchema)
        {
            return Record(
                UpdateCheckStatus.Failed,
                "The update manifest schema is not supported.",
                manifest,
                now);
        }

        if (manifest.Channel != channel)
        {
            return Record(
                UpdateCheckStatus.Failed,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The manifest is for the {UpdateChannels.ToKey(manifest.Channel)} channel, not {UpdateChannels.ToKey(channel)}."),
                manifest,
                now);
        }

        if (!VersionComparison.IsNewer(manifest.Version, _options.Version))
        {
            return Record(
                UpdateCheckStatus.UpToDate,
                "XGrid " + _options.Version + " is current.",
                manifest,
                now);
        }

        if (!string.IsNullOrWhiteSpace(manifest.MinimumVersion)
            && VersionComparison.IsNewer(manifest.MinimumVersion, _options.Version))
        {
            return Record(
                UpdateCheckStatus.Failed,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"XGrid {manifest.Version} requires at least {manifest.MinimumVersion}; download it from the release page."),
                manifest,
                now);
        }

        if (string.Equals(State.SkippedVersion, manifest.Version, StringComparison.OrdinalIgnoreCase))
        {
            return Record(
                UpdateCheckStatus.Skipped,
                "XGrid " + manifest.Version + " is available but skipped.",
                manifest,
                now);
        }

        return Record(
            UpdateCheckStatus.Available,
            "XGrid " + manifest.Version + " is available.",
            manifest,
            now);
    }

    private async Task<UpdateCheckResult> CheckGitHubFallbackAsync(
        UpdateChannel channel,
        DateTimeOffset now,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        const string noManifest = "No signed update manifest is published for this channel.";
        if (channel != UpdateChannel.Stable)
        {
            return Record(UpdateCheckStatus.NoManifest, noManifest, null, now);
        }

        GitHubUpdateInfo? update = await GitHubUpdateChecker
            .CheckAsync(_options, client, cancellationToken)
            .ConfigureAwait(false);
        if (update is not { UpdateAvailable: true })
        {
            return Record(UpdateCheckStatus.NoManifest, noManifest, null, now);
        }

        string latestVersion = update.LatestVersion.TrimStart('v', 'V');
        if (string.Equals(State.SkippedVersion, latestVersion, StringComparison.OrdinalIgnoreCase))
        {
            return RecordGitHub(
                update,
                UpdateCheckStatus.Skipped,
                "XGrid " + latestVersion + " is available but skipped.",
                now);
        }

        return RecordGitHub(
            update,
            UpdateCheckStatus.Available,
            "XGrid " + latestVersion + " is available.",
            now);
    }

    /// <summary>Downloads and verifies one package from a manifest.</summary>
    /// <param name="manifest">The verified manifest.</param>
    /// <param name="rid">The runtime identifier to download for.</param>
    /// <param name="progress">Optional byte progress.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The download result; a verified path is also recorded as staged.</returns>
    public async Task<UpdateDownloadResult> DownloadAsync(
        UpdateManifest manifest,
        string rid,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        UpdateManifestAsset? asset = manifest.FindAsset(rid);
        if (asset is null)
        {
            return UpdateDownloadResult.Failure($"The release publishes no package for {rid}.");
        }

        if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out Uri? url)
            || !string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            return UpdateDownloadResult.Failure("The package URL is not HTTPS.");
        }

        string fileName = Path.GetFileName(url.AbsolutePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return UpdateDownloadResult.Failure("The package URL has no file name.");
        }

        string targetDirectory = GitHubUpdateDownloader.DefaultDownloadDirectory(manifest.Version);
        UpdateDownloadResult result = _downloadClient is null
            ? await GitHubUpdateDownloader.DownloadVerifiedAsync(
                    url,
                    fileName,
                    asset.Size,
                    asset.Sha256,
                    targetDirectory,
                    _options,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false)
            : await GitHubUpdateDownloader.DownloadVerifiedAsync(
                    url,
                    fileName,
                    asset.Size,
                    asset.Sha256,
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

        State = State with
        {
            LastResult = UpdateCheckResults.Available,
            LastError = null,
            AvailableVersion = manifest.Version,
            ReleaseNotesUrl = manifest.ReleaseNotesUrl,
            StagedVersion = manifest.Version,
            StagedPath = result.FilePath,
            StagedKind = UpdatePackageKinds.ToKey(asset.InstallerKind),
            StagedSha256 = result.Sha256,
            StagedSize = result.Bytes,
            InstallOnExit = false,
        };
        _ = _store.Save(State);
        return result;
    }

    /// <summary>
    /// Downloads and verifies a package from the GitHub release fallback used
    /// when a channel has no signed manifest yet.
    /// </summary>
    /// <param name="update">The GitHub release returned by the fallback check.</param>
    /// <param name="rid">The runtime identifier to download for.</param>
    /// <param name="progress">Optional byte progress.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The download result; a verified path is also recorded as staged.</returns>
    public async Task<UpdateDownloadResult> DownloadGitHubReleaseAsync(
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
        UpdateManifest? manifest,
        DateTimeOffset now)
    {
        bool success = status is UpdateCheckStatus.Available
            or UpdateCheckStatus.UpToDate
            or UpdateCheckStatus.Skipped;
        bool hasVersion = status is UpdateCheckStatus.Available
            or UpdateCheckStatus.Skipped;
        State = State with
        {
            LastCheckUtc = now,
            LastResult = ToKey(status),
            LastError = success ? null : message,
            AvailableVersion = hasVersion ? manifest?.Version : null,
            ReleaseNotesUrl = hasVersion ? manifest?.ReleaseNotesUrl : null,
        };
        _ = _store.Save(State);
        return Result(status, message, manifest);
    }

    private UpdateCheckResult RecordGitHub(
        GitHubUpdateInfo update,
        UpdateCheckStatus status,
        string message,
        DateTimeOffset now)
    {
        string version = update.LatestVersion.TrimStart('v', 'V');
        State = State with
        {
            LastCheckUtc = now,
            LastResult = ToKey(status),
            LastError = null,
            AvailableVersion = version,
            ReleaseNotesUrl = update.ReleaseUrl,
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

    private UpdateCheckResult Result(
        UpdateCheckStatus status,
        string message,
        UpdateManifest? manifest)
    {
        return new UpdateCheckResult
        {
            Status = status,
            Manifest = manifest,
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
            UpdateCheckStatus.Untrusted => UpdateCheckResults.Untrusted,
            UpdateCheckStatus.NoManifest => UpdateCheckResults.NoManifest,
            _ => UpdateCheckResults.Failed,
        };
    }

    private async Task<(byte[]? Body, bool Found)> DownloadLimitedAsync(
        Uri uri,
        int maximumBytes,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(
            GitHubUpdateChecker.Sanitize(_options.ApplicationName),
            GitHubUpdateChecker.Sanitize(_options.Version)));
        if (!string.IsNullOrWhiteSpace(_options.GitHubToken)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                _options.GitHubToken);
        }

        using HttpResponseMessage response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return (null, false);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HTTP {(int)response.StatusCode} for {uri}"),
                inner: null,
                response.StatusCode);
        }

        if (response.Content.Headers.ContentLength is { } length && length > maximumBytes)
        {
            throw new InvalidDataException("The document is larger than the accepted size.");
        }

        using Stream stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > maximumBytes)
            {
                throw new InvalidDataException("The document is larger than the accepted size.");
            }

            memory.Write(buffer, 0, read);
        }

        return (memory.ToArray(), true);
    }

    private static bool IsExpected(Exception exception)
    {
        return exception is HttpRequestException
            or IOException
            or InvalidDataException
            or TaskCanceledException
            or UnauthorizedAccessException;
    }
}
