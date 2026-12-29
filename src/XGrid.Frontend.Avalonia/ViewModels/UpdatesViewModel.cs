using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// The shared update surface used by Settings → Updates and the About page. It
/// owns the signed-manifest check, the verified download and the persisted
/// channel/skip preferences.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly MainWindowViewModel _shell;
    private readonly UpdateService _service;
    private UpdateManifest? _manifest;
    private GitHubUpdateInfo? _githubUpdate;
    private Uri? _releaseNotesUrl;
    private bool _loading;

    /// <summary>Creates the update surface.</summary>
    /// <param name="shell">The owning shell.</param>
    public UpdatesViewModel(MainWindowViewModel shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        _shell = shell;
        _service = new UpdateService(AppDiagnostics.Options);
        LoadFromState(_service.State, null);
    }

    /// <summary>Gets the updater used by the startup prompt.</summary>
    public UpdateService Service => _service;

    /// <summary>Gets the selectable release channels.</summary>
    public IReadOnlyList<string> ChannelOptions { get; } = [UpdateChannels.Stable, UpdateChannels.Beta];

    /// <summary>Gets or sets the selected release channel.</summary>
    [ObservableProperty]
    private string _selectedChannel = UpdateChannels.Stable;

    /// <summary>Gets or sets a value indicating whether the shell checks once per day.</summary>
    [ObservableProperty]
    private bool _checkOnStartup = true;

    /// <summary>Gets or sets a value indicating whether a verified package downloads automatically.</summary>
    [ObservableProperty]
    private bool _downloadAutomatically = true;

    /// <summary>Gets or sets a value indicating whether a staged package installs automatically.</summary>
    [ObservableProperty]
    private bool _installAutomatically;

    /// <summary>Gets the last check or action status.</summary>
    [ObservableProperty]
    private string _statusText = "The signed update manifest has not been checked yet.";

    /// <summary>Gets the last-check line.</summary>
    [ObservableProperty]
    private string _lastCheckText = "Never checked.";

    /// <summary>Gets the available-version line.</summary>
    [ObservableProperty]
    private string _availableText = "No update is available.";

    /// <summary>Gets the staged-package line.</summary>
    [ObservableProperty]
    private string _stagedText = "No verified package is waiting.";

    /// <summary>Gets the last failure, when one is shown.</summary>
    [ObservableProperty]
    private string? _lastError;

    /// <summary>Gets a value indicating whether a check or download is running.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Gets the download progress from zero to one.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>Gets a value indicating whether a newer release is available.</summary>
    [ObservableProperty]
    private bool _hasUpdate;

    /// <summary>Gets a value indicating whether a verified package is staged.</summary>
    [ObservableProperty]
    private bool _hasStaged;

    /// <summary>Gets a value indicating whether an applied update is waiting for its startup handshake.</summary>
    [ObservableProperty]
    private bool _hasPendingUpdate;

    /// <summary>Gets a value indicating whether the staged package will install when XGrid exits.</summary>
    [ObservableProperty]
    private bool _installOnExit;

    /// <summary>Gets a value indicating whether the release-notes link is available.</summary>
    [ObservableProperty]
    private bool _hasReleaseNotes;

    /// <summary>Gets a value indicating whether the check button is available.</summary>
    public bool CanCheck => !IsBusy;

    /// <summary>Gets a value indicating whether an error line is shown.</summary>
    public bool HasError => !string.IsNullOrEmpty(LastError);

    /// <summary>Gets a value indicating whether the download button is available.</summary>
    public bool CanDownload => !IsBusy && HasUpdate && !HasStaged;

    /// <summary>Gets a value indicating whether the skip button is available.</summary>
    public bool CanSkip => !IsBusy && HasUpdate;

    /// <summary>Gets a value indicating whether the staged package can be opened.</summary>
    public bool CanOpenStaged => !IsBusy && HasStaged;

    /// <summary>Gets a value indicating whether the staged package can be installed and restarted now.</summary>
    public bool CanInstallNow => !IsBusy && HasStaged && !HasPendingUpdate;

    /// <summary>Gets a value indicating whether the staged package can be queued for the next exit.</summary>
    public bool CanInstallOnExit => !IsBusy && HasStaged && !HasPendingUpdate && !InstallOnExit;

    /// <summary>Gets a value indicating whether a queued install can be cancelled.</summary>
    public bool CanCancelQueuedInstall => !IsBusy && InstallOnExit;

    /// <summary>Re-reads the shared state file and refreshes every label.</summary>
    public void Refresh()
    {
        LoadFromState(_service.ReloadState(), null);
    }

    /// <summary>Runs a manual signed-manifest check.</summary>
    [RelayCommand]
    private async Task CheckNowAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        Progress = 0;
        StatusText = "Checking the signed update manifest...";
        try
        {
            UpdateCheckResult result = await _service.CheckAsync(manual: true).ConfigureAwait(true);
            _manifest = result.Manifest;
            _githubUpdate = result.GitHubRelease;
            LoadFromState(result.State, result.Message);
            if (result.UpdateAvailable)
            {
                string version = result.Manifest?.Version
                                 ?? result.GitHubRelease!.LatestVersion.TrimStart('v', 'V');
                _shell.ShowToast("XGrid " + version + " is available.");
            }

            _shell.AddLog(LogLevel.Info, "Update check: " + result.Message, reportBug: false);
        }
        catch (Exception exception)
        {
            LastError = "The update check failed: " + exception.Message;
            StatusText = "The update check failed.";
            Log.Warning(exception, "The manual update check failed");
        }
        finally
        {
            IsBusy = false;
            RaiseCommandState();
        }
    }

    /// <summary>Downloads and verifies the available package.</summary>
    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (_manifest is null && _githubUpdate is null)
        {
            await CheckNowAsync().ConfigureAwait(true);
            if (_manifest is null && _githubUpdate is null)
            {
                return;
            }
        }

        string? rid = GitHubUpdateDownloader.SelectTargetRid();
        if (rid is null)
        {
            LastError = "This platform has no published update package.";
            return;
        }

        IsBusy = true;
        LastError = null;
        Progress = 0;
        StatusText = "Downloading the verified package...";
        try
        {
            var progress = new Progress<UpdateDownloadProgress>(value =>
            {
                Progress = value.Fraction;
                StatusText = value.TotalBytes > 0
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"Downloading... {value.BytesReceived / 1048576.0:0.0} of {value.TotalBytes / 1048576.0:0.0} MB")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"Downloading... {value.BytesReceived / 1048576.0:0.0} MB");
            });
            string version = _manifest?.Version
                             ?? _githubUpdate!.LatestVersion.TrimStart('v', 'V');
            UpdateDownloadResult result = _manifest is not null
                ? await _service.DownloadAsync(_manifest, rid, progress).ConfigureAwait(true)
                : await _service.DownloadGitHubReleaseAsync(_githubUpdate!, rid, progress).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                LastError = result.Error;
                StatusText = "The download did not finish.";
                return;
            }

            Progress = 1;
            StatusText = "The package was verified and is ready to open.";
            LoadFromState(_service.State, StatusText);
            _shell.ShowToast("Update " + version + " was verified.");
            _shell.AddLog(
                LogLevel.Info,
                $"Downloaded update {version} to {result.FilePath}",
                reportBug: false);
        }
        catch (Exception exception)
        {
            LastError = "The download failed: " + exception.Message;
            StatusText = "The download did not finish.";
            Log.Warning(exception, "The update download failed");
        }
        finally
        {
            IsBusy = false;
            RaiseCommandState();
        }
    }

    /// <summary>Skips the available version until a newer release appears.</summary>
    [RelayCommand]
    private void SkipVersion()
    {
        string? version = _manifest?.Version ?? _service.State.AvailableVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        _service.SkipVersion(version);
        LoadFromState(_service.State, "XGrid " + version + " will be skipped.");
        _shell.ShowToast("Skipped XGrid " + version + ".");
    }

    /// <summary>Opens the release-notes page in the browser.</summary>
    [RelayCommand]
    private Task OpenReleaseNotesAsync()
    {
        Uri uri = _releaseNotesUrl
                  ?? _service.State.ReleaseNotesUrl
                  ?? new Uri(AppDiagnostics.Options.RepositoryUrl + "/releases", UriKind.Absolute);
        return _shell.Dialogs.OpenUriAsync(uri);
    }

    /// <summary>Opens the verified file, or its folder for an archive or AppImage.</summary>
    [RelayCommand]
    private async Task OpenStagedAsync()
    {
        string? path = _service.State.StagedPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            LastError = "The verified package is no longer on disk.";
            HasStaged = false;
            return;
        }

        try
        {
            UpdatePackageKind kind = GitHubUpdateDownloader.GetPackageKind(Path.GetFileName(path));
            if (kind is UpdatePackageKind.Installer or UpdatePackageKind.DiskImage)
            {
                FolderLauncher.OpenFile(path);
            }
            else
            {
                await _shell.Dialogs.OpenFolderAsync(Path.GetDirectoryName(path) ?? path)
                    .ConfigureAwait(true);
            }
        }
        catch (Exception exception)
        {
            LastError = "The verified package could not be opened: " + exception.Message;
            Log.Warning(exception, "The verified update could not be opened");
        }
    }

    /// <summary>Installs the staged package after this shell exits and restarts the new version.</summary>
    [RelayCommand]
    private void InstallNow()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        Progress = 0;
        try
        {
            var apply = new UpdateApplyService(AppDiagnostics.Options);
            UpdateActivity activity = _shell.GetUpdateActivity();
            UpdateApplyResult validation = apply.ValidateStaged(activity, portableConsent: true);
            if (!validation.Succeeded)
            {
                ReportApplyFailure(validation);
                return;
            }

            UpdateApplyResult launch = apply.LaunchApplyAfterExit(
                restart: true,
                Environment.ProcessId,
                portableConsent: true);
            if (!launch.Succeeded)
            {
                ReportApplyFailure(launch);
                return;
            }

            LoadFromState(_service.ReloadState(), launch.Message);
            _shell.AddLog(LogLevel.Info, launch.Message, reportBug: false);
            _shell.ShowToast("XGrid " + (launch.Version ?? string.Empty) + " will install and restart.");
            _shell.RequestQuit();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            LastError = "The update could not be installed: " + exception.Message;
            StatusText = "The update could not be installed.";
            Log.Warning(exception, "The update install could not be prepared");
        }
        finally
        {
            IsBusy = false;
            RaiseCommandState();
        }
    }

    /// <summary>Queues the staged package to install when XGrid exits.</summary>
    [RelayCommand]
    private void QueueInstallOnExit()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        Progress = 0;
        try
        {
            UpdateActivity activity = _shell.GetUpdateActivity();
            string? block = activity.DescribeBlock();
            if (block is not null)
            {
                LastError = block;
                StatusText = "The update cannot be scheduled while work is in flight.";
                return;
            }

            var apply = new UpdateApplyService(AppDiagnostics.Options);
            UpdateApplyResult result = apply.QueueInstallOnExit(portableConsent: true);
            if (!result.Succeeded)
            {
                ReportApplyFailure(result);
                return;
            }

            LoadFromState(_service.ReloadState(), result.Message);
            _shell.AddLog(LogLevel.Info, result.Message, reportBug: false);
            _shell.ShowToast("XGrid " + (result.Version ?? string.Empty) + " will install when XGrid exits.");
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            LastError = "The update could not be scheduled: " + exception.Message;
            StatusText = "The update could not be scheduled.";
            Log.Warning(exception, "The update install could not be scheduled");
        }
        finally
        {
            IsBusy = false;
            RaiseCommandState();
        }
    }

    /// <summary>Cancels a queued install-on-exit request.</summary>
    [RelayCommand]
    private void CancelQueuedInstall()
    {
        if (IsBusy)
        {
            return;
        }

        var apply = new UpdateApplyService(AppDiagnostics.Options);
        UpdateApplyResult result = apply.CancelInstallOnExit();
        LoadFromState(_service.ReloadState(), result.Message);
        _shell.ShowToast("Queued update install cancelled.");
    }

    /// <summary>Queues the staged package when the automatic-install preference is enabled.</summary>
    /// <returns><see langword="true"/> when the update is queued for the next exit.</returns>
    public bool QueueAutomaticInstallOnExit()
    {
        UpdateState state = _service.ReloadState();
        if (!state.InstallAutomatically
            || state.PendingVersion is not null
            || string.IsNullOrWhiteSpace(state.StagedVersion)
            || string.IsNullOrWhiteSpace(state.StagedPath)
            || !File.Exists(state.StagedPath))
        {
            return false;
        }

        try
        {
            var apply = new UpdateApplyService(AppDiagnostics.Options);
            UpdateApplyResult result = apply.QueueInstallOnExit(portableConsent: true);
            if (result.Succeeded)
            {
                LoadFromState(_service.ReloadState(), result.Message);
                _shell.AddLog(LogLevel.Info, result.Message, reportBug: false);
                _shell.ShowToast(
                    "XGrid " + (result.Version ?? state.StagedVersion) + " will install when XGrid exits.");
                return true;
            }

            Log.Debug("The automatic staged install was not queued: {Message}", result.Message);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            Log.Warning(exception, "The automatic staged install could not be queued");
        }

        return false;
    }

    /// <summary>Starts the detached helper for a queued install when XGrid exits.</summary>
    public void LaunchQueuedInstallOnExit()
    {
        UpdateState state = _service.ReloadState();
        if (!state.InstallOnExit
            || state.PendingVersion is not null
            || string.IsNullOrWhiteSpace(state.StagedVersion))
        {
            return;
        }

        var apply = new UpdateApplyService(AppDiagnostics.Options);
        UpdateApplyResult result = apply.LaunchApplyAfterExit(
            restart: false,
            Environment.ProcessId,
            portableConsent: true);
        if (!result.Succeeded)
        {
            Log.Warning("The queued update helper could not start: {Message}", result.Message);
        }
    }

    private void ReportApplyFailure(UpdateApplyResult result)
    {
        LastError = result.Message;
        StatusText = "The update could not be installed.";
        Log.Warning("The update install was refused: {Message}", result.Message);
        _shell.AddLog(
            LogLevel.Warning,
            "Update install: " + result.Message,
            reportBug: false);
    }

    partial void OnSelectedChannelChanged(string value)
    {
        if (_loading || !UpdateChannels.TryParse(value, out UpdateChannel channel))
        {
            return;
        }

        _service.UpdatePreferences(state => state with { Channel = UpdateChannels.ToKey(channel) });
        _manifest = null;
        _githubUpdate = null;
        LoadFromState(_service.State, "Channel set to " + UpdateChannels.ToKey(channel) + ".");
    }

    partial void OnCheckOnStartupChanged(bool value)
    {
        SavePreference(state => state with { CheckOnStartup = value });
    }

    partial void OnDownloadAutomaticallyChanged(bool value)
    {
        SavePreference(state => state with { DownloadAutomatically = value });
    }

    partial void OnInstallAutomaticallyChanged(bool value)
    {
        SavePreference(state => state with { InstallAutomatically = value });
        if (!_loading && value)
        {
            _ = QueueAutomaticInstallOnExit();
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        RaiseCommandState();
    }

    partial void OnLastErrorChanged(string? value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasError));
    }

    partial void OnHasUpdateChanged(bool value)
    {
        _ = value;
        RaiseCommandState();
    }

    partial void OnHasStagedChanged(bool value)
    {
        _ = value;
        RaiseCommandState();
    }

    partial void OnHasPendingUpdateChanged(bool value)
    {
        _ = value;
        RaiseCommandState();
    }

    partial void OnInstallOnExitChanged(bool value)
    {
        _ = value;
        RaiseCommandState();
    }

    private void SavePreference(Func<UpdateState, UpdateState> change)
    {
        if (_loading)
        {
            return;
        }

        _service.UpdatePreferences(change);
    }

    private void LoadFromState(UpdateState state, string? message)
    {
        _loading = true;
        try
        {
            SelectedChannel = state.Channel;
            CheckOnStartup = state.CheckOnStartup;
            DownloadAutomatically = state.DownloadAutomatically;
            InstallAutomatically = state.InstallAutomatically;
            InstallOnExit = state.InstallOnExit;
            HasPendingUpdate = state.PendingVersion is not null;
            bool checkFailed = string.Equals(state.LastResult, UpdateCheckResults.Failed, StringComparison.Ordinal)
                               || string.Equals(state.LastResult, UpdateCheckResults.Untrusted, StringComparison.Ordinal);
            LastError = checkFailed
                ? state.LastError ?? (string.Equals(
                    state.LastResult,
                    UpdateCheckResults.Failed,
                    StringComparison.Ordinal)
                    ? state.LastUpdateMessage
                    : null)
                : string.Equals(state.LastUpdateResult, UpdateResultKeys.Failed, StringComparison.Ordinal)
                    ? state.LastUpdateMessage
                    : null;
            LastCheckText = state.LastCheckUtc is null
                ? "Never checked."
                : "Last checked " + state.LastCheckUtc.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) + ".";
            HasStaged = state.StagedVersion is not null
                        && state.StagedPath is not null
                        && File.Exists(state.StagedPath);
            HasUpdate = !string.IsNullOrWhiteSpace(state.AvailableVersion)
                        && !string.Equals(
                            state.AvailableVersion,
                            state.SkippedVersion,
                            StringComparison.OrdinalIgnoreCase);
            _releaseNotesUrl = state.ReleaseNotesUrl;
            HasReleaseNotes = state.ReleaseNotesUrl is not null;
            AvailableText = HasUpdate
                ? "XGrid " + state.AvailableVersion + " is available."
                : string.Equals(state.LastResult, UpdateCheckResults.Skipped, StringComparison.Ordinal)
                    ? "XGrid " + state.AvailableVersion + " is skipped."
                    : "No update is available.";
            StagedText = HasStaged
                ? state.InstallOnExit
                    ? "XGrid " + state.StagedVersion + " is verified and will install when XGrid exits."
                    : "XGrid " + state.StagedVersion + " is verified at " + state.StagedPath + "."
                : HasPendingUpdate
                    ? "XGrid " + state.PendingVersion + " was installed and is waiting for its first start."
                    : "No verified package is waiting.";
            StatusText = message ?? state.LastResult switch
            {
                UpdateCheckResults.UpToDate => "XGrid is up to date.",
                UpdateCheckResults.Available => "A newer release is available.",
                UpdateCheckResults.Skipped => "The available version is skipped.",
                UpdateCheckResults.NoManifest => "No signed update manifest is published for this channel.",
                UpdateCheckResults.Offline => "The host is offline.",
                UpdateCheckResults.Metered => "The connection is metered; the automatic check was skipped.",
                UpdateCheckResults.Untrusted => "The update manifest failed signature verification.",
                UpdateCheckResults.Failed => "The last update check failed.",
                UpdateCheckResults.NotDue => "The next automatic check is not due yet.",
                UpdateCheckResults.Disabled => "Update checks are disabled.",
                _ => "The signed update manifest has not been checked yet.",
            };
        }
        finally
        {
            _loading = false;
        }

        RaiseCommandState();
    }

    private void RaiseCommandState()
    {
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanSkip));
        OnPropertyChanged(nameof(CanOpenStaged));
        OnPropertyChanged(nameof(CanInstallNow));
        OnPropertyChanged(nameof(CanInstallOnExit));
        OnPropertyChanged(nameof(CanCancelQueuedInstall));
        CheckNowCommand.NotifyCanExecuteChanged();
        DownloadCommand.NotifyCanExecuteChanged();
        SkipVersionCommand.NotifyCanExecuteChanged();
        OpenStagedCommand.NotifyCanExecuteChanged();
        InstallNowCommand.NotifyCanExecuteChanged();
        QueueInstallOnExitCommand.NotifyCanExecuteChanged();
        CancelQueuedInstallCommand.NotifyCanExecuteChanged();
    }
}
