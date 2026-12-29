using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Xml.Linq;
using Serilog;

namespace XGrid.Diagnostics;

/// <summary>
/// Applies a verified staged update, keeps one previous version, rolls a failed
/// startup back and records the result in the shared update state.
/// </summary>
public sealed class UpdateApplyService
{
    private const string HelperFolderName = "helper";
    private const string RollbackFolderName = "rollback";

    private readonly UpdateStateStore _store;
    private readonly UpdateApplyEnvironment _environment;
    private readonly TimeProvider _timeProvider;
    private readonly IUpdateProcessRunner _processRunner;
    private readonly Func<string, string?> _installerVerifier;
    private readonly Func<string, IUpdateProcessRunner, CancellationToken, string?> _macVerifier;

    /// <summary>Creates the apply service with the product defaults.</summary>
    /// <param name="options">The diagnostics options.</param>
    /// <param name="store">The shared state store.</param>
    /// <param name="environment">The install layout; detected when omitted.</param>
    /// <param name="timeProvider">The clock; the system clock is used when omitted.</param>
    public UpdateApplyService(
        DiagnosticsOptions options,
        UpdateStateStore? store = null,
        UpdateApplyEnvironment? environment = null,
        TimeProvider? timeProvider = null)
        : this(
            store ?? new UpdateStateStore(),
            environment ?? UpdateApplyEnvironment.Detect(options.Version),
            timeProvider ?? TimeProvider.System,
            new DefaultUpdateProcessRunner(),
            VerifyWindowsInstallerSignature,
            MacUpdateVerifier.Verify)
    {
    }

    internal UpdateApplyService(
        UpdateStateStore store,
        UpdateApplyEnvironment environment,
        TimeProvider timeProvider,
        IUpdateProcessRunner processRunner,
        Func<string, string?> installerVerifier,
        Func<string, IUpdateProcessRunner, CancellationToken, string?> macVerifier)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(installerVerifier);
        ArgumentNullException.ThrowIfNull(macVerifier);
        _store = store;
        _environment = environment;
        _timeProvider = timeProvider;
        _processRunner = processRunner;
        _installerVerifier = installerVerifier;
        _macVerifier = macVerifier;
    }

    /// <summary>Gets the persisted update state.</summary>
    public UpdateState State => _store.Load();

    /// <summary>Returns whether the staged package can be applied without changing anything.</summary>
    /// <param name="activity">The shell work that must be idle.</param>
    /// <param name="portableConsent">Whether the user consented to replacing a portable folder.</param>
    /// <returns>The validation result; inspect <see cref="UpdateApplyResult.Succeeded"/>.</returns>
    public UpdateApplyResult ValidateStaged(UpdateActivity activity, bool portableConsent = false)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return Validate(_store.Load(), activity, portableConsent, out _);
    }

    /// <summary>Queues the verified staged package to install when XGrid exits.</summary>
    /// <param name="portableConsent">Whether the user consented to replacing a portable folder.</param>
    /// <returns>The scheduling result.</returns>
    public UpdateApplyResult QueueInstallOnExit(bool portableConsent = false)
    {
        UpdateState state = _store.Load();
        UpdateApplyResult validation = Validate(state, new UpdateActivity(), portableConsent, out StagedPlan? plan);
        if (!validation.Succeeded || plan is null)
        {
            return validation;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"XGrid {plan.Version} will install when XGrid exits.");
        state = state with
        {
            InstallOnExit = true,
            LastUpdateResult = UpdateResultKeys.Scheduled,
            LastUpdateMessage = message,
            LastUpdateUtc = now,
            LastError = null,
        };
        if (!_store.Save(state))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The update state could not be saved; the install-on-exit request was not queued.");
        }

        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.Scheduled,
            Message = message,
            Version = plan.Version,
            InstallPath = ResolveInstallPath(plan.Kind),
            RestartPath = _environment.FrontendExecutablePath,
        };
    }

    /// <summary>Cancels a queued install-on-exit request.</summary>
    /// <returns>The cancellation result.</returns>
    public UpdateApplyResult CancelInstallOnExit()
    {
        UpdateState state = _store.Load();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        state = state with
        {
            InstallOnExit = false,
            LastUpdateResult = UpdateResultKeys.Cancelled,
            LastUpdateMessage = "The queued update install was cancelled.",
            LastUpdateUtc = now,
            LastError = null,
        };
        if (!_store.Save(state))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The update state could not be saved; the queued install was not cancelled.");
        }

        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.Cancelled,
            Message = "The queued update install was cancelled.",
            Version = state.StagedVersion,
        };
    }

    /// <summary>Applies the verified staged package to the install target.</summary>
    /// <param name="activity">The shell work that must be idle.</param>
    /// <param name="portableConsent">Whether the user consented to replacing a portable folder.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The apply result.</returns>
    public UpdateApplyResult ApplyStaged(
        UpdateActivity activity,
        bool portableConsent = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activity);
        UpdateState state = _store.Load();
        UpdateApplyResult validation = Validate(state, activity, portableConsent, out StagedPlan? plan);
        if (!validation.Succeeded || plan is null)
        {
            if (validation.Status == UpdateApplyStatus.Failed)
            {
                state = state with
                {
                    LastUpdateResult = UpdateResultKeys.Failed,
                    LastUpdateMessage = validation.Message,
                    LastUpdateUtc = _timeProvider.GetUtcNow(),
                };
                if (!_store.Save(state))
                {
                    Log.Warning("The failed update result could not be saved");
                }
            }

            return validation;
        }

        ApplyOutcome outcome;
        try
        {
            outcome = plan.Kind switch
            {
                UpdatePackageKind.Installer => ApplyInstaller(plan, state, cancellationToken),
                UpdatePackageKind.AppImage => ApplyAppImage(plan, state, cancellationToken),
                UpdatePackageKind.DiskImage => ApplyDiskImage(plan, state, cancellationToken),
                _ => ApplyPortableArchive(plan, state, cancellationToken),
            };
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            Log.Warning(exception, "Applying update {Version} failed", plan.Version);
            outcome = ApplyOutcome.Failure("The update could not be applied: " + exception.Message);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (!outcome.Success)
        {
            Log.Warning("The update {Version} was not applied: {Error}", plan.Version, outcome.Error);
            state = state with
            {
                LastUpdateResult = UpdateResultKeys.Failed,
                LastUpdateMessage = outcome.Error,
                LastUpdateUtc = now,
            };
            if (!_store.Save(state))
            {
                Log.Warning("The failed update result could not be saved");
            }

            return new UpdateApplyResult
            {
                Status = outcome.Status == UpdateApplyStatus.Refused
                    ? UpdateApplyStatus.Refused
                    : UpdateApplyStatus.Failed,
                Message = outcome.Error,
                Version = plan.Version,
                InstallPath = ResolveInstallPath(plan.Kind),
                RestartPath = outcome.RestartPath,
            };
        }

        string appliedMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"XGrid {plan.Version} was installed; waiting for the new version to complete its startup handshake.");
        state = state with
        {
            LastUpdateResult = UpdateResultKeys.Installed,
            LastUpdateMessage = appliedMessage,
            LastUpdateUtc = now,
            LastError = null,
            StagedVersion = null,
            StagedPath = null,
            StagedKind = null,
            StagedSha256 = null,
            StagedSize = null,
            InstallOnExit = false,
            PendingVersion = plan.Version,
            PendingPreviousVersion = _environment.RunningVersion,
            PendingKind = UpdatePackageKinds.ToKey(plan.Kind),
            PendingInstallPath = outcome.InstallPath,
            PendingRollbackPath = outcome.RollbackPath,
            PendingStartedUtc = now,
            PendingFailedStarts = 0,
            PendingStartInProgress = false,
            PreviousVersion = _environment.RunningVersion,
            PreviousKind = UpdatePackageKinds.ToKey(plan.Kind),
            PreviousInstallPath = outcome.InstallPath,
            PreviousBackupPath = outcome.RollbackPath,
        };
        if (!_store.Save(state))
        {
            Log.Error("Applied update {Version} but could not save the pending handshake state", plan.Version);
            string? restoreError = RestoreAppliedOutcome(plan, outcome);
            string restoreMessage = restoreError is null
                ? "The previous version was restored."
                : "Restoring the previous version also failed: " + restoreError;
            return new UpdateApplyResult
            {
                Status = UpdateApplyStatus.Failed,
                Message = "The update state could not be saved; " + restoreMessage,
                Version = plan.Version,
                InstallPath = outcome.InstallPath,
                RollbackPath = outcome.RollbackPath,
            };
        }

        Log.Information(
            "Applied update {Version}; the previous {PreviousVersion} is kept at {RollbackPath}",
            plan.Version,
            _environment.RunningVersion,
            outcome.RollbackPath);
        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.Applied,
            Message = appliedMessage,
            Version = plan.Version,
            InstallPath = outcome.InstallPath,
            RollbackPath = outcome.RollbackPath,
            RestartPath = outcome.RestartPath,
        };
    }

    /// <summary>Launches a detached helper copy that applies the staged update after this process exits.</summary>
    /// <param name="restart">Whether the helper should start the new version afterwards.</param>
    /// <param name="currentProcessId">The shell process id to wait for.</param>
    /// <param name="portableConsent">Whether the user consented to replacing a portable folder.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The scheduling result.</returns>
    public UpdateApplyResult LaunchApplyAfterExit(
        bool restart,
        int currentProcessId,
        bool portableConsent = false,
        CancellationToken cancellationToken = default)
    {
        if (currentProcessId <= 0)
        {
            return UpdateApplyResult.Failure(UpdateApplyStatus.Refused, "The process id to wait for is not valid.");
        }

        UpdateState state = _store.Load();
        UpdateApplyResult validation = Validate(state, new UpdateActivity(), portableConsent, out StagedPlan? plan);
        if (!validation.Succeeded || plan is null)
        {
            return validation;
        }

        if (!TryPrepareHelper(out string helperPath, out string helperDirectory, out string helperError))
        {
            return UpdateApplyResult.Failure(UpdateApplyStatus.Failed, helperError);
        }

        List<string> arguments = CreateHelperArguments("apply", currentProcessId, restart);
        if (portableConsent || plan.Kind == UpdatePackageKind.Archive)
        {
            arguments.Add("--portable-consent");
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string message = restart
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"XGrid {plan.Version} will install as XGrid closes and restart.")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"XGrid {plan.Version} will install as XGrid closes.");
        UpdateState scheduledState = state with
        {
            InstallOnExit = false,
            LastUpdateResult = UpdateResultKeys.Scheduled,
            LastUpdateMessage = message,
            LastUpdateUtc = now,
            LastError = null,
        };
        if (!_store.Save(scheduledState))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The update state could not be saved; the helper was not started.");
        }

        if (!_processRunner.TryStartDetached(helperPath, arguments, helperDirectory, out string? launchError))
        {
            _ = _store.Save(state);
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The update helper could not start: " + (launchError ?? "unknown error"));
        }

        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.Scheduled,
            Message = message,
            Version = plan.Version,
            InstallPath = ResolveInstallPath(plan.Kind),
            RestartPath = _environment.FrontendExecutablePath,
        };
    }

    /// <summary>Launches a detached helper that rolls the pending update back after this process exits.</summary>
    /// <param name="currentProcessId">The process id to wait for.</param>
    /// <returns>The scheduling result.</returns>
    public UpdateApplyResult LaunchRollbackAfterExit(int currentProcessId)
    {
        if (currentProcessId <= 0)
        {
            return UpdateApplyResult.Failure(UpdateApplyStatus.Refused, "The process id to wait for is not valid.");
        }

        UpdateState state = _store.Load();
        if (state.PendingVersion is null
            || state.PendingPreviousVersion is null
            || state.PendingRollbackPath is null)
        {
            return new UpdateApplyResult
            {
                Status = UpdateApplyStatus.NoPending,
                Message = "No update rollback is pending.",
            };
        }

        if (!TryPrepareHelper(out string helperPath, out string helperDirectory, out string helperError))
        {
            return UpdateApplyResult.Failure(UpdateApplyStatus.Failed, helperError);
        }

        List<string> arguments = CreateHelperArguments("rollback", currentProcessId, restart: true);
        if (!_processRunner.TryStartDetached(helperPath, arguments, helperDirectory, out string? launchError))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The rollback helper could not start: " + (launchError ?? "unknown error"));
        }

        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"XGrid {state.PendingVersion} will roll back to {state.PendingPreviousVersion} after XGrid exits.");
        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.Scheduled,
            Message = message,
            Version = state.PendingPreviousVersion,
            InstallPath = state.PendingInstallPath,
            RestartPath = ResolveRestartPath(
                UpdatePackageKinds.TryParse(state.PendingKind, out UpdatePackageKind kind)
                    ? kind
                    : UpdatePackageKind.Archive,
                state.PendingInstallPath),
            RollbackPath = state.PendingRollbackPath,
        };
    }

    /// <summary>Records the beginning of a shell start against a pending update.</summary>
    /// <returns>The handshake decision.</returns>
    public UpdateStartupHandshakeResult BeginStartup()
    {
        UpdateState state = _store.Load();
        if (state.PendingVersion is null
            || !string.Equals(state.PendingVersion, _environment.RunningVersion, StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateStartupHandshakeResult
            {
                Status = UpdateStartupHandshakeStatus.NoPending,
                Message = "No update is waiting for its startup handshake.",
            };
        }

        int failed = state.PendingFailedStarts + (state.PendingStartInProgress ? 1 : 0);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (failed >= 2)
        {
            state = state with
            {
                PendingFailedStarts = failed,
                PendingStartInProgress = true,
            };
            if (!_store.Save(state))
            {
                Log.Warning("The update rollback-required state could not be saved");
            }

            return new UpdateStartupHandshakeResult
            {
                Status = UpdateStartupHandshakeStatus.RollbackRequired,
                Message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"XGrid {state.PendingVersion} did not finish starting after {failed} attempts; rolling back to XGrid {state.PendingPreviousVersion}."),
            };
        }

        state = state with
        {
            PendingFailedStarts = failed,
            PendingStartInProgress = true,
            LastUpdateUtc = now,
        };
        if (!_store.Save(state))
        {
            return new UpdateStartupHandshakeResult
            {
                Status = UpdateStartupHandshakeStatus.Pending,
                Message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"XGrid {state.PendingVersion} is starting, but the update handshake state could not be saved."),
            };
        }

        return new UpdateStartupHandshakeResult
        {
            Status = UpdateStartupHandshakeStatus.Pending,
            Message = string.Create(
                CultureInfo.InvariantCulture,
                $"XGrid {state.PendingVersion} is waiting for its startup handshake."),
        };
    }

    /// <summary>Confirms that the newly installed version reached its startup handshake.</summary>
    /// <returns>The handshake result.</returns>
    public UpdateStartupHandshakeResult ConfirmStartup()
    {
        UpdateState state = _store.Load();
        if (state.PendingVersion is null
            || !string.Equals(state.PendingVersion, _environment.RunningVersion, StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateStartupHandshakeResult
            {
                Status = UpdateStartupHandshakeStatus.NoPending,
                Message = "No update is waiting for its startup handshake.",
            };
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string version = state.PendingVersion;
        state = state with
        {
            LastUpdateResult = UpdateResultKeys.Confirmed,
            LastUpdateMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"XGrid {version} started successfully."),
            LastUpdateUtc = now,
            LastError = null,
            PendingVersion = null,
            PendingPreviousVersion = null,
            PendingKind = null,
            PendingInstallPath = null,
            PendingRollbackPath = null,
            PendingStartedUtc = null,
            PendingFailedStarts = 0,
            PendingStartInProgress = false,
        };
        if (!_store.Save(state))
        {
            return new UpdateStartupHandshakeResult
            {
                Status = UpdateStartupHandshakeStatus.Pending,
                Message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"XGrid {version} started, but the update handshake could not be saved."),
            };
        }

        Log.Information("Update {Version} confirmed by a successful startup", version);
        return new UpdateStartupHandshakeResult
        {
            Status = UpdateStartupHandshakeStatus.Confirmed,
            Message = state.LastUpdateMessage ?? string.Empty,
        };
    }

    /// <summary>Restores the previous version when the pending update failed its startup handshake.</summary>
    /// <returns>The rollback result.</returns>
    public UpdateApplyResult RollbackPending()
    {
        UpdateState state = _store.Load();
        if (state.PendingVersion is null
            || state.PendingPreviousVersion is null
            || state.PendingKind is null
            || state.PendingInstallPath is null
            || state.PendingRollbackPath is null)
        {
            return new UpdateApplyResult
            {
                Status = UpdateApplyStatus.NoPending,
                Message = "No update rollback is pending.",
            };
        }

        string pendingVersion = state.PendingVersion;
        string previousVersion = state.PendingPreviousVersion;
        string rollbackPath = state.PendingRollbackPath;
        string installPath = state.PendingInstallPath;
        UpdatePackageKind kind = UpdatePackageKinds.TryParse(state.PendingKind, out UpdatePackageKind parsedKind)
            ? parsedKind
            : UpdatePackageKind.Archive;
        string? error;
        try
        {
            error = kind switch
            {
                UpdatePackageKind.AppImage => RestoreAppImage(installPath, rollbackPath),
                UpdatePackageKind.DiskImage => RestoreDirectory(installPath, rollbackPath, null),
                _ => RestoreDirectory(installPath, rollbackPath, GetDataRelativePath(installPath)),
            };
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            error = exception.Message;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (error is not null)
        {
            Log.Error("Rolling back update {Version} failed: {Error}", pendingVersion, error);
            string message = "The previous version could not be restored: " + error;
            state = state with
            {
                LastUpdateResult = UpdateResultKeys.Failed,
                LastUpdateMessage = message,
                LastUpdateUtc = now,
            };
            _ = _store.Save(state);
            return new UpdateApplyResult
            {
                Status = UpdateApplyStatus.Failed,
                Message = message,
                Version = pendingVersion,
                InstallPath = installPath,
                RollbackPath = rollbackPath,
            };
        }

        string rollbackMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"XGrid {pendingVersion} did not start; XGrid {previousVersion} was restored.");
        state = state with
        {
            LastUpdateResult = UpdateResultKeys.RolledBack,
            LastUpdateMessage = rollbackMessage,
            LastUpdateUtc = now,
            LastError = null,
            InstallOnExit = false,
            PendingVersion = null,
            PendingPreviousVersion = null,
            PendingKind = null,
            PendingInstallPath = null,
            PendingRollbackPath = null,
            PendingStartedUtc = null,
            PendingFailedStarts = 0,
            PendingStartInProgress = false,
            PreviousVersion = null,
            PreviousKind = null,
            PreviousInstallPath = null,
            PreviousBackupPath = null,
        };
        if (!_store.Save(state))
        {
            return new UpdateApplyResult
            {
                Status = UpdateApplyStatus.Failed,
                Message = rollbackMessage + " The update state could not be saved; the previous backup was kept.",
                Version = previousVersion,
                InstallPath = installPath,
                RollbackPath = rollbackPath,
            };
        }

        DeleteBackupContainer(rollbackPath);
        Log.Warning("Rolled back update {Version} to {PreviousVersion}", pendingVersion, previousVersion);
        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.RolledBack,
            Message = rollbackMessage,
            Version = previousVersion,
            InstallPath = installPath,
            RestartPath = ResolveRestartPath(kind, installPath),
        };
    }

    private UpdateApplyResult Validate(
        UpdateState state,
        UpdateActivity activity,
        bool portableConsent,
        out StagedPlan? plan)
    {
        plan = null;
        string? block = activity.DescribeBlock();
        if (block is not null)
        {
            return UpdateApplyResult.Failure(UpdateApplyStatus.Refused, block);
        }

        if (state.PendingVersion is not null)
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Refused,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"XGrid {state.PendingVersion} is waiting for its startup handshake; finish starting or roll it back before installing another update."));
        }

        string? stagedVersion = state.StagedVersion;
        string? stagedPath = state.StagedPath;
        string? stagedKind = state.StagedKind;
        string? stagedSha256 = state.StagedSha256;
        long? stagedSize = state.StagedSize;
        if (string.IsNullOrWhiteSpace(stagedVersion)
            || string.IsNullOrWhiteSpace(stagedPath)
            || string.IsNullOrWhiteSpace(stagedKind))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Refused,
                "No verified update package is staged.");
        }

        if (!UpdatePackageKinds.TryParse(stagedKind, out UpdatePackageKind kind))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The staged package kind is not known.");
        }

        if (string.IsNullOrWhiteSpace(stagedSha256) || stagedSize is null or <= 0)
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The staged package has no recorded size and SHA-256; download it again.");
        }

        if (!File.Exists(stagedPath))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The staged package is missing: " + stagedPath);
        }

        long actualSize = new FileInfo(stagedPath).Length;
        if (actualSize != stagedSize.Value)
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The staged package has {actualSize} bytes; the update state records {stagedSize.Value}."));
        }

        string actualSha256;
        try
        {
            using FileStream stream = File.OpenRead(stagedPath);
            actualSha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The staged package could not be read: " + exception.Message);
        }

        if (!string.Equals(actualSha256, stagedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Failed,
                "The staged package SHA-256 does not match the published checksum; the update was refused.");
        }

        if (!VersionComparison.IsNewer(stagedVersion, _environment.RunningVersion))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Refused,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"XGrid {stagedVersion} is not newer than the running XGrid {_environment.RunningVersion}; downgrades and reinstalls are refused."));
        }

        string? platformError = ValidatePlatform(
            kind,
            stagedPath,
            portableConsent || _environment.PortableConsent);
        if (platformError is not null)
        {
            return UpdateApplyResult.Failure(UpdateApplyStatus.Refused, platformError);
        }

        string? installTarget = ResolveInstallPath(kind);
        if (string.IsNullOrWhiteSpace(installTarget))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Refused,
                "The update target could not be located for this installation.");
        }

        if (_environment.DevelopmentCheckout || UpdateApplyEnvironment.IsGitCheckout(installTarget))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Refused,
                "XGrid is running from a git checkout; it never replaces its source tree. Download the release from the release page.");
        }

        string? writableTarget = ResolveWritableDirectory(kind, installTarget);
        if (writableTarget is null
            || (_environment.IsWritable == false)
            || (_environment.IsWritable is null && !UpdateFileSystem.IsWritableDirectory(writableTarget)))
        {
            return UpdateApplyResult.Failure(
                UpdateApplyStatus.Refused,
                "The application folder is not writable; update it from the release page or a user-writable folder.");
        }

        if (kind == UpdatePackageKind.Installer)
        {
            string? signatureError = _installerVerifier(stagedPath);
            if (signatureError is not null)
            {
                return UpdateApplyResult.Failure(UpdateApplyStatus.Refused, signatureError);
            }
        }

        plan = new StagedPlan(kind, stagedVersion, stagedPath);
        return new UpdateApplyResult
        {
            Status = UpdateApplyStatus.Applied,
            Message = "The staged update is ready to install.",
            Version = stagedVersion,
            InstallPath = installTarget,
            RestartPath = ResolveRestartPath(kind, installTarget),
        };
    }

    private string? ValidatePlatform(
        UpdatePackageKind kind,
        string stagedPath,
        bool portableConsent)
    {
        switch (kind)
        {
            case UpdatePackageKind.Installer:
                return _environment.Platform == UpdateHostPlatform.Windows
                    ? null
                    : "Windows installers can only be applied on Windows.";
            case UpdatePackageKind.AppImage:
                if (_environment.Platform != UpdateHostPlatform.Linux)
                {
                    return "Linux AppImage updates can only be applied on Linux.";
                }

                if (string.IsNullOrWhiteSpace(_environment.InstallFile)
                    || !File.Exists(_environment.InstallFile))
                {
                    return "XGrid is not running from an AppImage file that can be replaced.";
                }

                if (!HasElfHeader(stagedPath))
                {
                    return "The staged AppImage is not an ELF executable.";
                }

                return null;
            case UpdatePackageKind.DiskImage:
                if (_environment.Platform != UpdateHostPlatform.MacOs)
                {
                    return "macOS disk-image updates can only be applied on macOS.";
                }

                if (string.IsNullOrWhiteSpace(_environment.MacApplicationPath)
                    || !Directory.Exists(_environment.MacApplicationPath))
                {
                    return "XGrid is not running from an application bundle that can be replaced.";
                }

                return null;
            default:
                if (!portableConsent)
                {
                    return "Portable archive updates require explicit consent before the application folder is replaced.";
                }

                if (string.IsNullOrWhiteSpace(_environment.InstallDirectory)
                    || !Directory.Exists(_environment.InstallDirectory))
                {
                    return "The portable install folder could not be located.";
                }

                return null;
        }
    }

    private string? ResolveInstallPath(UpdatePackageKind kind)
    {
        return kind switch
        {
            UpdatePackageKind.AppImage => _environment.InstallFile,
            UpdatePackageKind.DiskImage => _environment.MacApplicationPath,
            _ => _environment.InstallDirectory,
        };
    }

    private static string? ResolveWritableDirectory(UpdatePackageKind kind, string installPath)
    {
        if (kind == UpdatePackageKind.AppImage)
        {
            return Path.GetDirectoryName(installPath);
        }

        if (kind == UpdatePackageKind.DiskImage)
        {
            return Path.GetDirectoryName(installPath);
        }

        if (kind == UpdatePackageKind.Archive)
        {
            string trimmed = Path.TrimEndingDirectorySeparator(installPath);
            return Path.GetDirectoryName(trimmed);
        }

        return Directory.Exists(installPath) ? installPath : Path.GetDirectoryName(installPath);
    }

    private string? ResolveRestartPath(UpdatePackageKind kind, string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath))
        {
            return _environment.FrontendExecutablePath;
        }

        return kind switch
        {
            UpdatePackageKind.AppImage => installPath,
            UpdatePackageKind.DiskImage => Path.Combine(installPath, "Contents", "MacOS", "XGrid"),
            _ => Path.Combine(installPath, UpdateFileSystem.FrontendName(_environment.Platform)),
        };
    }

    private ApplyOutcome ApplyPortableArchive(
        StagedPlan plan,
        UpdateState state,
        CancellationToken cancellationToken)
    {
        _ = state;
        string installDirectory = _environment.InstallDirectory!;
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installDirectory))!;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(installDirectory));
        string staging = Path.Combine(parent, "." + name + ".update-" + Guid.NewGuid().ToString("N"));
        string oldDirectory = Path.Combine(parent, "." + name + ".old-" + Guid.NewGuid().ToString("N"));
        string? dataRelative = GetDataRelativePath(installDirectory);
        string? dataPath = dataRelative is null ? null : Path.Combine(installDirectory, dataRelative);
        string isolatedData = dataRelative is null
            ? string.Empty
            : Path.Combine(parent, "." + name + ".data-" + Guid.NewGuid().ToString("N"));
        bool dataMoved = false;
        bool oldMoved = false;
        try
        {
            UpdatePackageExtractor.Extract(plan.Path, staging, cancellationToken);
            foreach (string executable in new[]
                     {
                         UpdateFileSystem.FrontendName(_environment.Platform),
                         UpdateFileSystem.CliName(_environment.Platform),
                         UpdateFileSystem.CoreRelativePath(_environment.Platform),
                     })
            {
                string path = Path.Combine(staging, executable);
                if (File.Exists(path))
                {
                    UpdateFileSystem.SetExecutable(path);
                }
            }

            string? bundleError = UpdateFileSystem.ValidateBundle(
                staging,
                _environment.Platform,
                plan.Version);
            if (bundleError is not null)
            {
                return ApplyOutcome.Failure(bundleError);
            }

            string backupPath = PrepareRollbackPath(plan.Kind, _environment.RunningVersion, "app");
            if (dataPath is not null && Directory.Exists(dataPath))
            {
                Directory.Move(dataPath, isolatedData);
                dataMoved = true;
            }

            try
            {
                UpdateFileSystem.CopyDirectory(installDirectory, backupPath, dataPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                string? dataError = null;
                if (dataMoved)
                {
                    dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                    dataMoved = dataError is not null;
                }

                return ApplyOutcome.Failure(
                    "The previous version could not be backed up: " + exception.Message +
                    (dataError is null ? string.Empty : "; user data could not be restored: " + dataError));
            }

            Directory.Move(installDirectory, oldDirectory);
            oldMoved = true;
            try
            {
                Directory.Move(staging, installDirectory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Directory.Move(oldDirectory, installDirectory);
                oldMoved = false;
                string? dataError = null;
                if (dataMoved)
                {
                    dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                    dataMoved = dataError is not null;
                }

                return ApplyOutcome.Failure(
                    "The new version could not be placed: " + exception.Message +
                    (dataError is null ? string.Empty : "; user data could not be restored: " + dataError));
            }

            if (dataMoved)
            {
                string? dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                if (dataError is not null)
                {
                    string? rollbackError = null;
                    try
                    {
                        UpdateFileSystem.TryDeleteDirectory(staging);
                        Directory.Move(installDirectory, staging);
                        Directory.Move(oldDirectory, installDirectory);
                        oldMoved = false;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        rollbackError = exception.Message;
                    }

                    if (rollbackError is null)
                    {
                        string? retryError = RestoreIsolatedData(
                            installDirectory,
                            dataRelative!,
                            isolatedData);
                        if (retryError is null)
                        {
                            dataMoved = false;
                        }
                        else
                        {
                            dataError += "; " + retryError;
                        }
                    }
                    else
                    {
                        dataError += "; restoring the previous version failed: " + rollbackError;
                    }

                    return ApplyOutcome.Failure("The user data could not be restored: " + dataError);
                }

                dataMoved = false;
            }

            UpdateFileSystem.TryDeleteDirectory(oldDirectory);
            oldMoved = false;
            return ApplyOutcome.Completed(
                installDirectory,
                backupPath,
                Path.Combine(installDirectory, UpdateFileSystem.FrontendName(_environment.Platform)));
        }
        finally
        {
            if (dataMoved)
            {
                _ = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
            }

            if (oldMoved && !Directory.Exists(installDirectory) && Directory.Exists(oldDirectory))
            {
                try
                {
                    Directory.Move(oldDirectory, installDirectory);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log.Warning(exception, "Could not restore the previous install directory");
                }
            }

            UpdateFileSystem.TryDeleteDirectory(staging);
        }
    }

    private ApplyOutcome ApplyInstaller(
        StagedPlan plan,
        UpdateState state,
        CancellationToken cancellationToken)
    {
        _ = state;
        string installDirectory = _environment.InstallDirectory!;
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installDirectory))!;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(installDirectory));
        string? dataRelative = GetDataRelativePath(installDirectory);
        string? dataPath = dataRelative is null ? null : Path.Combine(installDirectory, dataRelative);
        string isolatedData = dataRelative is null
            ? string.Empty
            : Path.Combine(parent, "." + name + ".data-" + Guid.NewGuid().ToString("N"));
        string backupPath = PrepareRollbackPath(plan.Kind, _environment.RunningVersion, "app");
        bool dataMoved = false;
        try
        {
            if (dataPath is not null && Directory.Exists(dataPath))
            {
                Directory.Move(dataPath, isolatedData);
                dataMoved = true;
            }

            try
            {
                UpdateFileSystem.CopyDirectory(installDirectory, backupPath, dataPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                string? dataError = null;
                if (dataMoved)
                {
                    dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                    dataMoved = dataError is not null;
                }

                return ApplyOutcome.Failure(
                    "The previous version could not be backed up: " + exception.Message +
                    (dataError is null ? string.Empty : "; user data could not be restored: " + dataError));
            }

            string logPath = Path.Combine(_store.UpdatesDirectory, "install.log");
            var arguments = new List<string>
            {
                "/VERYSILENT",
                "/SUPPRESSMSGBOXES",
                "/NORESTART",
                "/CLOSEAPPLICATIONS",
                "/FORCECLOSEAPPLICATIONS",
                "/DIR=" + installDirectory,
                "/LOG=" + logPath,
            };
            UpdateProcessResult process = _processRunner.Run(
                plan.Path,
                arguments,
                TimeSpan.FromMinutes(10),
                cancellationToken);
            if (!process.Succeeded)
            {
                string detail = process.TimedOut
                    ? "the installer timed out"
                    : process.CombinedOutput.Length > 0
                        ? process.CombinedOutput
                        : "exit code " + process.ExitCode.ToString(CultureInfo.InvariantCulture);
                string? restoreError = RestoreDirectory(installDirectory, backupPath, null);
                string? dataError = null;
                if (dataMoved)
                {
                    dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                    dataMoved = dataError is not null;
                }

                if (restoreError is not null)
                {
                    detail += "; restoring the previous version failed: " + restoreError;
                }

                if (dataError is not null)
                {
                    detail += "; user data could not be restored: " + dataError;
                }

                return ApplyOutcome.Failure("The installer did not complete: " + detail);
            }

            string? bundleError = UpdateFileSystem.ValidateBundle(
                installDirectory,
                _environment.Platform,
                plan.Version);
            if (bundleError is not null)
            {
                string? restoreError = RestoreDirectory(installDirectory, backupPath, null);
                string? dataError = null;
                if (dataMoved)
                {
                    dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                    dataMoved = dataError is not null;
                }

                if (restoreError is not null)
                {
                    bundleError += "; restoring the previous version failed: " + restoreError;
                }

                if (dataError is not null)
                {
                    bundleError += "; user data could not be restored: " + dataError;
                }

                return ApplyOutcome.Failure(bundleError);
            }

            if (dataMoved)
            {
                string? dataError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                if (dataError is not null)
                {
                    string? restoreError = RestoreDirectory(installDirectory, backupPath, null);
                    string? retryError = null;
                    if (restoreError is null)
                    {
                        retryError = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
                    }

                    if (restoreError is null && retryError is null)
                    {
                        dataMoved = false;
                    }

                    string message = "The user data could not be restored: " + dataError;
                    if (restoreError is not null)
                    {
                        message += "; restoring the previous version failed: " + restoreError;
                    }

                    if (retryError is not null)
                    {
                        message += "; " + retryError;
                    }

                    return ApplyOutcome.Failure(message);
                }

                dataMoved = false;
            }

            return ApplyOutcome.Completed(
                installDirectory,
                backupPath,
                Path.Combine(installDirectory, UpdateFileSystem.FrontendName(_environment.Platform)));
        }
        finally
        {
            if (dataMoved)
            {
                _ = RestoreIsolatedData(installDirectory, dataRelative!, isolatedData);
            }
        }
    }

    private ApplyOutcome ApplyAppImage(
        StagedPlan plan,
        UpdateState state,
        CancellationToken cancellationToken)
    {
        _ = state;
        _ = cancellationToken;
        string target = _environment.InstallFile!;
        string directory = Path.GetDirectoryName(target)!;
        string fileName = Path.GetFileName(target);
        string temporary = Path.Combine(directory, "." + fileName + ".new-" + Guid.NewGuid().ToString("N"));
        string backupPath = PrepareRollbackPath(plan.Kind, _environment.RunningVersion, fileName);
        try
        {
            File.Copy(target, backupPath, overwrite: true);
            File.Copy(plan.Path, temporary, overwrite: true);
            UpdateFileSystem.SetExecutable(temporary);
            File.Move(temporary, target, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            UpdateFileSystem.TryDeleteFile(temporary);
            return ApplyOutcome.Failure("The AppImage could not be replaced: " + exception.Message);
        }

        return ApplyOutcome.Completed(target, backupPath, target);
    }

    private ApplyOutcome ApplyDiskImage(
        StagedPlan plan,
        UpdateState state,
        CancellationToken cancellationToken)
    {
        _ = state;
        string targetApp = _environment.MacApplicationPath!;
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(targetApp))!;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(targetApp));
        string mountPoint = Path.Combine(
            _store.UpdatesDirectory,
            "mount-" + Guid.NewGuid().ToString("N"));
        string stagingApp = Path.Combine(parent, "." + name + ".update-" + Guid.NewGuid().ToString("N"));
        string oldApp = Path.Combine(parent, "." + name + ".old-" + Guid.NewGuid().ToString("N"));
        bool mounted = false;
        bool oldMoved = false;
        try
        {
            _ = Directory.CreateDirectory(mountPoint);
            UpdateProcessResult attach = _processRunner.Run(
                "/usr/bin/hdiutil",
                ["attach", plan.Path, "-nobrowse", "-readonly", "-mountpoint", mountPoint],
                TimeSpan.FromMinutes(2),
                cancellationToken);
            if (!attach.Succeeded)
            {
                return ApplyOutcome.Failure(
                    UpdateApplyStatus.Refused,
                    "The macOS disk image could not be mounted: " + attach.CombinedOutput);
            }

            mounted = true;
            string mountedApp = Path.Combine(mountPoint, "XGrid.app");
            if (!Directory.Exists(mountedApp))
            {
                return ApplyOutcome.Failure(UpdateApplyStatus.Failed, "The disk image does not contain XGrid.app.");
            }

            string? signatureError = _macVerifier(mountedApp, _processRunner, cancellationToken);
            if (signatureError is not null)
            {
                return ApplyOutcome.Failure(UpdateApplyStatus.Refused, signatureError);
            }

            string? mountedVersion = ReadMacAppVersion(mountedApp);
            if (!string.Equals(mountedVersion, plan.Version, StringComparison.OrdinalIgnoreCase))
            {
                return ApplyOutcome.Failure(
                    UpdateApplyStatus.Failed,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The disk image contains XGrid {mountedVersion ?? "unknown"}, expected {plan.Version}."));
            }

            UpdateFileSystem.CopyDirectory(mountedApp, stagingApp);
            signatureError = _macVerifier(stagingApp, _processRunner, cancellationToken);
            if (signatureError is not null)
            {
                return ApplyOutcome.Failure(UpdateApplyStatus.Refused, signatureError);
            }

            string backupPath = PrepareRollbackPath(plan.Kind, _environment.RunningVersion, "XGrid.app");
            try
            {
                UpdateFileSystem.CopyDirectory(targetApp, backupPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return ApplyOutcome.Failure("The previous version could not be backed up: " + exception.Message);
            }

            Directory.Move(targetApp, oldApp);
            oldMoved = true;
            try
            {
                Directory.Move(stagingApp, targetApp);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Directory.Move(oldApp, targetApp);
                oldMoved = false;
                return ApplyOutcome.Failure("The new application bundle could not be placed: " + exception.Message);
            }

            UpdateFileSystem.TryDeleteDirectory(oldApp);
            oldMoved = false;
            return ApplyOutcome.Completed(
                targetApp,
                backupPath,
                Path.Combine(targetApp, "Contents", "MacOS", "XGrid"));
        }
        finally
        {
            if (mounted)
            {
                _ = _processRunner.Run(
                    "/usr/bin/hdiutil",
                    ["detach", mountPoint, "-quiet"],
                    TimeSpan.FromMinutes(1),
                    CancellationToken.None);
            }

            UpdateFileSystem.TryDeleteDirectory(mountPoint);
            UpdateFileSystem.TryDeleteDirectory(stagingApp);
            if (oldMoved && Directory.Exists(oldApp) && !Directory.Exists(targetApp))
            {
                try
                {
                    Directory.Move(oldApp, targetApp);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log.Warning(exception, "Could not restore the macOS application bundle");
                }
            }
        }
    }

    private static string? RestoreAppImage(string installPath, string backupPath)
    {
        if (!File.Exists(backupPath))
        {
            return "the previous AppImage backup is missing: " + backupPath;
        }

        string? directory = Path.GetDirectoryName(installPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return "the AppImage install folder is missing: " + installPath;
        }

        string temporary = Path.Combine(directory, "." + Path.GetFileName(installPath) + ".rollback-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.Copy(backupPath, temporary, overwrite: true);
            UpdateFileSystem.SetExecutable(temporary);
            File.Move(temporary, installPath, overwrite: true);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            UpdateFileSystem.TryDeleteFile(temporary);
            return exception.Message;
        }
    }

    private static string? RestoreDirectory(string installPath, string backupPath, string? dataRelative)
    {
        if (!Directory.Exists(backupPath))
        {
            return "the previous version backup is missing: " + backupPath;
        }

        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installPath))!;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(installPath));
        string failedPath = Path.Combine(parent, "." + name + ".failed-" + Guid.NewGuid().ToString("N"));
        string? dataPath = dataRelative is null ? null : Path.Combine(installPath, dataRelative);
        string isolatedData = Path.Combine(parent, "." + name + ".data-" + Guid.NewGuid().ToString("N"));
        bool dataMoved = false;
        bool failedMoved = false;
        try
        {
            if (dataPath is not null && Directory.Exists(dataPath))
            {
                Directory.Move(dataPath, isolatedData);
                dataMoved = true;
            }

            if (Directory.Exists(installPath))
            {
                Directory.Move(installPath, failedPath);
                failedMoved = true;
            }

            UpdateFileSystem.CopyDirectory(backupPath, installPath);
            UpdateFileSystem.TryDeleteDirectory(failedPath);
            failedMoved = false;
            if (dataMoved)
            {
                string restoredDataPath = Path.Combine(installPath, dataRelative!);
                string? dataParent = Path.GetDirectoryName(restoredDataPath);
                if (!string.IsNullOrEmpty(dataParent))
                {
                    _ = Directory.CreateDirectory(dataParent);
                }

                if (Directory.Exists(restoredDataPath))
                {
                    UpdateFileSystem.TryDeleteDirectory(restoredDataPath);
                }

                Directory.Move(isolatedData, restoredDataPath);
                dataMoved = false;
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (failedMoved && Directory.Exists(failedPath) && !Directory.Exists(installPath))
            {
                try
                {
                    Directory.Move(failedPath, installPath);
                }
                catch (Exception restoreException) when (restoreException is IOException or UnauthorizedAccessException)
                {
                    Log.Warning(restoreException, "Could not restore the failed install directory");
                }
            }

            if (dataMoved && dataPath is not null)
            {
                string? dataError = RestoreIsolatedData(installPath, dataRelative!, isolatedData);
                if (dataError is not null)
                {
                    return exception.Message + "; user data could not be restored: " + dataError;
                }
            }

            return exception.Message;
        }
    }

    private string? RestoreAppliedOutcome(StagedPlan plan, ApplyOutcome outcome)
    {
        try
        {
            return plan.Kind switch
            {
                UpdatePackageKind.AppImage => RestoreAppImage(outcome.InstallPath, outcome.RollbackPath),
                UpdatePackageKind.DiskImage => RestoreDirectory(outcome.InstallPath, outcome.RollbackPath, null),
                _ => RestoreDirectory(
                    outcome.InstallPath,
                    outcome.RollbackPath,
                    GetDataRelativePath(outcome.InstallPath)),
            };
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            Log.Warning(exception, "Could not restore the previous version after a state save failure");
            return exception.Message;
        }
    }

    private string PrepareRollbackPath(UpdatePackageKind kind, string previousVersion, string leafName)
    {
        _ = kind;
        string rollbackRoot = Path.Combine(_store.UpdatesDirectory, RollbackFolderName);
        UpdateFileSystem.TryDeleteDirectory(rollbackRoot);
        _ = Directory.CreateDirectory(rollbackRoot);
        string versionDirectory = Path.Combine(rollbackRoot, SafeDirectoryName(previousVersion));
        _ = Directory.CreateDirectory(versionDirectory);
        return Path.Combine(versionDirectory, leafName);
    }

    private static string SafeDirectoryName(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return "previous";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(version.Length);
        foreach (char character in version.Trim())
        {
            builder.Append(Array.IndexOf(invalid, character) >= 0 || character is '/' or '\\' ? '-' : character);
        }

        string result = builder.ToString().TrimEnd('.', ' ');
        return result.Length == 0 || result.Trim('.').Length == 0 ? "previous" : result;
    }

    private void DeleteBackupContainer(string rollbackPath)
    {
        string? versionDirectory = Path.GetDirectoryName(rollbackPath);
        if (versionDirectory is null
            || !IsStrictlyUnder(versionDirectory, _store.UpdatesDirectory))
        {
            return;
        }

        UpdateFileSystem.TryDeleteDirectory(versionDirectory);
        string? rollbackRoot = Path.GetDirectoryName(versionDirectory);
        if (rollbackRoot is not null
            && IsStrictlyUnder(rollbackRoot, _store.UpdatesDirectory)
            && Directory.Exists(rollbackRoot)
            && !Directory.EnumerateFileSystemEntries(rollbackRoot).Any())
        {
            UpdateFileSystem.TryDeleteDirectory(rollbackRoot);
        }
    }

    private static bool IsStrictlyUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return fullPath.Length > fullRoot.Length
               && fullPath.StartsWith(
                   fullRoot + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    private string? GetDataRelativePath(string installDirectory)
    {
        string? dataDirectory = _environment.DataDirectory;
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return null;
        }

        string installRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory));
        string dataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        if (!UpdateFileSystem.IsSameOrUnder(dataRoot, installRoot)
            || string.Equals(dataRoot, installRoot, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Path.GetRelativePath(installRoot, dataRoot);
    }

    private static string? RestoreIsolatedData(
        string installDirectory,
        string dataRelative,
        string isolatedData)
    {
        if (!Directory.Exists(isolatedData))
        {
            return null;
        }

        try
        {
            if (!Directory.Exists(installDirectory))
            {
                return "the application folder is missing; user data remains at " + isolatedData;
            }

            string destination = Path.Combine(installDirectory, dataRelative);
            string? parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                _ = Directory.CreateDirectory(parent);
            }

            if (Directory.Exists(destination))
            {
                UpdateFileSystem.TryDeleteDirectory(destination);
            }

            Directory.Move(isolatedData, destination);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Could not restore isolated user data at {Path}", isolatedData);
            return exception.Message + " (user data remains at " + isolatedData + ")";
        }
    }

    private static string? ReadMacAppVersion(string appPath)
    {
        string versionFile = Path.Combine(appPath, "Contents", "Resources", "VERSION");
        if (File.Exists(versionFile))
        {
            string value = File.ReadAllText(versionFile).Trim();
            return value.Length > 0 ? value : null;
        }

        string plistPath = Path.Combine(appPath, "Contents", "Info.plist");
        if (!File.Exists(plistPath))
        {
            return null;
        }

        try
        {
            XDocument document = XDocument.Load(plistPath);
            foreach (XElement element in document.Descendants("key"))
            {
                if (!string.Equals(element.Value.Trim(), "CFBundleShortVersionString", StringComparison.Ordinal))
                {
                    continue;
                }

                XElement? value = element.ElementsAfterSelf().FirstOrDefault();
                return value?.Value.Trim();
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or System.Xml.XmlException)
        {
            Log.Debug(exception, "Could not read the macOS application version from {Path}", plistPath);
        }

        return null;
    }

    private static bool HasElfHeader(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            return stream.Read(header) == 4
                   && header[0] == 0x7f
                   && header[1] == (byte)'E'
                   && header[2] == (byte)'L'
                   && header[3] == (byte)'F';
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? VerifyWindowsInstallerSignature(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "Windows installer signature verification can only run on Windows.";
        }

        return WindowsAuthenticode.Verify(path, out string error) ? null : error;
    }

    private static void AddEnvironmentArgument(List<string> arguments, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        arguments.Add(name);
        arguments.Add(value);
    }

    private bool TryPrepareHelper(out string helperPath, out string helperDirectory, out string error)
    {
        helperPath = string.Empty;
        helperDirectory = string.Empty;
        string? helperSource = _environment.HelperExecutablePath;
        if (string.IsNullOrWhiteSpace(helperSource) || !File.Exists(helperSource))
        {
            error = "The XGrid.Cli update helper was not found beside the application.";
            return false;
        }

        helperDirectory = Path.Combine(_store.UpdatesDirectory, HelperFolderName);
        string cliName = UpdateFileSystem.CliName(_environment.Platform);
        string candidatePath = Path.Combine(helperDirectory, cliName);
        try
        {
            UpdateFileSystem.TryDeleteDirectory(helperDirectory);
            _ = Directory.CreateDirectory(helperDirectory);
            File.Copy(helperSource, candidatePath, overwrite: true);
            UpdateFileSystem.SetExecutable(candidatePath);
            helperPath = candidatePath;
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            error = "The update helper could not be prepared: " + exception.Message;
            return false;
        }
    }

    private List<string> CreateHelperArguments(string action, int currentProcessId, bool restart)
    {
        var arguments = new List<string>
        {
            "update",
            action,
            "--wait-pid",
            currentProcessId.ToString(CultureInfo.InvariantCulture),
        };
        if (restart)
        {
            arguments.Add("--restart");
        }

        AddEnvironmentArgument(arguments, "--install-dir", _environment.InstallDirectory);
        AddEnvironmentArgument(arguments, "--install-file", _environment.InstallFile);
        AddEnvironmentArgument(arguments, "--app-bundle", _environment.MacApplicationPath);
        AddEnvironmentArgument(arguments, "--data-dir", _environment.DataDirectory);
        return arguments;
    }

    private sealed record StagedPlan(
        UpdatePackageKind Kind,
        string Version,
        string Path);

    private sealed record ApplyOutcome(
        bool Success,
        string Error,
        string InstallPath,
        string RollbackPath,
        string RestartPath,
        UpdateApplyStatus Status)
    {
        public static ApplyOutcome Completed(string installPath, string rollbackPath, string restartPath)
        {
            return new ApplyOutcome(
                true,
                string.Empty,
                installPath,
                rollbackPath,
                restartPath,
                UpdateApplyStatus.Applied);
        }

        public static ApplyOutcome Failure(string error)
        {
            return Failure(UpdateApplyStatus.Failed, error);
        }

        public static ApplyOutcome Failure(UpdateApplyStatus status, string error)
        {
            return new ApplyOutcome(false, error, string.Empty, string.Empty, string.Empty, status);
        }
    }
}
