using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Serilog;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.Frontend.Avalonia.Views;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Runs the non-blocking work that happens once per shell launch: the usage
/// statistics hit, the periodic signed-manifest update check and the optional
/// update prompt.
/// </summary>
public static class StartupTasks
{
    /// <summary>Records usage and checks for a newer release after the window opens.</summary>
    /// <param name="owner">The main window, used as the dialog owner.</param>
    /// <param name="viewModel">The shell that owns the update state.</param>
    /// <returns>A task that completes when the startup work is done.</returns>
    public static async Task RunAsync(Window owner, MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(viewModel);

        try
        {
            DiagnosticsOptions options = AppDiagnostics.Options;
            _ = await ApplicationStatsClient.RecordLaunchAsync(options).ConfigureAwait(true);

            UpdateService service = viewModel.Updates.Service;
            UpdateCheckResult result = await service.CheckAsync(manual: false).ConfigureAwait(true);
            if (result.Status == UpdateCheckStatus.NoManifest)
            {
                // Older releases predate the signed manifest. Keep the GitHub
                // release check as the read-only fallback until one is published.
                await ShowGitHubReleasePromptAsync(owner, options, viewModel).ConfigureAwait(true);
                viewModel.Updates.Refresh();
                return;
            }

            if (!result.UpdateAvailable || result.Manifest is null)
            {
                if (result.Status is UpdateCheckStatus.Untrusted or UpdateCheckStatus.Failed)
                {
                    Log.Warning("The update check did not complete: {Message}", result.Message);
                }
                else
                {
                    Log.Debug("The update check finished: {Status} {Message}", result.Status, result.Message);
                }

                viewModel.Updates.Refresh();
                return;
            }

            Log.Information(
                "A newer release is available: {LatestVersion} (running {CurrentVersion})",
                result.Manifest.Version,
                options.Version);

            bool alreadyStaged = string.Equals(
                                      result.State.StagedVersion,
                                      result.Manifest.Version,
                                      StringComparison.OrdinalIgnoreCase)
                                  && result.State.StagedPath is { Length: > 0 } staged
                                  && System.IO.File.Exists(staged);
            if (result.State.DownloadAutomatically && !alreadyStaged)
            {
                string? rid = GitHubUpdateDownloader.SelectTargetRid();
                if (rid is not null)
                {
                    UpdateDownloadResult download = await service
                        .DownloadAsync(result.Manifest, rid)
                        .ConfigureAwait(true);
                    if (download.Succeeded)
                    {
                        Log.Information(
                            "Downloaded update {Version} to {Path}",
                            result.Manifest.Version,
                            download.FilePath);
                    }
                    else
                    {
                        Log.Warning(
                            "The automatic update download failed: {Error}",
                            download.Error);
                    }
                }
            }

            viewModel.Updates.QueueAutomaticInstallOnExit();
            viewModel.Updates.Refresh();
            var apply = new UpdateApplyService(options);
            UpdateApplyResult InstallNow()
            {
                UpdateApplyResult validation = apply.ValidateStaged(
                    viewModel.GetUpdateActivity(),
                    portableConsent: true);
                if (!validation.Succeeded)
                {
                    Log.Warning("The update install was refused: {Message}", validation.Message);
                    return validation;
                }

                UpdateApplyResult launch = apply.LaunchApplyAfterExit(
                    restart: true,
                    Environment.ProcessId,
                    portableConsent: true);
                if (!launch.Succeeded)
                {
                    Log.Warning("The update install could not start: {Message}", launch.Message);
                    return launch;
                }

                viewModel.Updates.Refresh();
                viewModel.AddLog(LogLevel.Info, launch.Message, reportBug: false);
                viewModel.ShowToast(
                    "XGrid " + (launch.Version ?? string.Empty) + " will install and restart.");
                return launch;
            }

            UpdateApplyResult QueueInstallOnExit()
            {
                string? block = viewModel.GetUpdateActivity().DescribeBlock();
                if (block is not null)
                {
                    return new UpdateApplyResult
                    {
                        Status = UpdateApplyStatus.Refused,
                        Message = block,
                    };
                }

                UpdateApplyResult queued = apply.QueueInstallOnExit(portableConsent: true);
                if (!queued.Succeeded)
                {
                    Log.Warning("The update install could not be queued: {Message}", queued.Message);
                    return queued;
                }

                viewModel.Updates.Refresh();
                viewModel.AddLog(LogLevel.Info, queued.Message, reportBug: false);
                viewModel.ShowToast(
                    "XGrid " + (queued.Version ?? string.Empty) + " will install when XGrid exits.");
                return queued;
            }

            var promptViewModel = new UpdatePromptViewModel(
                result,
                options,
                service,
                installNow: InstallNow,
                queueInstall: QueueInstallOnExit);
            var prompt = new UpdatePromptWindow(promptViewModel);
            bool openRepository = await prompt.ShowDialog<bool>(owner).ConfigureAwait(true);
            if (promptViewModel.InstallStarted)
            {
                viewModel.RequestQuit();
                return;
            }

            if (!openRepository)
            {
                return;
            }

            var dialogs = new FileDialogService { Window = owner };
            await dialogs.OpenUriAsync(
                    result.Manifest.ReleaseNotesUrl
                    ?? new Uri(options.RepositoryUrl + "/releases", UriKind.Absolute))
                .ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            // Statistics and update checks are conveniences; they must never
            // interrupt a launch or produce a second bug report for themselves.
            Log.Debug(exception, "The startup network tasks did not complete");
        }
    }

    private static async Task ShowGitHubReleasePromptAsync(
        Window owner,
        DiagnosticsOptions options,
        MainWindowViewModel viewModel)
    {
        Log.Debug("No signed manifest is published; falling back to the GitHub release check");
        GitHubUpdateInfo? update = await GitHubUpdateChecker.CheckAsync(options).ConfigureAwait(true);
        if (update is not { UpdateAvailable: true })
        {
            return;
        }

        if (string.Equals(
                update.LatestVersion.TrimStart('v', 'V'),
                viewModel.Updates.Service.State.SkippedVersion,
                StringComparison.OrdinalIgnoreCase))
        {
            Log.Debug("The GitHub release {Version} is skipped", update.LatestVersion);
            return;
        }

        Log.Information(
            "A newer GitHub release is available: {LatestVersion} (running {CurrentVersion})",
            update.LatestVersion,
            update.CurrentVersion);

        var prompt = new UpdatePromptWindow(new UpdatePromptViewModel(update, options));
        bool openRepository = await prompt.ShowDialog<bool>(owner).ConfigureAwait(true);
        if (!openRepository)
        {
            return;
        }

        var dialogs = new FileDialogService { Window = owner };
        await dialogs.OpenUriAsync(update.ReleaseUrl).ConfigureAwait(true);
    }
}
