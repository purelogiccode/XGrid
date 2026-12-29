using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Diagnostics;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Text and actions shown by the update prompt: the running and available
/// versions, an explicit download with checksum verification, and the release
/// page for users who prefer to choose a package themselves.
/// </summary>
public sealed partial class UpdatePromptViewModel : ObservableObject
{
    private readonly GitHubUpdateInfo _update;
    private readonly DiagnosticsOptions _options;
    private readonly string? _runtimeIdentifier;
    private readonly GitHubReleaseAsset? _asset;
    private readonly UpdateManifest? _manifest;
    private readonly UpdateManifestAsset? _manifestAsset;
    private readonly UpdateService? _updateService;
    private readonly Func<UpdateApplyResult>? _installNow;
    private readonly Func<UpdateApplyResult>? _queueInstall;
    private CancellationTokenSource? _downloadCancellation;
    private bool _downloadCompleted;

    /// <summary>Creates the prompt with the product diagnostics defaults.</summary>
    /// <param name="update">The release information.</param>
    public UpdatePromptViewModel(GitHubUpdateInfo update)
        : this(update, DiagnosticsOptions.CreateDefault(RequireUpdate(update).CurrentVersion))
    {
    }

    private static GitHubUpdateInfo RequireUpdate(GitHubUpdateInfo update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return update;
    }

    /// <summary>Creates the prompt for one configured shell.</summary>
    /// <param name="update">The release information.</param>
    /// <param name="options">The diagnostics options that carry the optional token.</param>
    /// <param name="runtimeIdentifier">
    /// The release RID to download for; the running platform is used when omitted.
    /// </param>
    public UpdatePromptViewModel(
        GitHubUpdateInfo update,
        DiagnosticsOptions options,
        string? runtimeIdentifier = null)
        : this(update, options, runtimeIdentifier, null, null, null)
    {
    }

    /// <summary>Creates the prompt for a verified signed-manifest result.</summary>
    /// <param name="result">The check result that carries the verified manifest.</param>
    /// <param name="options">The diagnostics options that carry the optional token.</param>
    /// <param name="service">The updater used to download and verify the package.</param>
    /// <param name="runtimeIdentifier">
    /// The release RID to download for; the running platform is used when omitted.
    /// </param>
    /// <param name="installNow">Applies the verified package and restarts, or null when unavailable.</param>
    /// <param name="queueInstall">Queues the verified package for the next XGrid exit, or null when unavailable.</param>
    public UpdatePromptViewModel(
        UpdateCheckResult result,
        DiagnosticsOptions options,
        UpdateService service,
        string? runtimeIdentifier = null,
        Func<UpdateApplyResult>? installNow = null,
        Func<UpdateApplyResult>? queueInstall = null)
        : this(
            CreateReleaseInfo(result, options.Version),
            options,
            runtimeIdentifier,
            result.Manifest,
            null,
            service,
            installNow,
            queueInstall)
    {
    }

    private static GitHubUpdateInfo CreateReleaseInfo(UpdateCheckResult result, string currentVersion)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.GitHubRelease is not null)
        {
            return result.GitHubRelease with { CurrentVersion = currentVersion };
        }

        UpdateManifest manifest = RequireManifest(result);
        var assets = new System.Collections.Generic.List<GitHubReleaseAsset>();
        foreach (UpdateManifestAsset asset in manifest.Assets)
        {
            assets.Add(CreateAsset(asset));
        }

        return new GitHubUpdateInfo
        {
            CurrentVersion = currentVersion,
            LatestVersion = manifest.Version,
            ReleaseName = manifest.ReleaseNotesUrl is null
                ? "A signed release is published."
                : "Release notes: " + manifest.ReleaseNotesUrl,
            ReleaseUrl = manifest.ReleaseNotesUrl ?? new Uri(
                "https://github.com/purelogiccode/XGrid/releases",
                UriKind.Absolute),
            Assets = assets,
        };
    }

    private static UpdateManifest RequireManifest(UpdateCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Manifest
               ?? throw new ArgumentException("The check result has no verified manifest.", nameof(result));
    }

    private static GitHubReleaseAsset CreateAsset(UpdateManifestAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        Uri url = new(asset.Url, UriKind.Absolute);
        return new GitHubReleaseAsset
        {
            Name = Path.GetFileName(url.AbsolutePath),
            DownloadUrl = url,
            Size = asset.Size,
        };
    }

    private UpdatePromptViewModel(
        GitHubUpdateInfo update,
        DiagnosticsOptions options,
        string? runtimeIdentifier,
        UpdateManifest? manifest,
        UpdateManifestAsset? manifestAsset,
        UpdateService? service,
        Func<UpdateApplyResult>? installNow = null,
        Func<UpdateApplyResult>? queueInstall = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(options);
        _update = update;
        _options = options;
        _runtimeIdentifier = runtimeIdentifier ?? GitHubUpdateDownloader.SelectTargetRid();
        _manifest = manifest;
        _manifestAsset = manifestAsset
            ?? (manifest is null || _runtimeIdentifier is null
                ? null
                : manifest.FindAsset(_runtimeIdentifier));
        _updateService = service;
        _installNow = service is not null ? installNow : null;
        _queueInstall = service is not null ? queueInstall : null;
        _asset = _manifestAsset is null
            ? _runtimeIdentifier is null
                ? null
                : GitHubUpdateDownloader.SelectAsset(update, _runtimeIdentifier)
            : CreateAsset(_manifestAsset);
        string latestVersion = manifest?.Version ?? update.LatestVersion.TrimStart('v', 'V');
        if (service is not null
            && string.Equals(
                service.State.StagedVersion,
                latestVersion,
                StringComparison.OrdinalIgnoreCase)
            && service.State.StagedPath is { Length: > 0 } staged
            && File.Exists(staged))
        {
            DownloadedPath = staged;
            InstallOnExit = service.State.InstallOnExit;
        }

        CurrentVersion = "You are running v" + update.CurrentVersion.TrimStart('v', 'V') + ".";
        LatestVersion = "The latest release is " + update.LatestVersion + ".";
        ReleaseName = string.IsNullOrWhiteSpace(update.ReleaseName)
            ? "Open the project releases page to download the new build."
            : update.ReleaseName;
        Package = _asset is null
            ? "This release publishes no package for this platform."
            : _asset.Size > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"This release publishes {_asset.Name} ({_asset.Size / 1048576.0:0.0} MB).")
                : "This release publishes " + _asset.Name + ".";
        Status = _asset is null
            ? "Choose Open GitHub to pick a package from the release page."
            : _manifest is null
                ? "XGrid can download the package and verify its published SHA-256."
                : "XGrid downloads the package from the signed manifest and verifies its size and SHA-256.";
        if (DownloadedPath is not null)
        {
            Status = InstallOnExit
                ? "XGrid " + latestVersion + " will install automatically when XGrid exits."
                : "The verified package is already downloaded and ready to install.";
        }
    }


    /// <summary>Gets the heading.</summary>
    public string Heading { get; } = "A new version of XGrid is available";

    /// <summary>Gets the running-version line.</summary>
    public string CurrentVersion { get; }

    /// <summary>Gets the latest-release line.</summary>
    public string LatestVersion { get; }

    /// <summary>Gets the release title or download instruction.</summary>
    public string ReleaseName { get; }

    /// <summary>Gets the package the download action selects, or the fallback text.</summary>
    public string Package { get; }

    /// <summary>Gets a value indicating whether the release has a package for this platform.</summary>
    public bool HasPackage => _asset is not null;

    /// <summary>Gets a value indicating whether a failure message is shown.</summary>
    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>Gets a value indicating whether the download button is available.</summary>
    public bool CanDownload => _asset is not null && !IsBusy && DownloadedPath is null;

    /// <summary>Gets a value indicating whether the skip action is available.</summary>
    public bool CanSkip => _updateService is not null
                           && !IsBusy
                           && DownloadedPath is null;

    /// <summary>Gets a value indicating whether the verified file can be opened manually.</summary>
    public bool CanOpenDownload => !IsBusy && DownloadedPath is not null;

    /// <summary>Gets a value indicating whether the verified package can be installed now.</summary>
    public bool CanInstallNow => _installNow is not null && DownloadedPath is not null && !IsBusy;

    /// <summary>Gets a value indicating whether the verified package can be queued for the next exit.</summary>
    public bool CanQueueInstall => _queueInstall is not null
                                   && DownloadedPath is not null
                                   && !InstallOnExit
                                   && !IsBusy;

    /// <summary>Gets a value indicating whether Install now armed the detached helper.</summary>
    public bool InstallStarted { get; private set; }

    /// <summary>Gets a value indicating whether another action may start.</summary>
    public bool CanInteract => !IsBusy;

    /// <summary>Gets a value indicating whether the running download can be cancelled.</summary>
    public bool CanCancel => IsBusy;

    /// <summary>Gets the label for the action that opens the verified download.</summary>
    public string OpenLabel => Localizer.TranslateText(DownloadedPath is null
        ? "Open download"
        : GitHubUpdateDownloader.GetPackageKind(Path.GetFileName(DownloadedPath)) switch
        {
            UpdatePackageKind.Installer => "Run installer",
            UpdatePackageKind.DiskImage => "Open disk image",
            _ => "Show download folder",
        });

    /// <summary>Gets a value indicating whether the prompt has a verified download.</summary>
    public bool HasDownload => DownloadedPath is not null;

    /// <summary>Gets a value indicating whether a verified download is an archive or AppImage.</summary>
    public bool DownloadIsArchive => DownloadedPath is not null
        && GitHubUpdateDownloader.GetPackageKind(Path.GetFileName(DownloadedPath))
        is UpdatePackageKind.Archive or UpdatePackageKind.AppImage;

    /// <summary>Gets the label of the button that dismisses the prompt.</summary>
    public string DismissLabel => Localizer.TranslateText(HasDownload ? "Close" : "Later");

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string? _downloadedPath;

    /// <summary>Gets or sets a value indicating whether the staged package installs when XGrid exits.</summary>
    [ObservableProperty]
    private bool _installOnExit;

    /// <summary>Downloads the release package and verifies its published SHA-256.</summary>
    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (_asset is null || _runtimeIdentifier is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        Progress = 0;
        Status = "Starting the download of " + _asset.Name + "...";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        _downloadCancellation = cancellation;

        try
        {
            _downloadCompleted = false;
            var progress = new Progress<UpdateDownloadProgress>(value =>
            {
                if (_downloadCompleted)
                {
                    return;
                }

                Progress = value.Fraction;
                Status = value.TotalBytes > 0
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"Downloading {_asset.Name}... {value.BytesReceived / 1048576.0:0.0} of {value.TotalBytes / 1048576.0:0.0} MB")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"Downloading {_asset.Name}... {value.BytesReceived / 1048576.0:0.0} MB");
            });

            UpdateDownloadResult result;
            if (_manifest is not null && _manifestAsset is not null && _updateService is not null)
            {
                result = await _updateService
                    .DownloadAsync(
                        _manifest,
                        _runtimeIdentifier,
                        progress,
                        cancellation.Token)
                    .ConfigureAwait(true);
            }
            else if (_manifest is null && _updateService is not null)
            {
                result = await _updateService
                    .DownloadGitHubReleaseAsync(
                        _update,
                        _runtimeIdentifier,
                        progress,
                        cancellation.Token)
                    .ConfigureAwait(true);
            }
            else
            {
                result = await GitHubUpdateDownloader
                    .DownloadAsync(
                        _update,
                        _runtimeIdentifier,
                        GitHubUpdateDownloader.DefaultDownloadDirectory(_update),
                        _options,
                        progress,
                        cancellation.Token)
                    .ConfigureAwait(true);
            }
            _downloadCompleted = true;

            if (!result.Succeeded)
            {
                Error = result.Error;
                Status = "The download did not finish.";
                return;
            }

            DownloadedPath = result.FilePath;
            Progress = 1;
            InstallOnExit = false;
            Status = string.Create(
                CultureInfo.InvariantCulture,
                $"{Path.GetFileName(result.FilePath)} downloaded ({result.Bytes / 1048576.0:0.0} MB) and verified against the published SHA-256 {result.Sha256[..12]}...");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Status = "The download was cancelled.";
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "The update download did not complete");
            Error = "The download failed: " + exception.Message;
            Status = "The download did not finish.";
        }
        finally
        {
            _downloadCancellation = null;
            IsBusy = false;
        }
    }

    /// <summary>Cancels the running download.</summary>
    [RelayCommand]
    private void CancelDownload()
    {
        try
        {
            _downloadCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The download completed between the click and the call.
        }
    }

    /// <summary>Installs the verified package through the staged helper and restarts XGrid.</summary>
    [RelayCommand]
    private void InstallNow()
    {
        if (_installNow is null || !CanInstallNow)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        try
        {
            UpdateApplyResult result = _installNow();
            if (!result.Succeeded)
            {
                Error = result.Message;
                Status = "The update could not be installed.";
                return;
            }

            InstallOnExit = false;
            InstallStarted = true;
            Status = result.Message;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            Error = "The update could not be installed: " + exception.Message;
            Status = "The update could not be installed.";
            Log.Warning(exception, "The staged update could not be installed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Queues the verified package to install after XGrid exits.</summary>
    [RelayCommand]
    private void QueueInstall()
    {
        if (_queueInstall is null || !CanQueueInstall)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        try
        {
            UpdateApplyResult result = _queueInstall();
            if (!result.Succeeded)
            {
                Error = result.Message;
                Status = "The update could not be scheduled.";
                return;
            }

            InstallOnExit = true;
            Status = result.Message;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            Error = "The update could not be scheduled: " + exception.Message;
            Status = "The update could not be scheduled.";
            Log.Warning(exception, "The staged update could not be scheduled");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Skips the available version until a newer release is published.</summary>
    [RelayCommand]
    private void SkipVersion()
    {
        if (_updateService is null)
        {
            return;
        }

        string version = _manifest?.Version ?? _update.LatestVersion.TrimStart('v', 'V');
        _updateService.SkipVersion(version);
        Status = "XGrid " + version + " will be skipped until a newer release is published.";
        OnPropertyChanged(nameof(CanSkip));
    }

    partial void OnErrorChanged(string? value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasError));
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanSkip));
        OnPropertyChanged(nameof(CanOpenDownload));
        OnPropertyChanged(nameof(CanInstallNow));
        OnPropertyChanged(nameof(CanQueueInstall));
    }

    partial void OnInstallOnExitChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(CanQueueInstall));
    }

    partial void OnDownloadedPathChanged(string? value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasDownload));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanOpenDownload));
        OnPropertyChanged(nameof(CanInstallNow));
        OnPropertyChanged(nameof(CanQueueInstall));
        OnPropertyChanged(nameof(OpenLabel));
        OnPropertyChanged(nameof(DismissLabel));
        OnPropertyChanged(nameof(DownloadIsArchive));
    }
}
